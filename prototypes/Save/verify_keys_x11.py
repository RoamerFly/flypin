"""Real X grabs, conflict rollback and six commands in a private session."""
import io
import json
import os
from pathlib import Path
import subprocess as sp
import office_x11 as ui
from file_card_x11 import key

ui.launch(timeout=170)
assert os.geteuid() != 0
data = Path("env/data")
legacy = data/"settings.xml"
legacy.write_text("""<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F6</CaptureKey>
<PinKey>Ctrl+2</PinKey><RestoreKey>Ctrl+3</RestoreKey><DelayKey>Alt+1</DelayKey>
<ClosePinsKey>Alt+2</ClosePinsKey><CopyKey>Ctrl+Shift+Y</CopyKey></Preferences>""")
prior = legacy.read_bytes()
profile = data/"shortcuts.json"
root = ui.x.XDefaultRootWindow(ui.d)
target = ui.x.XCreateSimpleWindow(ui.d,root,60,80,180,100,0,0,0x225588)
ui.x.XMapWindow(ui.d,target)
ui.flush()


def wait(title):
    w = ui.window(title)[0]
    ui.flush(.45)
    return w


def absent(title):
    tree = sp.check_output(["xwininfo","-root","-tree"]).decode()
    assert title not in tree,tree[-1400:]


def capture(binding):
    key(target,binding)
    key(wait("选择截图区域"),"Escape")
    wait("保存图片")


def open_keys():
    key(wait("保存图片"),"ctrl+comma")
    dialog = wait("全局快捷键")
    ui.x.XSetInputFocus(ui.d,dialog,2,0)
    ui.flush(.3)
    return dialog


def change(dialog,value):
    key(dialog,"ctrl+a")
    sp.run(["xdotool","type","--delay","50",value],check=True)
    key(dialog,"Return")
    ui.flush(.4)


def start():
    process = sp.Popen(["./FlyPin.Save"])
    wait("保存图片")
    return process


def stop():
    process.terminate()
    process.wait(timeout=6)


process = start()
try:
    capture("F6")
    key(target,"alt+1")
    key(wait("自定义 / 延时截图"),"Escape")
    wait("保存图片")
    key(target,"ctrl+shift+y")
    wait("选择截图区域")
    ui.move(65,90)
    ui.button(1,1)
    ui.move(225,170)
    ui.button(1,0)
    wait("保存图片")
    def pixels():
        png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
        im = ui.Image.open(io.BytesIO(png)).convert("RGB")
        assert im.size == (160,80) and im.getcolors() == [(12800,(34,85,136))]
    pixels()
    key(target,"ctrl+2")
    pin = wait("FlyPin 贴图")
    location = ui.window("FlyPin 贴图")[1:]
    key(target,"alt+2")
    ui.flush(.4)
    absent("FlyPin 贴图")
    key(target,"ctrl+3")
    restored = wait("FlyPin 贴图")
    assert restored != pin and ui.window("FlyPin 贴图")[1:] == location
    sp.run(["xclip","-selection","clipboard","-i"],input=b"replacement",check=True)
    ui.flush(.25)
    key(restored,"ctrl+c")
    pixels()
    def forward(action):
        sp.run(["./FlyPin.Save",action],check=True,timeout=7)
        ui.flush(.5)
    forward("--close-pins")
    absent("FlyPin 贴图")
    forward("--restore-pin")
    key(wait("FlyPin 贴图"),"Escape")
    forward("--pin-clipboard")
    key(wait("FlyPin 贴图"),"Escape")
    print("PASS forwarded pin, close and restore commands")
    print("PASS six legacy bindings with external focus, image copy, close and reopen")
    dialog = open_keys()
    if os.environ.get("KEYSHOT"):
        _,w,h,x,y = ui.window("全局快捷键")
        ui.grab_area(x,y,w,h).save(os.environ["KEYSHOT"])
    for rejected in ("F8","Ctrl+2","Ctrl+Ctrl+Q"):
        change(dialog,rejected)
        assert wait("全局快捷键") == dialog and not profile.exists()
    f7 = ui.x.XKeysymToKeycode(ui.d,0xffc4)
    ui.x.XGrabKey(ui.d,f7,0,root,0,1,1)
    ui.flush()
    change(dialog,"F7")
    assert wait("全局快捷键") == dialog and not profile.exists()
    key(dialog,"Escape")
    capture("F6")
    ui.x.XUngrabKey(ui.d,f7,0,root)
    ui.flush()
    dialog = open_keys()
    mode = data.stat().st_mode
    data.chmod(0o555)
    try:
        change(dialog,"F7")
        assert wait("全局快捷键") == dialog and not profile.exists()
    finally:
        data.chmod(mode)
    key(dialog,"Escape")
    capture("F6")
    key(target,"F7")
    ui.flush(.9)
    absent("选择截图区域")
    print("PASS read-only profile rollback, old shortcut still active")
    change(open_keys(),"F7")
    assert json.loads(profile.read_text())[0] == "F7"
    key(target,"F6")
    ui.flush(.9)
    absent("选择截图区域")
    capture("F7")
    print("PASS reserved, duplicate and occupied chords rejected, old registration retained, successful rebind")
    stop()
    ui.x.XGrabKey(ui.d,f7,0,root,0,1,1)
    ui.flush()
    process = start()
    key(target,"alt+1")
    key(wait("自定义 / 延时截图"),"Escape")
    ui.x.XUngrabKey(ui.d,f7,0,root)
    ui.flush(2.8)
    capture("F7")
    assert prior == legacy.read_bytes()
    print("PASS partial startup conflict, unrelated shortcut and automatic recovery after release")
finally:
    stop()

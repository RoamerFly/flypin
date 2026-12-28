"""Exercise quick-save failures, modal capture, retry and legacy settings on Xvfb."""
import io
import json
import os
from pathlib import Path
import subprocess as sp
import time
import office_x11 as ui
from file_card_x11 import key

ui.launch(timeout=155)
assert os.geteuid() != 0
data = Path("env/data")
legacy = data/"settings.xml"
legacy.write_text("""<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F6</CaptureKey>
<QuickFolder>blocker</QuickFolder><QuickName>shot_%width%x%height%.png</QuickName>
<QuickOverwrite>false</QuickOverwrite></Preferences>""")
prior = legacy.read_bytes()
blocker = Path("blocker")
blocker.write_bytes(b"original")
root = ui.x.XDefaultRootWindow(ui.d)
target = ui.x.XCreateSimpleWindow(ui.d,root,60,250,300,200,0,0,0x225588)
ui.x.XMapWindow(ui.d,target)
ui.flush()
out = Path("retry")
out.mkdir()
old = out/"shot_160x80.png"
old.write_bytes(b"keep")
hotkey = "ctrl+shift+s"


def check(path):
    for _ in range(60):
        if path.is_file():
            break
        time.sleep(.1)
    image = ui.Image.open(path).convert("RGB")
    assert image.size == (160,80) and image.getcolors() == [(12800,(34,85,136))]


def select(adjust):
    key(target,"F6")
    picker = ui.window("选择截图区域")[0]
    ui.flush(.4)
    ui.move(90,280)
    ui.button(1,1)
    ui.move(250,360)
    if adjust:
        sp.run(["xdotool","keydown","Shift_L"],check=True)
    ui.button(1,0)
    if adjust:
        sp.run(["xdotool","keyup","Shift_L"],check=True)
        key(picker,hotkey)
    ui.flush(.6)


def nested_capture(error):
    key(error,"ctrl+e")
    settings,w,h,x,y = ui.window("快速保存设置")
    key(settings,"ctrl+a")
    sp.run(["xdotool","type","--delay","65","draft-only"],check=True)
    key(settings,"F1")
    key(ui.window("选择截图区域")[0],"Escape")
    assert ui.window("快速保存设置")[0] == settings
    # Check a stable part of the child dialog, excluding the blinking text caret.
    top = y + h//2
    ui.move(x+10,y+10)
    ui.flush(.4)
    expected = ui.grab_area(x,top,w,y+h-top)
    sp.run(["./FlyPin.Save","--capture"],check=True,timeout=7)
    ui.window("选择截图区域")
    ui.move(x+w,y+h)
    ui.button(1,1)
    ui.move(x,top)
    ui.button(1,0)
    assert ui.window("快速保存设置 · 已复制截图")[0] == settings
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
    actual = ui.Image.open(io.BytesIO(png)).convert("RGB")
    assert expected.size == actual.size and expected.tobytes() == actual.tobytes()
    key(settings,"ctrl+a","ctrl+c")
    text = sp.check_output(["xclip","-selection","clipboard","-t","UTF8_STRING","-o"],timeout=6)
    assert text.decode().rstrip("\0") == "draft-only",text
    key(settings,"Escape")
    ui.flush(.5)
    assert ui.window("快速保存失败")[0] == error
    assert not (data/"quick-save.json").exists() and legacy.read_bytes() == prior
    assert blocker.read_bytes() == b"original" and not Path("draft-only").exists()
    print("PASS nested F1 cancel, forwarded exact settings pixels, retained draft and Escape to error",expected.size)


def capture(error):
    key(target,"F6")
    key(ui.window("选择截图区域")[0],"Escape")
    dialog,w,h,x,y = ui.window("快速保存失败")
    assert error == dialog
    ui.move(x+10,y+10)
    ui.flush(.4)
    before = ui.grab_area(x,y,w,h)
    key(dialog,"F1")
    ui.window("选择截图区域")
    ui.move(x+w,y+h)
    ui.button(1,1)
    ui.move(x,y)
    ui.button(1,0)
    assert ui.window("已复制截图")[0] == dialog
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
    after = ui.Image.open(io.BytesIO(png)).convert("RGB")
    assert before.size == after.size and before.tobytes() == after.tobytes()
    sp.run(["./FlyPin.Save","--capture"],check=True,timeout=7)
    key(ui.window("选择截图区域")[0],"Escape")
    assert ui.window("快速保存失败")[0] == dialog
    print("PASS external F6 cancel, F1 exact error pixels and forwarded capture",w,h)
    return w,h,before


app = sp.Popen(["./FlyPin.Save"])
try:
    editor = ui.window("保存图片")[0]
    ui.flush(.6)
    select(True)
    error = ui.window("快速保存失败")[0]
    nested_capture(error)
    w,h,before = capture(error)
    key(error,"Escape")
    ui.flush(.7)
    key(editor,hotkey)
    error = ui.window("快速保存失败")[0]
    key(error,"ctrl+e")
    settings = ui.window("快速保存设置")[0]
    key(settings,"ctrl+a")
    sp.run(["xdotool","type","--delay","65","retry"],check=True)
    key(settings,"Return")
    check(out/"shot_160x80_1.png")
    assert blocker.read_bytes() == b"original" and old.read_bytes() == b"keep"
    assert legacy.read_bytes() == prior
    print("PASS cancel retains selected pixels, settings retry and suffix, original files intact")
    select(True)
    check(out/"shot_160x80_2.png")
    key(target,"ctrl+2")
    pin = ui.window("FlyPin 贴图")[0]
    key(pin,hotkey)
    assert json.loads((data/"quick-save.json").read_text())["Folder"] == "retry"
    saved = out/f"shot_{w}x{h}.png"
    for _ in range(60):
        if saved.exists():
            break
        time.sleep(.1)
    assert ui.Image.open(saved).convert("RGB").tobytes() == before.tobytes()
    assert not list(out.glob(".flypin-*.tmp"))
    print("PASS quick save from picker and pin, no temporary files")
    key(pin,"Escape")
    out.chmod(0o555)
    try:
        key(editor,hotkey)
        prompt = ui.window("快速保存失败")[0]
        assert not (out/"shot_160x80_3.png").exists() and old.read_bytes() == b"keep"
    finally:
        out.chmod(0o755)
    key(prompt,"Return")
    check(out/"shot_160x80_3.png")
    assert not list(out.glob(".flypin-*.tmp"))
    print("PASS read-only destination error, restore permissions, retry without changing image")
finally:
    app.terminate()
    app.wait(timeout=7)

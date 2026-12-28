"""Drive separate export dialogs from an image pin in an isolated X11 session."""
import io
import os
from pathlib import Path
import subprocess as sp
import time
from zipfile import ZipFile

import office_x11 as ui
from file_card_x11 import key

ui.launch(timeout=110)
image = ui.Image.new("RGBA",(320,160),"#118844")
image.paste((200,25,87,255),(40,40,132,116))
image.paste((0,0,0,0),(10,20,28,110))
data = io.BytesIO()
image.save(data,"PNG")
sp.run(["xclip","-selection","clipboard","-t","image/png","-i"],input=data.getvalue(),check=True)
app = sp.Popen(["./FlyPin.Save"])


def export(chord,title,cancel=False,conflict=False):
    key(pin,chord)
    dialog,w,h,x,y = ui.window("另存为 · "+title)
    ui.flush(.65)
    if "FLYPIN_PIN_SHOT" in os.environ:
        ui.grab_area(x,y,w,h).save(Path(os.environ["FLYPIN_PIN_SHOT"])/(title+".png"))
    if conflict:
        existing = Path("protected.png")
        existing.write_bytes(b"keep")
        ui.click(x+w-220,y+244)
        key(dialog,"ctrl+a")
        sp.run(["xdotool","type","--delay","55","protected"],check=True)
        key(dialog,"ctrl+s")
        prompt = ui.window("保存图片 · 同名文件")[0]
        sp.run(["./FlyPin.Save","--capture"],check=True,timeout=8)
        key(ui.window("选择截图区域")[0],"Escape")
        assert ui.window("保存图片 · 同名文件")[0] == prompt
        key(prompt,"Escape")
        assert existing.read_bytes() == b"keep" and ui.window("另存为 · "+title)[0] == dialog
        print("PASS second instance captures nested conflict, double cancel preserves existing file")
    key(dialog,"Escape" if cancel else "ctrl+s")
    for _ in range(75):
        if "另存为 · " not in sp.check_output(["xwininfo","-root","-tree"]).decode():
            break
        time.sleep(.1)
    else:
        raise RuntimeError("Export did not close")
    assert ui.window("FlyPin 贴图")[0] == pin and ui.window("保存图片")[0] == editor


try:
    editor = ui.window("保存图片")[0]
    ui.flush(.6)
    key(editor,"ctrl+shift+v")
    pin = ui.window("FlyPin 贴图")[0]
    key(pin,"1")
    export("ctrl+alt+s","贴图当前视图",True)
    assert not list(Path.cwd().glob("*.png"))
    export("ctrl+alt+s","贴图当前视图",True,True)
    export("ctrl+alt+o","贴图原图")
    export("ctrl+alt+s","贴图当前视图")
    export("ctrl+alt+e","可编辑贴图")
    (original,) = Path.cwd().glob("贴图原图*.png")
    (view,) = Path.cwd().glob("贴图当前视图*.png")
    (layers,) = Path.cwd().glob("*.flypin")
    rotated = image.transpose(ui.Image.Transpose.ROTATE_270)
    def match(source,expected):
        with ui.Image.open(source) as saved:
            assert saved.size == expected.size and saved.convert("RGBA").tobytes() == expected.tobytes()
    match(original,image)
    match(view,rotated)
    with ZipFile(layers) as archive:
        match(io.BytesIO(archive.read("baseline.png")),rotated)
        match(io.BytesIO(archive.read("original.png")),image)
    assert not list(Path.cwd().glob(".flypin-*.tmp"))
    print("PASS pin shortcuts, cancel, separate dialogs, current rotation, raw alpha and editable layers")
finally:
    app.terminate()
    app.wait(timeout=8)

"""Check nesting, cancellation and exact parent pixels on a private X server."""
import io
import zipfile
from pathlib import Path
import subprocess as sp
import office_x11 as ui
from file_card_x11 import key

ui.launch(timeout=110)
Path("env/data/settings.xml").write_text("""<Preferences><Hotkeys>true</Hotkeys>
<CaptureKey>F6</CaptureKey><CopyKey>Ctrl+Shift+Y</CopyKey></Preferences>""")
root = ui.x.XDefaultRootWindow(ui.d)
target = ui.x.XCreateSimpleWindow(ui.d,root,60,250,300,200,0,0,0x225588)
ui.x.XMapWindow(ui.d,target)
ui.move(500,500)


def select(adjust):
    ui.move(90,280)
    ui.button(1,1)
    ui.move(250,360)
    if adjust:
        sp.run(["xdotool","keydown","Shift_L"],check=True)
    ui.button(1,0)
    if adjust:
        sp.run(["xdotool","keyup","Shift_L"],check=True)
    ui.flush(.4)


def clipboard():
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=5)
    return ui.Image.open(io.BytesIO(png)).convert("RGB")


app = sp.Popen(["./FlyPin.Save"])
try:
    ui.window("保存图片")
    ui.flush(.5)
    key(target,"ctrl+shift+y")
    w = ui.window("选择截图区域")[0]
    ui.flush(.5)
    select(True)
    before = ui.grab_area(60,250,300,200)
    for n in range(1,9):
        key(w,"F6" if n%2 else "F1")
        assert ui.window(f"第 {n} 层")[0] == w
    key(w,"F6")
    assert ui.window("第 8 层")[0] == w
    for n in range(7,-1,-1):
        key(w,"Escape")
        assert ui.window(f"第 {n} 层" if n else "选择截图区域")[0] == w
    assert ui.grab_area(60,250,300,200).tobytes() == before.tobytes()
    key(w,"Return")
    ui.window("保存图片")
    assert clipboard().getcolors() == [(12800,(34,85,136))]
    data = Path("env/data")
    regions = data/"capture-regions-v2.txt"
    prior = regions.stat().st_mtime_ns
    archives = set(data.rglob("*.flypin"))
    assert len(archives) == 1
    with zipfile.ZipFile(next(iter(archives))) as z:
        assert b"<Anchor" in z.read("review.xml")
    print("PASS eight layers, ninth refused, eight escapes, original selection and pixels")
    ui.move(500,500)
    key(target,"ctrl+shift+y")
    w = ui.window("选择截图区域")[0]
    ui.flush(.6)
    parent = ui.grab_area(90,280,160,80)
    assert parent.getpixel((20,20)) != (34,85,136)
    sp.run(["./FlyPin.Save","--capture"],check=True,timeout=8)
    ui.window("第 1 层")
    ui.flush(.5)
    select(False)
    ui.window("保存图片")
    child = clipboard()
    assert child.size == parent.size and child.tobytes() == parent.tobytes(), (child.getcolors(),parent.getcolors())
    added = set(data.rglob("*.flypin")) - archives
    assert len(added) == 1 and regions.stat().st_mtime_ns == prior
    with zipfile.ZipFile(next(iter(added))) as z:
        assert b"<Anchor" not in z.read("review.xml")
    print("PASS nested archive without desktop anchor or region overwrite")
    print("PASS forwarded layer copies parent shading pixel for pixel")
finally:
    app.terminate()
    app.wait(timeout=7)

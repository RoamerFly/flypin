"""Exercise Alt+1 with a private fixed-color target and a real X11 clipboard."""
import io
import json
import os
from pathlib import Path
import subprocess as sp
from xml.etree import ElementTree as ET
from zipfile import ZipFile

import office_x11 as ui

ui.launch(timeout=160)
assert os.geteuid() != 0
data = Path("env/data")
prefs = data/"settings.xml"
prefs.write_text("""<Preferences><Delay>5</Delay><CaptureSetup>
<Placement>2</Placement><X>80</X><Y>80</Y><Width>320</Width><Height>160</Height>
<DelaySeconds>0</DelaySeconds><LockRatio>true</LockRatio></CaptureSetup></Preferences>""")
original = prefs.read_bytes()
config = data/"capture-setup.json"
folder = data/"history"
# A normal boot is tray-only. Open an explicit, unrelated document so the
# test also checks that an active workbench survives the capture.
draft = ui.Image.new("RGB",(187,93),(255,139,95))
draft.save("source.png")
process = sp.Popen(["./FlyPin.Save","source.png"])


def focus(name):
    win = ui.window(name)[0]
    ui.flush(.35)
    ui.x.XSetInputFocus(ui.d,win,2,0)
    ui.flush()


def key(*keys):
    sp.run(["xdotool","key",*keys],check=True)
    ui.flush(.25)


def setup():
    key("alt+1")
    focus("自定义截图")
    _,w,h,x,y = ui.window("自定义截图")
    if os.environ.get("DIALOG"):
        ui.grab_area(x,y,w,h).save(os.environ["DIALOG"])
    return x,y


def paint(color):
    win = ui.x.XCreateSimpleWindow(ui.d,ui.x.XDefaultRootWindow(ui.d),40,40,480,280,0,0,color)
    ui.x.XMapWindow(ui.d,win)
    ui.flush(.25)


def check(n,rect,rgb):
    focus("截图与复拍")
    paths = sorted(folder.glob("*.flypin"))
    assert len(paths) == n,paths
    with ZipFile(paths[-1]) as archive:
        box = ET.fromstring(archive.read("review.xml")).find("Anchor/Selection")
        got = tuple(int(box.findtext(k)) for k in ("X","Y","Width","Height"))
        assert got == rect,(rect,got)
        image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGB")
        assert image.size == rect[2:]
        if rgb is not None:
            assert image.getcolors() == [(rect[2]*rect[3],rgb)],image.getcolors()
        assert (data/"capture-regions-v2.txt").read_text().splitlines()[0] == ",".join(map(str,rect))
        print("PASS",n,rect,rgb)
        return image


try:
    focus("截图与复拍")
    paint(0x114422)
    setup()
    key("Escape")
    focus("截图与复拍")
    assert not config.exists()
    setup()
    key("Return")
    focus("选择截图区域")
    ui.move(155,155)
    ui.button(1,1)
    ui.move(175,170)
    ui.button(1,0)
    key("ctrl+Down","Right","Return")
    check(1,(100,95,322,161),(17,68,34))
    assert json.loads(config.read_text())["LockRatio"]
    paint(0x8844cc)
    x,y = setup()
    ui.click(x+330,y+238)
    ui.flush(1.25)
    direct = check(2,(80,80,320,160),(136,68,204))
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=5)
    assert ui.Image.open(io.BytesIO(png)).convert("RGB").tobytes() == direct.tobytes()
    key("ctrl+s")
    focus("保存图片")
    key("ctrl+a","e","x","p","o","r","t","Return")
    ui.flush(.9)
    saved, = Path.cwd().glob("export.png")
    with ui.Image.open(saved) as image:
        assert image.size == draft.size and image.convert("RGB").tobytes() == draft.tobytes()
    setup()
    key("Return")
    focus("选择截图区域")
    ui.move(400,240)
    ui.button(1,1)
    ui.move(440,244)
    ui.button(1,0)
    key("Return")
    check(3,(80,80,360,180),(136,68,204))
    x,y = setup()
    ui.click(x+227,y+69)
    key("ctrl+a","minus","1","Return")
    focus("自定义截图")
    key("Escape")
    focus("截图与复拍")
    assert len(list(folder.glob("*.flypin"))) == 3
    assert json.loads(config.read_text())["X"] == 80
    x,y = setup()
    ui.click(x+405,y+150)
    ui.click(x+330,y+238)
    ui.flush(1.3)
    check(4,(80,80,160,320),None)
    process.terminate()
    process.wait(timeout=6)
    process = sp.Popen(["./FlyPin.Save","source.png"])
    focus("截图与复拍")
    x,y = setup()
    ui.click(x+470,y+28)
    key("Up","Return")
    ui.click(x+220,y+193)
    ui.move(260,210)
    key("Return")
    focus("选择截图区域")
    key("Return")
    check(5,(180,50,160,320),None)
    assert json.loads(config.read_text())["Placement"] == 1
    print("PASS swapped dimensions, persisted across process restart, anchored to pointer")
    assert prefs.read_bytes() == original
    print("PASS copy, preserved editor, setting import and remembered range")
finally:
    process.terminate()
    process.wait(timeout=6)

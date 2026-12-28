"""Real shape picks, history recall and fixed-position retakes on private Xvfb."""
import io
import os
from pathlib import Path
import subprocess as sp
from xml.etree import ElementTree as ET
from zipfile import ZipFile

import office_x11 as ui

ui.launch(timeout=160)
assert os.geteuid() != 0
data = Path("env/data")
folder = data/"history"
process = sp.Popen(["./FlyPin.Save"])


def focus(name):
    win = ui.window(name)[0]
    ui.flush(.4)
    ui.x.XSetInputFocus(ui.d,win,2,0)
    ui.flush()


def key(*keys):
    sp.run(["xdotool","key",*keys],check=True)
    ui.flush(.2)


def start(mode):
    key("F1")
    focus("选择截图区域")
    key(mode)


def drag(*points):
    ui.move(*points[0])
    ui.button(1,1)
    for p in points[1:]:
        ui.move(*p)
    ui.button(1,0)


def paint(color):
    target = ui.x.XCreateSimpleWindow(ui.d,ui.x.XDefaultRootWindow(ui.d),60,60,380,200,0,0,color)
    ui.x.XMapWindow(ui.d,target)
    ui.flush(.25)


def check(n,mode,rect=(80,80,320,160),color=(17,68,34,255),repeat=False):
    focus("复拍对照" if repeat else "保存图片")
    paths = sorted(folder.glob("*.flypin"))
    assert len(paths) == n,paths
    with ZipFile(paths[-1]) as archive:
        anchor = ET.fromstring(archive.read("review.xml")).find("Anchor")
        assert anchor.findtext("CaptureSource") == "shape-x11" and anchor.find("Area") is None
        assert anchor.findtext("Shape").startswith(str(mode-1)+":")
        assert tuple(int(anchor.findtext("Selection/"+k)) for k in ("X","Y","Width","Height")) == rect
        im = ui.Image.open(io.BytesIO(archive.read("retake.png" if repeat else "baseline.png"))).convert("RGBA")
        assert im.size == rect[2:],im.size
        clear = (0,0,0,0)
        assert set(c for _,c in im.getcolors()) == {color,clear},im.getcolors()
        if mode == 5:
            for x in range(im.width):
                assert im.getpixel((x,80)) == (color if x < 80 or x >= 240 else clear),x
            assert im.getcolors() and dict((c,n) for n,c in im.getcolors())[color] == 25600
        else:
            assert im.getpixel((319,159)) == clear and im.getpixel((120,60)) == color
        print("PASS",n,mode,rect,im.getcolors())
        return im


try:
    paint(0x114422)
    focus("保存图片")
    start("2")
    key("Return")
    focus("选择截图区域")
    drag((400,240),(80,80))
    ellipse = check(1,2)
    _,w,h,x,y = ui.window("保存图片")
    ui.click(x+w-145,y+h-42)
    ui.flush(.9)
    saved, = Path.cwd().glob("FlyPin_*.png")
    with ui.Image.open(saved) as png:
        assert png.convert("RGBA").tobytes() == ellipse.tobytes()
    start("3")
    drag((80,80),(400,80),(240,240),(80,80))
    check(2,3)
    start("4")
    ui.click(80,80)
    ui.click(90,110)
    key("BackSpace","Return")
    focus("选择截图区域")
    ui.click(400,80)
    ui.click(240,240)
    key("shift+Return","Right","ctrl+Down","Return")
    check(3,4,(81,80,320,161))
    start("5")
    drag((80,80),(160,240))
    drag((100,80),(400,240))
    key("BackSpace")
    drag((400,240),(320,80))
    key("Return")
    check(4,5)
    paint(0x224488)
    start("r")
    key("Return")
    check(5,5,color=(34,68,136,255))
    paint(0x8844cc)
    key("ctrl+h")
    focus("FlyPin · 截图历史")
    _,w,h,x,y = ui.window("FlyPin · 截图历史")
    ui.click(x+135,y+h-33)
    check(6,5,color=(136,68,204,255),repeat=True)
    print("PASS PNG, freehand, polygon undo and scale, disjoint blocks, recall and fixed retake")
finally:
    process.terminate()
    process.wait(timeout=6)

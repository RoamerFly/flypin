"""Window stacking, child clipping, F2 and manual selection under isolated Xvfb."""
import ctypes as c
import io
import os
from pathlib import Path
import subprocess as sp
from xml.etree import ElementTree as ET
from zipfile import ZipFile

import office_x11 as ui

ui.launch(timeout=160)
assert os.geteuid() != 0
folder = Path("env/data/history")
prefs = folder.parent/"settings.xml"
process = sp.Popen(["./FlyPin.Save"])


def focus(name):
    win = ui.window(name)[0]
    ui.flush(.3)
    ui.x.XSetInputFocus(ui.d,win,2,0)
    ui.flush()


def key(*keys):
    sp.run(["xdotool","key",*keys],check=True)
    ui.flush(.2)


def window(parent,x,y,w,h,color):
    child = ui.x.XCreateSimpleWindow(ui.d,parent,x,y,w,h,0,0,color)
    ui.x.XMapWindow(ui.d,child)
    ui.flush(.12)
    return child


def start():
    key("F1")
    focus("选择截图区域")


def check(n,rect,color=None):
    focus("保存图片")
    paths = sorted(folder.glob("*.flypin"))
    assert len(paths) == n,paths
    with ZipFile(paths[-1]) as archive:
        selection = ET.fromstring(archive.read("review.xml")).find("Anchor/Selection")
        got = tuple(int(selection.findtext(k)) for k in ("X","Y","Width","Height"))
        assert got == rect,(got,rect)
        image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGBA")
        assert image.size == rect[2:]
        if color:
            assert image.getcolors() == [(image.width*image.height,(*color,255))],image.getcolors()
        print("PASS",n,rect,image.getcolors())
        return image


try:
    focus("保存图片")
    root = ui.x.XDefaultRootWindow(ui.d)
    outer = window(root,60,150,400,220,0x114422)
    child = window(outer,80,30,180,100,0x336699)
    window(child,90,60,120,60,0x8844cc)
    window(root,300,160,110,60,0xaa5500)
    window(root,-80,420,150,80,0x116655)
    start()
    ui.click(250,255)
    check(1,(230,240,90,40),(136,68,204))
    start()
    ui.move(170,210)
    ui.move(250,255)
    ui.flush(.35)
    small = ui.grab_area(60,150,400,220)
    assert small.getpixel((190,105)) == (136,68,204)
    assert small.getpixel((30,30)) != (17,68,34)
    key("F2")
    large = ui.grab_area(60,150,400,220)
    assert large.getpixel((30,30)) == (17,68,34)
    print("PASS hover preview and F2 redraw with stationary pointer")
    ui.click(250,255)
    image = check(2,(60,150,400,220))
    assert image.getpixel((245,55)) == (170,85,0,255)
    start()
    ui.click(305,205)
    check(3,(300,160,110,60),(170,85,0))
    start()
    ui.click(25,445)
    check(4,(0,420,70,80),(17,102,85))
    start()
    ui.move(165,190)
    ui.button(1,1)
    ui.move(205,213)
    ui.button(1,0)
    check(5,(165,190,40,23),(51,102,153))
    prefs.write_text("<Preferences><CaptureDetectElements>false</CaptureDetectElements></Preferences>")
    original = prefs.read_bytes()
    start()
    ui.click(250,255)
    check(6,(60,150,400,220))
    start()
    key("F2")
    ui.move(250,255)
    sp.run(["xdotool","keydown","Shift_L"],check=True)
    ui.click(250,255)
    sp.run(["xdotool","keyup","Shift_L"],check=True)
    ui.flush(.25)
    key("Left","Return")
    check(7,(229,240,90,40))
    start()
    key("5")
    ui.click(250,255)
    ui.click(25,445)
    key("Return")
    image = check(8,(0,150,460,350))
    assert image.getpixel((80,20)) == (17,68,34,255)
    assert image.getpixel((20,300)) == (17,102,85,255)
    assert image.getpixel((20,240)) == (0,0,0,0)
    assert prefs.read_bytes() == original
    print("PASS clipped descendants, stacking, negative origin, drag, inherited preference, temporary F2 and blocks")
    # No child X window. A narrow glyph stroke crosses the pointer in a painted button.
    painted = window(root,540,400,300,180,0x183044)
    ui.x.XCreateGC.restype = c.c_void_p
    gc = c.c_void_p(ui.x.XCreateGC(ui.d,painted,0,None))
    try:
        ui.x.XSetForeground(ui.d,gc,0x3377bb)
        ui.x.XFillRectangle(ui.d,painted,gc,50,45,180,70)
        ui.x.XSetForeground(ui.d,gc,0xffffff)
        ui.x.XFillRectangle(ui.d,painted,gc,138,73,4,14)
        ui.flush()
    finally:
        ui.x.XFreeGC(ui.d,gc)
    start()
    key("F2")
    ui.click(680,480)
    button = check(9,(590,445,180,70))
    assert button.getpixel((90,35)) == (255,255,255,255)
    assert button.getpixel((20,35)) == (51,119,187,255)
    print("PASS painted button through a narrow glyph")
finally:
    process.terminate()
    process.wait(timeout=6)

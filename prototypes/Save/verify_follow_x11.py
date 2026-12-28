"""Run window-based review in private Xvfb. Exercise movement, resizing, occlusion and loss."""
import ctypes as c
import io
from pathlib import Path
import subprocess as sp
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import office_x11 as ui
from file_card_x11 import key

home = ui.launch()
x,d = ui.x,ui.d
x.XDefaultRootWindow.restype = c.c_ulong
root = x.XDefaultRootWindow(d)
x.XCreateGC.restype = c.c_void_p
x.XCreateGC.argtypes = [c.c_void_p,c.c_ulong,c.c_ulong,c.c_void_p]
folder = Path("env/data/history")


def target(title, color=0xff0000):
    w = x.XCreateSimpleWindow(d,root,20,50,320,200,0,0,color)
    x.XStoreName(d,w,title.encode())
    x.XMapRaised(d,w)
    ui.flush(.3)
    return w


def paint(w, color, scale=1):
    gc = c.c_void_p(x.XCreateGC(d,w,0,None))
    x.XSetForeground(d,gc,color)
    x.XFillRectangle(d,w,gc,80*scale,50*scale,160*scale,100*scale)
    x.XFreeGC(d,gc)
    ui.flush(.35)


def locate(title):
    ui.window(title)
    ui.flush(.55)
    return ui.window(title)


def choose(w,existing=False):
    _,_,h,a,b = locate("FlyPin · 截图历史")
    x.XRaiseWindow(d,w)
    ui.flush()
    ui.click(a+(380 if existing else 298),b+h-33)
    dialog,*_ = locate("窗口复拍 · 选择窗口")
    key(dialog,"Home","Return")
    _,width,height,left,top = locate("选择截图区域")
    scale = min(width/320,height/200)
    cx,cy = left+width//2,top+height//2
    ui.move(cx-round(80*scale),cy-round(50*scale))
    ui.button(1,1)
    ui.move(cx+round(80*scale),cy+round(50*scale))
    ui.button(1,0)
    if existing:
        key(locate("FlyPin · 复拍对照")[0],"Escape")
    return locate("FlyPin · 正在跟随窗口")


def take(ok=True):
    _,width,height,a,b = locate("FlyPin · 正在跟随窗口")
    ui.click(a+width-67,b+height-51)
    if ok:
        key(locate("FlyPin · 复拍对照")[0],"Escape")
    else:
        for _ in range(40):
            if "正在跟随窗口" not in sp.check_output(["xwininfo","-root","-tree"]).decode():
                return
            ui.flush()
        raise AssertionError("Lost target still followed")


def check(n, rgb=None, scale=1):
    files = sorted(folder.glob("*.flypin"))
    assert len(files)==n,files
    with ZipFile(files[-1]) as z:
        a = ET.fromstring(z.read("review.xml")).find("Anchor")
        assert a.findtext("CaptureSource")=="window" and a.find("Area") is None
        rect = tuple(int(a.findtext("Selection/"+k)) for k in ("X","Y","Width","Height"))
        assert rect == tuple(v*scale for v in (80,50,160,100)),rect
        def color(name,value):
            image = ui.Image.open(io.BytesIO(z.read(name))).convert("RGB")
            assert image.size == (160,100) and image.getcolors() == [(16000,value)],image.getcolors()
        color("baseline.png",(0,255,0))
        if rgb:
            color("retake.png",rgb)
    return [p.read_bytes() for p in files]


with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        key(locate("保存图片")[0],"ctrl+h")
        win = target("Review target")
        paint(win,0x00ff00)
        choose(win)
        initial = check(1)
        x.XMoveWindow(d,win,30,360)
        cover = target("Cover",0xffff00)
        x.XMoveWindow(d,cover,30,360)
        paint(win,0x0000ff)
        assert ui.grab_area(140,430,8,8).getpixel((4,4))==(255,255,0)
        take()
        assert check(2,(0,0,255))[:1] == initial
        print("PASS moved target behind yellow cover")
        x.XMoveResizeWindow(d,win,20,30,640,400)
        ui.flush(.3)
        paint(win,0xff00ff,2)
        take()
        saved = check(3,(255,0,255),2)
        print("PASS scaled crop and normalization")
        x.XUnmapWindow(d,win)
        ui.flush(.2)
        take(False)
        assert check(3,(255,0,255),2)==saved
        replacement = target("Review target")
        paint(replacement,0x112233)
        choose(replacement,True)
        saved = check(4,(17,34,51))
        x.XDestroyWindow(d,replacement)
        target("Review target",0x556677)
        take(False)
        assert check(4,(17,34,51))==saved
        print("PASS hidden target, explicit reconnect, destroyed target and same-title replacement refused")
    finally:
        app.terminate()

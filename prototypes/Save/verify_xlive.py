"""Select an actual X11 client and read the named pixmap under full occlusion."""
import ctypes as c
from pathlib import Path
import subprocess as sp
import time

from PIL import Image
from effects_x11 import read
from file_card_x11 import key
import office_x11 as ui

home=ui.launch()
x,d=ui.x,ui.d
x.XDefaultRootWindow.restype=c.c_ulong
root=x.XDefaultRootWindow(d)
x.XCreateSimpleWindow.restype=c.c_ulong
x.XCreateGC.restype=c.c_void_p
x.XCreateGC.argtypes=[c.c_void_p,c.c_ulong,c.c_ulong,c.c_void_p]


def window(title,color):
    win=x.XCreateSimpleWindow(d,root,25,60,320,200,0,0,color)
    x.XStoreName(d,win,title.encode())
    x.XMapRaised(d,win)
    ui.flush()
    return win


def paint(win,color):
    gc=c.c_void_p(x.XCreateGC(d,win,0,None))
    x.XSetForeground(d,gc,color)
    x.XFillRectangle(d,win,gc,80,50,160,100)
    x.XFreeGC(d,gc)
    ui.flush(.4)


def solid(pin,color):
    pixels=read(pin)
    assert pixels.size==(160,100),pixels.size
    assert pixels.tobytes()==Image.new("RGBA",pixels.size,color).tobytes(),pixels.getextrema()


def chooser():
    key(editor,"ctrl+shift+l")
    dialog,*_=ui.window("实时窗口贴图 · 选择窗口")
    return dialog


def choose(win,keyboard=False):
    x.XRaiseWindow(d,win)
    ui.flush()
    dialog=chooser()
    _,dw,dh,dx,dy=ui.window("实时窗口贴图 · 选择窗口")
    ui.flush(.4)
    if keyboard:
        key(dialog,"Home","Return")
    else:
        ui.click(dx+90,dy+65)
        ui.click(dx+dw-60,dy+dh-32)
    picker,w,h,left,top=ui.window("选择截图区域")
    ui.flush(.6)
    scale=min(w/320,h/200)
    a,b=left+w//2,top+h//2
    ui.move(a-round(80*scale),b-round(50*scale))
    ui.button(1,1)
    ui.move(a+round(80*scale),b+round(50*scale))
    ui.button(1,0)
    pin,*_=ui.window("FlyPin 贴图 · 实时")
    ui.flush(.5)
    return pin


def wait_end(pin):
    for _ in range(60):
        title=sp.check_output(["xwininfo","-id",str(pin)]).decode()
        if " · 实时" not in title:
            break
        time.sleep(.1)
    else:
        raise AssertionError("Live pin never froze")
    assert app.poll() is None


with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        editor,*_=ui.window("保存图片")
        ui.flush(.6)
        win=window("FlyPin X11 source",0xff0000)
        paint(win,0x00ff00)
        key(chooser(),"Escape")
        assert "选择截图区域" not in sp.check_output(["xwininfo","-root","-tree"]).decode()
        print("PASS dismiss live selection")
        pin=choose(win)
        solid(pin,"lime")
        x.XMoveWindow(d,win,40,500)
        ui.flush()
        cover=window("Occluding client",0xffff00)
        x.XMoveWindow(d,cover,40,500)
        ui.flush(.4)
        paint(win,0x0000ff)
        assert ui.grab_area(150,570,8,8).getpixel((3,3))==(255,255,0)
        solid(pin,"blue")
        print("PASS real pointer crop, movement and update behind opaque yellow window")
        key(pin,"f")
        wait_end(pin)
        paint(win,0xff00ff)
        solid(pin,"blue")
        key(pin,"Escape")
        x.XDestroyWindow(d,cover)
        ui.flush()
        for reason in ("resize","unmap","destroy"):
            x.XMoveResizeWindow(d,win,25,60,320,200)
            x.XMapRaised(d,win)
            ui.flush()
            paint(win,0x00ff00)
            pin=choose(win,keyboard=True)
            solid(pin,"lime")
            if reason=="resize":
                x.XResizeWindow(d,win,380,240)
            elif reason=="unmap":
                x.XUnmapWindow(d,win)
            else:
                x.XDestroyWindow(d,win)
            ui.flush()
            wait_end(pin)
            solid(pin,"lime")
            key(pin,"Escape")
            print("PASS freeze last frame after",reason)
        assert not list(Path("env/data/pin-prototype").glob("*"))
        print("PASS no pin persistence")
    finally:
        if app.poll() is None:
            app.terminate()

"""Start a private IBus input method for the X11 editor tests."""
import os
import subprocess as sp
import time

import office_x11 as ui


def keys(*names):
    sp.run(["xdotool","key","--delay","85",*names], check=True,timeout=5)
    ui.flush(.25)


def launch(*, timeout=145):
    home = ui.launch(timeout=timeout)
    runtime = home/"runtime"
    runtime.mkdir(mode=0o700)
    os.environ.update(XDG_RUNTIME_DIR=str(runtime),XMODIFIERS="@im=ibus",GTK_IM_MODULE="ibus",
                      LC_ALL="C.UTF-8",IBUS_USE_PORTAL="0")
    sp.run(["ibus-daemon","--daemonize","--xim"],check=True)
    time.sleep(1)
    import gi
    gi.require_version("IBus","1.0")
    from gi.repository import IBus
    IBus.init()
    bus = IBus.Bus.new()
    for _ in range(50):
        if bus.is_connected():
            break
        time.sleep(.2)
    assert bus.is_connected()
    assert bus.set_global_engine("libpinyin")
    assert bus.get_global_engine().get_name()=="libpinyin"
    return home


def focus(title):
    handle,w,h,x,y = ui.window(title)
    ui.x.XSetInputFocus(ui.d,handle,2,0)
    ui.flush(.6)
    return w,h,x,y


def paste(value):
    sp.run(["xclip","-selection","clipboard","-i"],input=value.encode(),check=True)
    keys("ctrl+a","ctrl+v")


def selected():
    keys("ctrl+a","ctrl+c")
    return sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode().replace("\r","")

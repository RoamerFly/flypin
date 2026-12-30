"""X215 long-capture pointer endpoints on two fresh, private X11 seats."""
import ctypes as c
import io
import json
import os
from pathlib import Path
import random
import shutil
import subprocess as sp
import sys
import tempfile
import time


def launch(binary,cases):
    assert cases and len(set(cases))==len(cases) and set(cases)<={"inside","outside"}
    failed=[]
    for mode in cases:
        out=Path.cwd()/"artifacts/parity/x11"/("scroll-pointer-"+mode)
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-xpointer-",dir=os.environ["RUNNER_TEMP"]) as temp:
            app=Path(temp)/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            data=app/"env/data"
            data.mkdir(parents=True)
            (data/"long-capture.json").write_text(json.dumps(dict(LongHorizontal=False,LongTrimReverse=True,
                LongIncludeCursor=True,LongShortcuts=True)))
            env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                     XDG_CACHE_HOME=temp+"/cache",XDG_DATA_HOME=temp+"/data",GDK_BACKEND="x11",
                     XDG_SESSION_TYPE="x11",FLYPIN_XVFB="1",NO_AT_BRIDGE="1",LANG="C.UTF-8")
            for key in ("DISPLAY","WAYLAND_DISPLAY","WAYLAND_SOCKET","DBUS_SESSION_BUS_ADDRESS","XDG_CURRENT_DESKTOP"):
                env.pop(key,None)
            try:
                sp.run(["dbus-run-session","--","xvfb-run","-a","-s","-screen 0 1600x1000x24 -dpi 96 -nolisten tcp",
                        sys.executable,"-Bu",Path(__file__).resolve(),"--seat",mode,out],
                       env=env,cwd=app,check=True,timeout=65)
            except (sp.CalledProcessError,sp.TimeoutExpired):
                failed.append(mode)
            finally:
                if (app/"scroll-state.txt").exists():
                    shutil.copy2(app/"scroll-state.txt",out/"layout.txt")
    if failed:
        raise SystemExit("Failed X11 scroll pointer: "+str(failed))


def tray():
    from gi.repository import Gio,GLib
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    dbus="org.freedesktop.DBus"
    name="org.kde.StatusNotifierWatcher"
    V=GLib.Variant
    assert bus.call_sync(dbus,"/org/freedesktop/DBus",dbus,"RequestName",
                         V("(su)",(name,4)),None,0,4000,None).unpack()==(1,)
    node=Gio.DBusNodeInfo.new_for_xml(f"""<node><interface name="{name}">
        <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
        <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
        <property name="ProtocolVersion" type="i" access="read"/>
        <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
    </interface></node>""")
    icons=[]
    def receive(conn,sender,path,interface,method,args,reply):
        item,=args.unpack()
        icons.append(sender+item if item.startswith("/") else item+"/StatusNotifierItem")
        reply.return_value(V("()",()))
    def prop(conn,sender,path,interface,key):
        return {"IsStatusNotifierHostRegistered":V("b",True),"ProtocolVersion":V("i",0),
                "RegisteredStatusNotifierItems":V("as",icons)}[key]
    bus.register_object("/StatusNotifierWatcher",node.interfaces[0],receive,prop)
    return bus,icons


def cursor():
    class Cursor(c.Structure):
        _fields_=[("x",c.c_short),("y",c.c_short),("w",c.c_ushort),("h",c.c_ushort),
                  ("hx",c.c_ushort),("hy",c.c_ushort),("serial",c.c_ulong),("pixels",c.POINTER(c.c_ulong))]
    x11,fixes=c.CDLL("libX11.so.6"),c.CDLL("libXfixes.so.3")
    x11.XOpenDisplay.restype=c.c_void_p
    display=c.c_void_p(x11.XOpenDisplay(None))
    assert display.value
    fixes.XFixesGetCursorImage.restype=c.POINTER(Cursor)
    handle=fixes.XFixesGetCursorImage(display)
    try:
        data=handle.contents
        assert 0<data.w<=512 and 0<data.h<=512
        return (data.x,data.y,data.w,data.h,data.hx,data.hy),[p&0xffffffff for p in data.pixels[:data.w*data.h]]
    finally:
        x11.XFree(handle)
        x11.XCloseDisplay(display)


def check(mode,out):
    from PIL import Image,ImageChops,ImageDraw
    import gi
    gi.require_version("Gtk","3.0")
    gi.require_version("Gdk","3.0")
    from gi.repository import Gdk,GdkPixbuf,Gtk,GLib
    app=None
    wheels=[]
    trace=Path("scroll-state.txt")
    def state():
        lines=trace.read_text().splitlines() if trace.is_file() else []
        return lines[-1] if lines else ""
    def wait(predicate,label,timeout=9):
        stop=time.monotonic()+timeout
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if predicate():
                return
            if time.monotonic()>=stop or app is not None and app.poll() is not None:
                raise AssertionError((label,state(),wheels))
            time.sleep(.015)
    def settle(duration):
        until=time.monotonic()+duration
        wait(lambda:time.monotonic()>=until,"settle")
    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],text=True,timeout=4).strip()
    def pixbuf(image):
        alpha=image.mode=="RGBA"
        return GdkPixbuf.Pixbuf.new_from_bytes(GLib.Bytes.new(image.tobytes()),GdkPixbuf.Colorspace.RGB,
                alpha,8,image.width,image.height,image.width*(4 if alpha else 3))
    # Install a known, binary-alpha 19x19 native cross on the GTK source.
    # The expected composition comes from the fixture, not FlyPin's reader.
    icon=Image.new("RGBA",(19,19))
    draw=ImageDraw.Draw(icon)
    for w,color in ((3,"black"),(1,"white")):
        draw.line((9,0,9,18),fill=color,width=w)
        draw.line((0,9,18,9),fill=color,width=w)
    pixels=[(a<<24)|(r<<16)|(g<<8)|b for r,g,b,a in icon.getdata()]
    cross=Gdk.Cursor.new_from_pixbuf(Gdk.Display.get_default(),pixbuf(icon),9,9)
    def move(point):
        xd("mousemove",*point)
        settle(.17)
        actual,values=cursor()
        assert actual==(*point,19,19,9,9) and values==pixels,("wrong GTK cross",actual,point)

    bus,icons=tray()
    window=Gtk.Window(title="FlyPin X11 scroll receiver")
    window.set_decorated(False)
    window.set_position(Gtk.WindowPosition.CENTER)
    receiver=Gtk.EventBox()
    window.add(receiver)
    view=Gtk.Image()
    receiver.add(view)
    receiver.add_events(Gdk.EventMask.SCROLL_MASK)
    document=Image.frombytes("RGB",(480,360),random.Random(6011).randbytes(480*360*3))
    def paint(pos):
        surface=Image.new("RGB",(1100,700),"#384a62")
        surface.paste(document.crop((0,pos,480,pos+240)),(245,146))
        view.set_from_pixbuf(pixbuf(surface))
    def wheel(_,event):
        direction=1 if event.direction==Gdk.ScrollDirection.DOWN else -1 if event.direction==Gdk.ScrollDirection.UP else 0
        pos=(wheels[-1][1] if wheels else 0)+direction*60
        wheels.append((direction,pos))
        paint(pos)
        return True
    receiver.connect("scroll-event",wheel)
    paint(0)
    window.show_all()
    wait(window.is_active,"GTK foreground")
    receiver.get_window().set_cursor(cross)
    _,ox,oy=receiver.get_window().get_origin()
    x,y=ox+245,oy+146
    first=(x+138,y+180)
    outside=(x-44,y+110)
    final=(x+285,y+97)
    move(first)
    with (out/"application.log").open("wb") as log:
        app=sp.Popen(["./FlyPin.Save"],stdout=log,stderr=sp.STDOUT)
    try:
        wait(lambda:icons and state()=="resident" and window.is_active(),"F1 ready",14)
        settle(.55)
        xd("key","F1")
        wait(lambda:state()=="picker","physical F1",14)
        settle(.6)
        xd("mousemove",x,y,"sleep",".1","mousedown",1,"sleep",".15","mousemove",x+240,y+120,
           "sleep",".1","mousemove",x+480,y+240,"sleep",".13","mouseup",1)
        wait(lambda:state()==f"toolbar {x} {y} 480 240","exact 480x240 selection")
        settle(.25)
        xd("key","l")
        def stitched(h):
            return state().startswith(f"long 480×{h} ")
        wait(lambda:stitched(240),"physical L")
        settle(.65)
        def roll(point,button,next_y):
            move(point)
            count=len(wheels)
            xd("click",button)
            wait(lambda:len(wheels)>count,"GTK wheel")
            assert wheels[count:]==[(1 if button==5 else -1,next_y)],wheels
            wait(lambda:stitched(240+next_y),"stitch "+str(240+next_y))
            settle(.46)
            assert stitched(240+next_y) and cursor()[0][:2]==point,(state(),point)
        # At +60, hotspot y=240 is the first deleted row when reversing
        # to zero. Its top nine rows still overlap the shortened document.
        roll(first,5,60)
        if mode=="inside":
            roll((x+215,y+180),5,120)
            roll(final,4,60)
        else:
            roll(outside,4,0)
            roll(outside,5,60)
        lx,ly,bx,by=map(int,state().split()[2:6])
        expected=document.crop((0,0,480,300))
        if mode=="inside":
            xd("mousemove",lx,ly,"click",1)
            wait(lambda:stitched(300) and state().endswith(" True"),"keyboard focus on strip")
            move(final)
            settle(.55)
            assert cursor()[0][:2]==final and state().endswith(" True")
            expected.paste(icon,(285-9,157-9),icon)
            xd("key","ctrl+c")
        else:
            assert not (x<=bx<x+480 and y<=by<y+240)
            xd("mousemove",bx,by,"sleep",".15","click",1)
        wait(lambda:state()=="resident","long capture closed")
        clip=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        wait(clip.wait_is_image_available,"native GTK clipboard")
        data=clip.wait_for_image()
        assert data
        with Image.open(io.BytesIO(data.save_to_bufferv("png",[],[])[1])) as png:
            actual=png.convert("RGB")
        actual.save(out/"copied.png")
        expected.save(out/"expected.png")
        assert actual.size==expected.size,actual.size
        diff=ImageChops.difference(actual,expected).getbbox()
        assert not diff,("unexpected clipboard pixels",diff)
        detail=(f"F06-11 X11 {mode}, F1 480x240 L, GTK wheel {wheels}, "
                +("Ctrl+C one cross at 285,157" if mode=="inside" else "Copy, trimmed hotspot row 240 never returns")
                +", 480x300 all 144000 RGB pixels match")
        (out/"checks.txt").write_text(detail+"\nPASS\n")
        print(f"::notice title=X11 pointer {mode}::{detail}")
    finally:
        if app.poll() is None:
            app.terminate()
            try:
                app.wait(timeout=3)
            except sp.TimeoutExpired:
                app.kill()
                app.wait()
        window.destroy()


if __name__=="__main__":
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        launch(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:])
    else:
        mode,out=sys.argv[2],Path(sys.argv[3])
        assert mode in ("inside","outside") and "xvfb-run." in os.environ["XAUTHORITY"]
        assert Path.home().parent==Path(os.environ["RUNNER_TEMP"]) and Path.home().name.startswith("flypin-xpointer-")
        assert not os.getenv("WAYLAND_DISPLAY") and Path.cwd()==Path.home()/"FlyPin"
        with (out/"openbox.log").open("wb") as log:
            wm=sp.Popen(["openbox"],stdout=log,stderr=sp.STDOUT)
        try:
            for _ in range(65):
                if b"window id" in sp.check_output(["xprop","-root","_NET_SUPPORTING_WM_CHECK"]):
                    break
                time.sleep(.1)
            else:
                raise RuntimeError("No Openbox")
            check(mode,out)
        except Exception as error:
            lines=Path("scroll-state.txt")
            tail=lines.read_text().splitlines()[-6:] if lines.is_file() else []
            app=out/"application.log"
            info=app.read_text(errors="replace")[-250:] if app.is_file() else ""
            print(f"::error title=X11 pointer {mode}::{error}, {tail}, {info}".replace("\n"," / ")[:850])
            raise
        finally:
            wm.terminate()
            wm.wait(timeout=4)

"""Long-capture pointer and directed-wheel cases on fresh private X11 seats."""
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


AUTO=("auto-up","auto-down","auto-right")


def launch(binary,cases):
    assert cases and len(set(cases))==len(cases) and set(cases)<={"inside","outside",*AUTO}
    failed=[]
    for mode in cases:
        out=Path.cwd()/"artifacts/parity/x11"/("scroll-pointer-"+mode)
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-xpointer-",dir=os.environ["RUNNER_TEMP"]) as temp:
            app=Path(temp)/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            data=app/"env/data"
            data.mkdir(parents=True)
            (data/"long-capture.json").write_text(json.dumps(dict(LongHorizontal=mode=="auto-right",
                LongTrimReverse=mode not in AUTO,LongIncludeCursor=mode not in AUTO,LongShortcuts=True)))
            env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                     XDG_CACHE_HOME=temp+"/cache",XDG_DATA_HOME=temp+"/data",GDK_BACKEND="x11",
                     XDG_SESSION_TYPE="x11",FLYPIN_XVFB="1",NO_AT_BRIDGE="1",LANG="C.UTF-8")
            for key in ("DISPLAY","WAYLAND_DISPLAY","WAYLAND_SOCKET","DBUS_SESSION_BUS_ADDRESS","XDG_CURRENT_DESKTOP"):
                env.pop(key,None)
            if mode in AUTO:
                env["FLYPIN_X11_AUTO"]="1"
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
    horizontal=mode=="auto-right"
    if mode in AUTO:
        gi.require_version("GdkX11","3.0")
        from gi.repository import GdkX11
        stray=[]
        other=Gtk.Window(title="FlyPin X11 focus peer")
        other.set_decorated(False)
        other.set_default_size(146,88)
        other.move(12,12)
        other.add_events(Gdk.EventMask.SCROLL_MASK)
        other.connect("scroll-event",lambda _,event:stray.append(event.direction) or True)
        other.show_all()
        wait(other.is_active,"focus peer mapped")
        peer=GdkX11.X11Window.get_xid(other.get_window())
    window=Gtk.Window(title="FlyPin X11 scroll receiver")
    window.set_decorated(False)
    window.set_position(Gtk.WindowPosition.CENTER)
    receiver=Gtk.EventBox()
    window.add(receiver)
    view=Gtk.Image()
    receiver.add(view)
    receiver.add_events(Gdk.EventMask.SCROLL_MASK)
    size=((720,240) if horizontal else (480,480)) if mode in AUTO else (480,360)
    document=Image.frombytes("RGB",size,random.Random(6011).randbytes(size[0]*size[1]*3))
    def paint(pos):
        surface=Image.new("RGB",(1100,700),"#384a62")
        rect=(pos,0,pos+480,240) if horizontal else (0,pos,480,pos+240)
        surface.paste(document.crop(rect),(245,146))
        view.set_from_pixbuf(pixbuf(surface))
    def wheel(_,event):
        if mode in AUTO:
            button={Gdk.ScrollDirection.UP:4,Gdk.ScrollDirection.DOWN:5,
                    Gdk.ScrollDirection.LEFT:6,Gdk.ScrollDirection.RIGHT:7}.get(event.direction,0)
            before=wheels[-1][1] if wheels else 120
            pos=max(0,min(240,before+(60 if button in (5,7) else -60)))
            wheels.append((button,pos,int(event.x_root),int(event.y_root),bool(event.send_event),other.is_active()))
            (out/"wheels.json").write_text(json.dumps(wheels))
            if pos!=before:
                paint(pos)
            return True
        direction=1 if event.direction==Gdk.ScrollDirection.DOWN else -1 if event.direction==Gdk.ScrollDirection.UP else 0
        pos=(wheels[-1][1] if wheels else 0)+direction*60
        wheels.append((direction,pos))
        paint(pos)
        return True
    receiver.connect("scroll-event",wheel)
    paint(120 if mode in AUTO else 0)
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
        if mode in AUTO:
            return auto_case(mode,out,document,x,y,wheels,other,peer,stray,xd,wait,settle,state)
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
        if mode in AUTO:
            other.destroy()


def auto_case(mode,out,document,x,y,wheels,other,peer,stray,xd,wait,settle,state):
    """Use the normal toolbar, XCB wheel and X11 desktop reader end to end."""
    # Observe the incoming X11 wire event before GDK's pointer-window check.
    # This is a process-local filter on the disposable GTK receiver only.
    class ButtonEvent(c.Structure):
        _fields_=[("type",c.c_int),("serial",c.c_ulong),("sent",c.c_int),("display",c.c_void_p),
                  ("window",c.c_ulong),("root",c.c_ulong),("child",c.c_ulong),("time",c.c_ulong),
                  ("x",c.c_int),("y",c.c_int),("root_x",c.c_int),("root_y",c.c_int),
                  ("state",c.c_uint),("button",c.c_uint),("same_screen",c.c_int)]
    raw=[]
    callback=c.CFUNCTYPE(c.c_int,c.POINTER(ButtonEvent),c.c_void_p,c.c_void_p)
    @callback
    def observe(address,event,data):
        b=address.contents
        if b.type in (4,5) and b.sent and b.button in (4,5,6,7):
            raw.append((b.type,b.button,b.root_x,b.root_y,b.window))
        return 0  # GDK_FILTER_CONTINUE
    gdk=c.CDLL("libgdk-3.so.0")
    for func in (gdk.gdk_window_add_filter,gdk.gdk_window_remove_filter):
        func.argtypes=[c.c_void_p,callback,c.c_void_p]
        func.restype=None
    gdk.gdk_window_add_filter(None,observe,None)
    try:
        check_auto(mode,out,document,x,y,wheels,other,peer,stray,xd,wait,settle,state,raw)
    finally:
        gdk.gdk_window_remove_filter(None,observe,None)
        (out/"x11-events.json").write_text(json.dumps(raw))
        print(f"::notice title=X11 {mode} native input::{len(raw)} button events {raw[:4]}, GTK {wheels[-5:]}")


def check_auto(mode,out,document,x,y,wheels,other,peer,stray,xd,wait,settle,state,raw):
    from gi.repository import Gdk,Gtk
    from PIL import Image,ImageChops
    horizontal=mode=="auto-right"
    manual,button,positions,crop={
        "auto-up":([(5,180),(4,120),(4,60)],4,[0,0,0,0],(0,0,480,420)),
        "auto-down":([(4,60),(5,120),(5,180)],5,[240,240,240,240],(0,60,480,480)),
        # As in 1.0.1, manual left never changes the horizontal auto direction.
        "auto-right":([(6,60)],7,[120,180,240,240,240,240],(60,0,720,240)),
    }[mode]
    point=x+72,y+70
    center=x+240,y+120
    def dimensions():
        return state().split()[1] if state().startswith("long ") else None
    assert state().split()[7:9]==["True",str(int(horizontal))],state()
    xd("mousemove",*point)
    settle(.2)
    low=high=120
    for i,(key,pos) in enumerate(manual):
        xd("click",key)
        wait(lambda:len(wheels)>i,"manual GTK wheel")
        assert len(wheels)==i+1 and wheels[i][:5]==(key,pos,*point,False),wheels
        low,high=min(low,pos),max(high,pos)
        expected=f"{480+high-low}×240" if horizontal else f"480×{240+high-low}"
        wait(lambda:dimensions()==expected,"manual stitch "+expected)
        settle(.65)
        assert dimensions()==expected,state()
    before=len(wheels)
    ax,ay=map(int,state().split()[2:4])
    assert not (x<=ax<x+480 and y<=ay<y+240)
    xd("mousemove",ax,ay,"sleep",".12","click",1)
    # A click leaves the physical pointer on FlyPin. GTK 3 may discard
    # directed events while the pointer is over a different toplevel.
    # Collect that case separately before moving to a non-central point.
    wait(lambda:len(raw)>=2 or len(wheels)>before,"X11 ButtonPress/Release at GTK")
    missed=0
    pointer_expected=(ax,ay)
    if len(wheels)==before:
        wait(lambda:"画面连续未变，已停止自动滚动。" in state(),"off-window endpoint")
        assert len(wheels)==before and len(raw)==6,(wheels,raw)
        missed=3
        print(f"::notice title=X11 {mode} pointer on bar::3 delivered pairs {raw[:2]}, GTK 0, {state()}")
        # Keep the active toolbar for its A shortcut. Only the test user
        # moves the pointer. The product must neither warp nor take focus.
        xd("mousemove",*point)
        settle(.23)
        xd("key","a")
        pointer_expected=point
    wait(lambda:len(wheels)>before,"first directed wheel")
    assert int(xd("getactivewindow"))!=peer and not other.is_active()
    # The first XCB step has already locked the scroll target. Change keyboard
    # focus without moving or covering it before the next step is issued.
    xd("windowactivate",peer)
    wait(other.is_active,"GTK peer focus")
    assert int(xd("getactivewindow"))==peer
    wait(lambda:"画面连续未变，已停止自动滚动。" in state(),"three unchanged reads",14)
    settle(.82)
    auto=wheels[before:]
    assert auto==[(button,pos,*center,True,i>0) for i,pos in enumerate(positions)],auto
    assert raw==[(kind,button,*center,raw[0][-1]) for _ in range(missed+len(positions)) for kind in (4,5)],raw
    assert not stray and other.is_active() and int(xd("getactivewindow"))==peer,(stray,state())
    pointer=dict(row.split("=",1) for row in xd("getmouselocation","--shell").splitlines())
    assert (int(pointer["X"]),int(pointer["Y"]))==pointer_expected,pointer
    assert state().split()[6:8]==["False","True"],state()
    expected=document.crop(crop)
    assert dimensions()==f"{expected.width}×{expected.height}",state()
    bx,by=map(int,state().split()[4:6])
    xd("mousemove",bx,by,"sleep",".15","click",1)
    wait(lambda:state()=="resident","close after copying")
    clip=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    wait(clip.wait_is_image_available,"X11 clipboard image")
    data=clip.wait_for_image()
    assert data
    with Image.open(io.BytesIO(data.save_to_bufferv("png",[],[])[1])) as png:
        actual=png.convert("RGB")
    actual.save(out/"copied.png")
    expected.save(out/"expected.png")
    assert actual.size==expected.size,actual.size
    assert ImageChops.difference(actual,expected).getbbox() is None,"GTK document pixels differ"
    assert wheels[before:]==auto and not stray
    detail=(f"F06-07 X11 {mode} GTK manual {manual}, directed button {button} at {center} "
            f"positions {positions}, focus switched to {peer} after first step, no stray wheel, "
            f"three stationary reads, clipboard {actual.width}x{actual.height} exact, "
            f"pointer {pointer_expected}, toolbar-only GTK drops {missed}")
    (out/"checks.txt").write_text(detail+"\nPASS\n")
    print(f"::notice title=X11 {mode}::{detail}")


if __name__=="__main__":
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        launch(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:])
    else:
        mode,out=sys.argv[2],Path(sys.argv[3])
        assert mode in ("inside","outside",*AUTO) and "xvfb-run." in os.environ["XAUTHORITY"]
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

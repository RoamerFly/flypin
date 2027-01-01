"""F06-04 on a private 2048x768 root split into two offset RandR monitors."""
import io
import os
from pathlib import Path
import random
import subprocess as sp
import time


def check_edges(mode,out,tray):
    assert os.getenv("FLYPIN_X11_EDGES")=="1" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert Path.home().parent==Path(os.environ["RUNNER_TEMP"]) and "xvfb-run." in os.environ["XAUTHORITY"]
    assert Path.cwd()==Path.home()/"FlyPin" and not os.getenv("WAYLAND_DISPLAY")

    def run(*args):
        return sp.check_output(list(map(str,args)),text=True,timeout=5).strip()
    def xd(*args):
        return run("xdotool",*args)
    run("xrandr","--setmonitor","left","1024/271x768/203+0+0","screen")
    run("xrandr","--setmonitor","right","1024/181x660/116+1024+108","none")
    heads=run("xrandr","--listactivemonitors")
    (out/"monitors.txt").write_text(heads)
    assert heads.startswith("Monitors: 2") and "right" in heads and "left" in heads,heads

    import gi
    gi.require_version("Gtk","3.0")
    gi.require_version("Gdk","3.0")
    from gi.repository import Gtk,Gdk,GLib,GdkPixbuf
    from PIL import Image,ImageChops

    # The farthest addressable pointer on this root is (2047,767). The
    # selector uses half-open rectangles, so the far edges leave one pixel.
    area=(1024,108,1024,660)
    target,initial={
        "edge-top":((1344,108,480,240),(1130,358,694,44)),
        "edge-overlap":((1344,108,480,240),(1130,358,694,44)),
        "edge-bottom":((1344,527,480,240),(1130,473,694,44)),
        "edge-left":((1024,109,240,658),(1274,109,694,44)),
        "edge-right":((1807,109,240,658),(1103,109,694,44)),
    }[mode]
    scaled=os.getenv("FLYPIN_X11_GAP")=="1"
    if scaled:
        assert mode=="edge-bottom"
        os.environ["AVALONIA_SCREEN_SCALE_FACTORS"]="1.25;1.25"
        # X11 client width truncates 694 * 1.25. Placement reserves 868.
        initial=(1024,527-55-10,867,55)
    x,y,w,h=target
    source=Image.frombytes("RGB",(w,h+64),random.Random(604).randbytes(w*(h+64)*3))
    bus,icons=tray()
    window=Gtk.Window(title="FlyPin offset document")
    window.set_decorated(False)
    window.set_type_hint(Gdk.WindowTypeHint.DESKTOP)
    window.move(0,0)
    view=Gtk.Image()
    window.add(view)
    def paint(offset):
        canvas=Image.new("RGB",(2048,768),"#425265")
        canvas.paste(source.crop((0,offset,w,h+offset)),(x,y))
        view.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(GLib.Bytes.new(canvas.tobytes()),
            GdkPixbuf.Colorspace.RGB,False,8,2048,768,2048*3))
    paint(0)
    window.show_all()
    app=None
    trace=Path("scroll-state.txt")
    def state():
        lines=trace.read_text().splitlines() if trace.is_file() else []
        return lines[-1] if lines else ""
    def wait(check,label,timeout=10):
        end=time.monotonic()+timeout
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if check():
                return
            if time.monotonic()>end or app is not None and app.poll() is not None:
                raise AssertionError((label,state()))
            time.sleep(.018)
    def settle(t):
        end=time.monotonic()+t
        wait(lambda:time.monotonic()>=end,"settle")
    def snap(label,offset):
        path=out/(label+".png")
        run("scrot",path)
        with Image.open(path) as screen:
            actual=screen.convert("RGB").crop((x,y,x+w,y+h))
        diff=ImageChops.difference(actual,source.crop((0,offset,w,h+offset))).getbbox()
        assert not diff,(label,"desktop contaminated",diff)
    def geometry():
        active=xd("getactivewindow")
        assert int(xd("getwindowpid",active))==app.pid,"foreign selector"
        geom=dict(s.split("=",1) for s in xd("getwindowgeometry","--shell",active).splitlines())
        return tuple(int(geom[k]) for k in ("X","Y","WIDTH","HEIGHT"))
    def drag(sx,sy,ex,ey):
        xd("mousemove",sx,sy,"sleep",".14","mousedown",1,"sleep",".15",
           "mousemove",(sx+ex)//2,(sy+ey)//2,"sleep",".2","mousemove",ex,ey,
           "sleep",".18","mouseup",1)
        settle(.52)
    def outside(box):
        a,b,c,d=box
        return a+c<=x or a>=x+w or b+d<=y or b>=y+h
    def layout(label):
        fields=state().split()
        assert fields[0]=="edge" and fields[10]!="none",(label,fields)
        bar=tuple(map(int,fields[6:10]))
        preview=tuple(map(int,fields[10:14]))
        a,b,c,d=bar
        assert a>=1024 and b>=108 and a+c<=2048 and b+d<=768 and (c,d)==initial[2:],(label,bar)
        assert outside(bar) and outside(preview) and min(preview[2:])>0,(label,target,bar,preview)
        assert 0<=preview[0]<=2048-preview[2] and 0<=preview[1]<=768-preview[3],preview
        return bar,tuple(map(int,fields[2:4])),tuple(map(int,fields[4:6]))

    try:
        settle(.55)
        snap("source",0)
        xd("mousemove",1480,395)
        with (out/"application.log").open("wb") as log:
            app=sp.Popen(["./FlyPin.Save"],stdout=log,stderr=sp.STDOUT)
        wait(lambda:icons and state()=="resident","tray",15)
        settle(.5)
        xd("key","F1")
        wait(lambda:state()=="picker","F1",15)
        settle(.5)
        assert geometry()==(0,0,2048,768),geometry()
        xd("key","ctrl+shift+a")
        settle(1.3)
        wait(lambda:state()=="picker","right monitor selector")
        assert geometry()==area,geometry()
        drag(x,y,x+w,y+h)
        wait(lambda:state()==f"toolbar {x-1024} {y-108} {w} {h}","right monitor crop")
        xd("key","l")
        wait(lambda:state().startswith(f"edge {w}×{h} "),"scroll bar")
        settle(.78)
        bar,(gx,gy),_=layout("initial")
        assert bar==initial,(bar,initial)
        snap("initial",0)
        if mode=="edge-top":
            drag(gx,gy,1770,gy+68)
            displaced=tuple(map(int,state().split()[6:10]))
            assert displaced[0]+displaced[2]>2048,("toolbar not outside",displaced)
            print(f"::notice title=X11 recall::bar outside {displaced}")
            xd("key","F1")
            wait(lambda:state().startswith("edge ") and tuple(map(int,state().split()[6:10]))==initial,
                 "F1 recalled original toolbar")
            settle(.4)
            bar,(gx,gy),_=layout("recalled")
        if mode=="edge-overlap":
            # Move into the crop but keep the entire strip on this output.
            # F1 must recover it even if the real capture loop has already
            # hidden it and the WM has not yet reported its new position.
            xd("mousemove",gx,gy,"sleep",".14","mousedown",1,"sleep",".12",
               "mousemove",gx,gy-6,"sleep",".08","mousemove",gx,gy-112,"sleep",".05","mouseup",1)
            wait(lambda:state()=="capture-hidden","capture hid overlapping strip")
            xd("key","F1")
            wait(lambda:state().startswith("edge ") and tuple(map(int,state().split()[6:10]))==initial,
                 "F1 restored the strip outside the document")
            settle(.75)
            moved,_,_=layout("recalled")
            assert moved==initial,(moved,initial)
        else:
            drag(gx,gy,gx+(-22 if mode=="edge-right" else 22),gy+(-82 if mode=="edge-bottom" else 82))
            moved,_,_=layout("moved")
            assert moved!=bar and abs(moved[1]-bar[1])>25,(bar,moved)
        xd("mousemove",560,550)
        settle(.4)
        snap("moved",0)
        paint(64)
        wait(lambda:state().startswith(f"edge {w}×{h+64} "),"live 64px append")
        settle(.42)
        final,_,(bx,by)=layout("stitched")
        snap("stitched",64)
        assert final==moved,(final,moved)
        clip=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        xd("mousemove",bx,by,"sleep",".16","click",1)
        wait(lambda:state()=="resident","real copy button")
        wait(clip.wait_is_image_available,"X11 clipboard PNG")
        data=clip.wait_for_image()
        assert data
        with Image.open(io.BytesIO(data.save_to_bufferv("png",[],[])[1])) as image:
            actual=image.convert("RGB")
        actual.save(out/"copied.png")
        source.save(out/"expected.png")
        assert actual.size==source.size,(actual.size,source.size)
        diff=ImageChops.difference(actual,source).getbbox()
        assert not diff,("clipboard differs",diff)
        detail=(f"F06-04 {mode} offset RandR {area}, selection {target}, bar {initial} -> {moved}, "
                f"preview clear, {'F1 recalled, ' if mode in ('edge-top','edge-overlap') else ''}GTK repaint +64, "
                f"copy {w}x{h+64}, {w*(h+64)} pixels exact")
        (out/"checks.txt").write_text(detail+"\nPASS\n")
        print(f"::notice title=X11 {mode}::{detail}")
    finally:
        if app is not None and app.poll() is None:
            app.terminate()
            try:
                app.wait(timeout=4)
            except sp.TimeoutExpired:
                app.kill()
                app.wait()
        window.destroy()

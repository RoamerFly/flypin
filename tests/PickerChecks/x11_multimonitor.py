"""Cross the boundary of two RandR monitors on a private X server."""
from pathlib import Path
import io
import os
import subprocess as sp
import time

from x11_scroll_pointer import tray


def main():
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and not os.getenv("WAYLAND_DISPLAY")
    assert Path.home().parent==Path(os.environ["RUNNER_TEMP"]) and Path.cwd()==Path.home()/"FlyPin"
    def run(*args):
        return sp.check_output(list(map(str,args)),text=True,timeout=5).strip()
    offset=os.environ.get("FLYPIN_OFFSET_TEST")=="1"
    right="1024/181x660/116+1024+108" if offset else "1024/271x768/203+1024+0"
    for name,rect,port in (("left","1024/271x768/203+0+0","screen"),("right",right,"none")):
        run("xrandr","--setmonitor",name,rect,port)
    heads=run("xrandr","--listactivemonitors")
    print("::notice title=X11 RandR::"+" / ".join(heads.splitlines()))
    assert heads.startswith("Monitors: 2") and "right" in heads and "left" in heads
    import gi
    gi.require_version("Gtk","3.0")
    from gi.repository import Gtk,Gdk,GLib
    from PIL import Image,ImageDraw
    bus,icons=tray()
    canvas=Image.new("RGB",(2048,768))
    draw=ImageDraw.Draw(canvas)
    for i in range(2048):
        draw.line((i,0,i,767),fill=(i%251,43 if i<1024 else 203,(i*7)%239))
    for y in range(0,768,11):
        draw.line((0,y,2047,y),fill=(29,y%253,111))
    canvas.save("canvas.png")
    window=Gtk.Window()
    window.set_decorated(False)
    window.move(0,0)
    window.add(Gtk.Image.new_from_file("canvas.png"))
    window.show_all()
    trace=Path("scroll-state.txt")
    def state():
        return trace.read_text().splitlines()[-1] if trace.exists() and trace.stat().st_size else "-"
    def wait(check,label):
        end=time.monotonic()+14
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if check(): return
            assert time.monotonic()<end,(label,state())
            time.sleep(.02)
    def settle(t):
        end=time.monotonic()+t
        wait(lambda:time.monotonic()>end,"settle")
    def xd(*args):
        return run("xdotool",*args)
    settle(.6)
    run("scrot","reference.png")
    assert Image.open("reference.png").convert("RGB").tobytes()==canvas.tobytes(),"canvas geometry"
    clip=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    xd("mousemove",1500,490)
    app=sp.Popen(["./FlyPin.Save"])
    try:
        wait(lambda:icons and state()=="resident","tray ready")
        settle(.5)
        xd("key","F1")
        wait(lambda:state()=="picker","global F1")
        settle(.5)
        if offset:
            def geometry():
                active=xd("getactivewindow")
                owner=int(xd("getwindowpid",active))
                assert owner==app.pid,("wrong foreground",owner,app.pid,state())
                g=dict(s.split("=",1) for s in xd("getwindowgeometry","--shell",active).splitlines())
                return tuple(int(g[k]) for k in ("X","Y","WIDTH","HEIGHT"))
            seen=[geometry()]
            assert seen==[(0,0,2048,768)],seen
            for key,expected in [("ctrl+shift+a",(1024,108,1024,660)),
                                 ("ctrl+Tab",(0,0,1024,768)),
                                 ("ctrl+shift+Tab",(1024,108,1024,660))]:
                xd("key",key)
                settle(1.3)
                wait(lambda:state()=="picker",key)
                seen.append(geometry())
                assert seen[-1]==expected,(key,seen)
            xd("mousemove",1785,535,"sleep",.15,"mousedown",1,"sleep",.15,
               "mousemove",1500,421,"sleep",.12,"mousemove",1170,247,"sleep",.2,"mouseup",1)
            wait(lambda:state()=="toolbar 146 139 615 288","reverse selection on offset display")
            xd("key","Return")
            wait(clip.wait_is_image_available,"offset PNG")
            raw=clip.wait_for_image().save_to_bufferv("png",[],[])[1]
            got=Image.open(io.BytesIO(raw)).convert("RGB")
            expected=canvas.crop((1170,247,1785,535))
            assert got.size==expected.size and got.tobytes()==expected.tobytes(),got.size
            got.save(Path(os.environ["FLYPIN_DUAL_OUTPUT"])/"offset.png")
            print(f"::notice title=F01-03 offset::single, next, previous {seen}. Reversed 177120 exact RGB pixels.")
            return
        xd("mousemove",765,170,"sleep",.15,"mousedown",1,"sleep",.15,"mousemove",985,250,
           "sleep",.2,"mousemove",1325,410,"sleep",.2,"mouseup",1)
        wait(lambda:state()=="toolbar 765 170 560 240","selection across seam")
        xd("key","Return")
        wait(clip.wait_is_image_available,"PNG")
        raw=clip.wait_for_image().save_to_bufferv("png",[],[])[1]
        got=Image.open(io.BytesIO(raw)).convert("RGB")
        ref=canvas.crop((765,170,1325,410))
        assert got.size==ref.size and got.tobytes()==ref.tobytes(),("seam",got.size)
        print("::notice title=F01-03 X11::F1 from right monitor, drag across x=1024, Enter, 134400 exact RGB pixels from (765,170) including both edges.")
    finally:
        if app.poll() is None: app.terminate()
        app.wait(timeout=6)


if __name__=="__main__":
    try:
        main()
    except Exception as error:
        print("::error title=X11 multi::"+repr(error)[:400])
        raise

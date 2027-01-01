"""Independently move, cover, resize and unmap a real GTK window during X11 retakes."""
from pathlib import Path
import os
import subprocess as sp
import time


def main():
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert Path.cwd()==Path.home()/"FlyPin" and Path.home().parent==Path(os.environ["RUNNER_TEMP"])
    assert "xvfb-run." in os.environ["XAUTHORITY"] and not os.getenv("WAYLAND_DISPLAY")
    import gi
    gi.require_version("Gtk","3.0")
    from gi.repository import Gtk,GLib,GdkPixbuf
    mixed=os.getenv("FLYPIN_RETAKE_MIXED")=="1"
    drag=os.getenv("FLYPIN_RETAKE_DRAG")=="1"
    if drag: assert mixed and not os.getenv("FLYPIN_RETAKE_NOTES")
    if mixed:
        gi.require_version("GdkX11","3.0")
        from gi.repository import GdkX11
        assert os.getenv("AVALONIA_SCREEN_SCALE_FACTORS")=="1.25;1.5"
        assert not os.getenv("FLYPIN_RETAKE_F2")
    for name,offset,output in [("left",0,"screen"),("right",1024,"none")]:
        sp.run(["xrandr","--setmonitor",name,f"1024/271x768/203+{offset}+0",output],check=True)
    if mixed:
        monitors=sp.check_output(["xrandr","--listactivemonitors"],text=True)
        assert "Monitors: 2" in monitors and all(f"+{x}+0" in monitors for x in (0,1024)),monitors
        print(monitors)
    def settle(seconds):
        end=time.monotonic()+seconds
        while time.monotonic()<end:
            while GLib.MainContext.default().iteration(False): pass
            time.sleep(.01)
    def window(x,y):
        w=Gtk.Window()
        w.set_decorated(False)
        w.set_default_size(480,300)
        w.move(x,y)
        return w
    def solid(color):
        bmp=GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB,False,8,440,260)
        bmp.fill(color)
        return bmp
    win=window(1200,180)
    image=Gtk.Image.new_from_pixbuf(solid(0xff7733ff))
    win.add(image)
    win.show_all()
    settle(.75)
    xid=win.get_window().get_xid() if mixed else None
    notes=os.getenv("FLYPIN_RETAKE_NOTES")=="1"
    if notes: Path("gtk-pid").write_text(str(os.getpid()))
    if mixed: Path("gtk-window").write_text(f"{os.getpid()} {xid}")
    reveal=os.getenv("FLYPIN_RETAKE_REVEAL")=="1"
    cover=window(1310,225)
    if reveal: cover.add(Gtk.Image.new_from_pixbuf(solid(0xff00ffff)))
    app=sp.Popen(["./FlyPin.Save"],stdout=sp.PIPE,stderr=sp.STDOUT,text=True)
    log=Path(os.environ["FLYPIN_DUAL_OUTPUT"])/"review.txt"
    try:
        end=time.monotonic()+55
        req=Path("request")
        while app.poll() is None:
            assert time.monotonic()<end
            settle(.04)
            if not req.exists() or not (name:=req.read_text()): continue
            req.unlink()
            if drag and name=="drag":
                # Physical coordinates in the two-output Xvfb root, well inside the GTK image.
                sp.run(["xdotool","mousemove","1260","240","sleep","0.12","mousedown","1",
                        "sleep","0.12","mousemove","1350","280","sleep","0.12",
                        "mousemove","1450","320","sleep","0.12","mouseup","1"],check=True,timeout=4)
                settle(.3)
                Path("drag.done").touch()
                continue
            if mixed:
                if drag: assert name in ("ready","return")
                elif name!="ready": assert win.is_active(),("GTK lost focus after retake",name)
                x,y,color={"ready":(1200,180,0xff7733ff),"cross":(176,180,0xff00ffff),
                           "return":(1350,270,0x136fd5ff)}[name]
                win.move(x,y)
                image.set_from_pixbuf(solid(color))
                if name=="ready": win.present()
            elif name=="move":
                win.move(1350,270)
                image.set_from_pixbuf(solid(0x136fd5ff))
            elif name=="shift": win.move(1360,280)
            elif name=="ordinary" and reveal:
                cover.show_all()
                cover.present()
                settle(.3)
                assert cover.is_active() and tuple(cover.get_position())==(1310,225)
            elif name=="raised" and reveal:
                assert win.is_active() and not cover.is_active(),"original window was not raised"
                cover.hide()
            elif name=="cover":
                if reveal: cover.set_keep_above(True)
                cover.show_all()
                cover.present()
            elif name=="resize":
                cover.hide()
                win.resize(560,340)
            elif name=="minimize": win.iconify()
            elif name=="restore":
                win.deiconify()
                win.present()
                win.resize(480,300)
            elif name=="remove":
                if notes:
                    win.deiconify()
                    win.resize(480,300)
                    settle(.4)
                sp.run(["xrandr","--delmonitor","right"],check=True)
            else: raise ValueError(name)
            settle(.45)
            print(name,win.get_position(),win.get_size())
            if mixed:
                assert tuple(win.get_position())==(x,y) and tuple(win.get_size())==(480,300)
                assert win.get_window().get_xid()==xid and (drag and name=="return" or win.is_active()),("GTK focus or XID changed",name)
            Path(name+".done").touch()
        data=app.stdout.read()
        log.write_text(data)
        print(data)
        if app.returncode:
            print("::error title=Retake failure::"+data.replace("\n"," / ")[:900])
            raise SystemExit(1)
        if reveal:
            assert "cover active note and original preserved" in data
            if os.getenv("FLYPIN_RETAKE_TOP_ONLY")!="1": assert "ordinary cover raised original" in data
        elif notes: assert data.count("active note and original preserved")==(1 if os.getenv("FLYPIN_RETAKE_REMOVE_ONLY")=="1" else 4),data
        if drag:
            assert "X11 drag retake PASS" in data and all(Path(name+".done").exists() for name in ("ready","drag","return")),data
        elif mixed:
            assert "X11 mixed retake PASS" in data and win.is_active(),data
    finally:
        if app.poll() is None: app.terminate()
        app.wait(timeout=4)


if __name__=="__main__": main()

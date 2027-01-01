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
    for name,offset,output in [("left",0,"screen"),("right",1024,"none")]:
        sp.run(["xrandr","--setmonitor",name,f"1024/271x768/203+{offset}+0",output],check=True)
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
    cover=window(1310,225)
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
            if name=="move":
                win.move(1350,270)
                image.set_from_pixbuf(solid(0x136fd5ff))
            elif name=="shift": win.move(1360,280)
            elif name=="cover":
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
            elif name=="remove": sp.run(["xrandr","--delmonitor","right"],check=True)
            else: raise ValueError(name)
            settle(.45)
            print(name,win.get_position(),win.get_size())
            Path(name+".done").touch()
        data=app.stdout.read()
        log.write_text(data)
        print(data)
        if app.returncode:
            print("::error title=Retake failure::"+data.replace("\n"," / ")[:900])
            raise SystemExit(1)
    finally:
        if app.poll() is None: app.terminate()
        app.wait(timeout=4)


if __name__=="__main__": main()

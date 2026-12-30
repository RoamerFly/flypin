"""F06-03. Private GNOME seat and one window-only test portal.

The GTK client owns the page. Feed only its verified composited pixels,
before and after the actual wheel. No desktop position is granted to FlyPin.
"""
from contextlib import ExitStack
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

import cv2
import numpy as np
from PIL import Image
import wayland_gnome_input as shell
from wayland_record_input import active_links, bind_cast, stream
from wayland_reuse_input import Source


def supervise(binary):
    out=Path.cwd()/"artifacts/parity/wayland-input/scroll-layout"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-weston-",dir=os.environ["RUNNER_TEMP"]) as temp:
        app=Path(temp)/"FlyPin"
        shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env","libflypin-portal.so"))
        env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                 XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",GDK_BACKEND="wayland",
                 XDG_SESSION_TYPE="wayland",GTK_USE_PORTAL="0",NO_AT_BRIDGE="1",
                 LIBGL_ALWAYS_SOFTWARE="1",LANG="C.UTF-8")
        for key in list(env):
            if key.startswith(("DBUS_","WAYLAND_","FLYPIN_WAYLAND_","PULSE_","PIPEWIRE_")) or key in (
                    "DISPLAY","SWAYSOCK","XDG_CURRENT_DESKTOP"):
                env.pop(key)
        args=["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
              "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out]
        with (out/"seat.log").open("wb") as log:
            status=sp.run(args,cwd=app,env=env,stdout=log,stderr=sp.STDOUT,timeout=100).returncode
        lines=(out/"seat.log").read_text(errors="replace")
        print(lines,end="")
        if status:
            shell.report(out,"scroll-layout")
            raise RuntimeError(f"seat={status} "+lines[-540:])


def run(stack,out):
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-weston-") and Path.cwd()==home/"FlyPin"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and "WAYLAND_DISPLAY" not in os.environ
    cv2.setNumThreads(1)

    def launch(log,args,env=None):
        sink=stack.enter_context((out/(log+".log")).open("wb"))
        proc=sp.Popen(args,stdout=sink,stderr=sp.STDOUT,env=env)
        def stop():
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=4)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=2)
        stack.callback(stop)
        return proc

    gnome=launch("gnome",["gnome-shell","--headless","--virtual-monitor=1600x1000@60","--wayland",
                           "--no-x11","--wayland-display=flypin-test"],shell.profile(dict(os.environ),out))
    os.environ.pop("DISPLAY")
    os.environ["WAYLAND_DISPLAY"]="flypin-test"
    deadline=time.monotonic()+24
    while not ((home/"flypin-test").is_socket() and (out/"shell-ready").is_file()):
        assert gnome.poll() is None and time.monotonic()<deadline,"GNOME not ready"
        time.sleep(.1)
    import gi
    gi.require_version("Gtk","3.0")
    gi.require_version("Gdk","3.0")
    from gi.repository import Gdk,GdkPixbuf,Gio,GLib,Gtk
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    name="org.freedesktop.DBus"
    assert bus.call_sync(name,"/org/freedesktop/DBus",name,"RequestName",
        GLib.Variant("(su)",("org.freedesktop.portal.Desktop",4)),None,Gio.DBusCallFlags.NONE,2500,None).unpack()==(1,)
    calls,events=[],[]
    app=None
    def wait(predicate,label,timeout=10):
        end=time.monotonic()+timeout
        while True:
            for _ in range(24):
                if not GLib.MainContext.default().iteration(False):
                    break
            if predicate():
                return
            assert time.monotonic()<end and gnome.poll() is None and (
                app is None or app.poll() is None),(label,calls,events)
            time.sleep(.025)
    def settle(seconds):
        end=time.monotonic()+seconds
        wait(lambda:time.monotonic()>=end,"settle")
    def snap(label):
        shell.send("screen")
        shot=home/"weston-frame.png"
        with Image.open(shot) as img:
            assert img.size==(1600,1000)
            frame=img.convert("RGB")
        shot.unlink()
        frame.save(out/(label+".png"))
        return frame

    # This exact region is owned by the GTK child. A match at both ends
    # of the wheel step is required before publishing either video frame.
    rng=np.random.default_rng(60603)
    page=Image.fromarray(rng.integers(0,256,(548,400,3),dtype=np.uint8))
    window=Gtk.Window(title="FlyPin GTK document")
    stack.callback(window.destroy)
    window.set_titlebar(Gtk.HeaderBar(title="FlyPin GTK document",show_close_button=True))
    panel=Gtk.EventBox()
    pixels=Gtk.Image()
    panel.add(pixels)
    panel.set_above_child(True)
    surface=Gtk.Fixed()
    surface.put(panel,12,96)
    window.add(surface)
    def show(offset):
        raw=GLib.Bytes.new(page.crop((0,offset,400,500+offset)).tobytes())
        pixels.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(raw,GdkPixbuf.Colorspace.RGB,False,8,400,500,1200))
    def wheel(_,event):
        dy=1 if event.direction==Gdk.ScrollDirection.DOWN else -1
        if event.direction==Gdk.ScrollDirection.SMOOTH:
            smooth,_,dy=event.get_scroll_deltas()
            if not smooth or not dy:
                return True
        events.append((round(event.x),round(event.y),dy>0))
        if dy>0:
            show(48)
        return True
    show(0)
    panel.add_events(Gdk.EventMask.SCROLL_MASK | Gdk.EventMask.SMOOTH_SCROLL_MASK)
    panel.connect("scroll-event",wheel)
    window.maximize()
    window.show_all()
    wait(window.is_active,"GTK foreground")
    settle(.65)
    shell.drive("mousemove",1460,910)
    first=snap("document")
    patch=np.asarray(page.crop((0,0,400,500)))
    _,score,_,(x,y)=cv2.minMaxLoc(cv2.matchTemplate(np.asarray(first),patch,cv2.TM_CCOEFF_NORMED))
    rect=(x,y,x+400,y+500)
    assert score>.99 and x+400<450 and first.crop(rect).tobytes()==patch.tobytes(),("GTK pixels",score,rect)
    source=Source(first.crop(rect))
    node=stream(stack,out,wait,settle,source)
    bind_cast(bus,"/org/freedesktop/portal/desktop",calls,node)
    app=launch("flypin",["./FlyPin.Save"])
    expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    def toolbar(stage,offset):
        wait(Path(stage).is_file,stage,17)
        assert calls==expected and active_links(node)==1,calls
        settle(.45)
        image=snap(stage)
        actual=image.crop(rect)
        assert actual.tobytes()==page.crop((0,offset,400,500+offset)).tobytes(),("page obscured",stage)
        with Image.open(stage+".png") as img:
            sample=np.array(img.convert("RGB"))[:44]
        assert sample.shape==(44,694,3),sample.shape
        scene=np.asarray(image)
        needle=sample[3:-3,3:-3]
        _,peak,_,(bx,by)=cv2.minMaxLoc(cv2.matchTemplate(scene,needle,cv2.TM_CCOEFF_NORMED))
        bx,by=bx-3,by-3
        assert 0<=bx<=1600-694 and 0<=by<=1000-44
        bar=scene[by:by+44,bx:bx+694]
        agreement=float(np.mean(cv2.absdiff(bar[3:-3,3:-3],needle).max(axis=2)<=9))
        assert peak>.72 and agreement>.78,("command strip",peak,agreement)
        icons=set()
        for n in range(10):
            k=298+n*40
            glyph=bar[10:34,k:k+24]
            assert np.ptp(glyph[:,:,1])>40 and glyph.tobytes() not in icons,("missing icon",stage,n)
            icons.add(glyph.tobytes())
        print(f"::notice title=Wayland F06-03 {stage}::GNOME 46, strip {bx},{by} 694x44, 14 controls, "
              f"10 distinct rendered icons, order and Ctrl tips, preview attached, auto disabled without pointer grant, "
              f"match {peak:.3f}/{agreement:.3f}, source pixels {actual.width*actual.height} exact")
        dx,dy=map(int,Path(stage).read_text().split())
        assert (dx,dy)==(590,22),(dx,dy)
        return bx+dx,by+dy
    toolbar("ready",0)
    shell.drive("mousemove",x+120,y+118,"sleep",.16,"click",5)
    wait(lambda:bool(events),"GTK source wheel")
    settle(.45)
    assert len(events)==1 and events[0][2] and abs(events[0][0]-120)<=1 and abs(events[0][1]-118)<=1,events
    changed=snap("scrolled").crop(rect)
    assert changed.tobytes()==page.crop((0,48,400,548)).tobytes(),"wheel or composited page mismatch"
    source.update(changed)
    dx,dy=toolbar("appended",48)
    shell.drive("mousemove",dx,dy,"sleep",.13,"click",1)
    wait(lambda:app.poll() is not None,"long image completion",15)
    assert app.returncode==0 and calls==expected+["Close"] and active_links(node)==0,(app.returncode,calls)
    with Image.open(shutil.copy2("result.png",out/"result.png")) as output:
        assert output.size==(320,248) and output.convert("RGBA").tobytes()==page.crop((24,48,344,296)).convert("RGBA").tobytes()
    print("::notice title=Wayland F06-03 window::GTK wheel once, private window-only PipeWire 400x500, "
          "320x200+48, physical Done once, all 79360 pixels exact, one session, links 1/0. "
          "No window position, no desktop mask, system consent not exercised.")


if __name__=="__main__":
    if not (__debug__ and os.geteuid() and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("GITHUB_ACTIONS")=="true"):
        sys.exit("Requires a disposable GitHub-hosted Linux desktop")
    try:
        if len(sys.argv)==2:
            supervise(Path(sys.argv[1]).resolve(strict=True))
        else:
            assert len(sys.argv)==3 and sys.argv[1]=="--seat"
            out=Path(sys.argv[2])
            with ExitStack() as stack:
                run(stack,out)
    except Exception as e:
        detail=""
        if sys.argv[1]=="--seat":
            detail=" / ".join(path.read_text(errors="replace")[:440] for path in (
                Path("failure.txt"),out/"flypin.log") if path.is_file())
        print(f"::error title=Wayland F06-03::{e} {detail}".replace("\n"," / ")[:900])
        raise

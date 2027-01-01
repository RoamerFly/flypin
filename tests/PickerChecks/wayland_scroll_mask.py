"""F06-03. Isolated GNOME seat, complete 1x monitor stream or missing geometry."""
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


EDGES={"top":(1100,0),"bottom":(750,800),"left":(0,350),"right":(1280,350)}

def supervise(binary,mode):
    out=Path.cwd()/"artifacts/parity/wayland-input"/("scroll-mask" if mode=="mask" else "scroll-mask-"+mode)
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
        if mode=="record-gnome-ink-live":
            from wayland_record_input import prepare
            prepare(binary,app,env)
            shutil.copy2(binary/"libflypin-portal.so",app/"env/bin")
            env.update(FLYPIN_WAYLAND_OBSERVE="1",FLYPIN_WAYLAND_MONITOR="1",
                       FLYPIN_WAYLAND_MONITOR_INK="1",FLYPIN_GNOME_INK_SECONDARY="1")
        if mode in ("secondary","secondary-confirm","secondary-direct","secondary-compact","secondary-unplug","record-gnome-ink-live"):
            env.pop("NO_AT_BRIDGE",None)
            env.pop("AT_SPI_BUS_ADDRESS",None)
            env.update(XDG_CURRENT_DESKTOP="GNOME",XDG_SESSION_DESKTOP="gnome",DESKTOP_SESSION="gnome",
                       GTK_A11Y="atspi",GSETTINGS_BACKEND="memory",LC_ALL="C.UTF-8")
            config=Path(temp)/"config/xdg-desktop-portal"
            config.mkdir(parents=True)
            (config/"portals.conf").write_text("[preferred]\ndefault=gnome;gtk;\norg.freedesktop.impl.portal.ScreenCast=gnome\n")
        args=["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
              "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out,mode]
        with (out/"seat.log").open("wb") as log:
            status=sp.run(args,cwd=app,env=env,stdout=log,stderr=sp.STDOUT,timeout=100).returncode
        lines=(out/"seat.log").read_text(errors="replace")
        print(lines,end="")
        if status:
            shell.report(out,"scroll-mask")
            raise RuntimeError(f"seat={status} "+lines[-540:])


def run(stack,out,mode):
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

    if mode in ("secondary","secondary-confirm","secondary-direct","secondary-compact","secondary-unplug","record-gnome-ink-live"):
        from gnome_scroll_secondary import verify
        verify(stack,out,launch)
        return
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
    calls,events,clicks=[],[],[]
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

    if mode=="settings":
        bind_cast(bus,"/org/freedesktop/portal/desktop",calls,None)
        app=launch("flypin",["./FlyPin.Save",mode])
        for phase in ("cancel","enable","disable"):
            ready=Path(phase+"-ready")
            wait(ready.is_file,phase,15)
            sx,sy,ax,ay=map(int,ready.read_text().split())
            settle(.3)
            scene=np.asarray(snap(phase+"-window"))
            with Image.open(shutil.copy2(phase+".png",out/(phase+"-template.png"))) as template:
                needle=np.asarray(template.convert("RGB"))[9:-9,9:-9]
            _,peak,_,(x,y)=cv2.minMaxLoc(cv2.matchTemplate(scene,needle,cv2.TM_CCOEFF_NORMED))
            actual=scene[y:y+needle.shape[0],x:x+needle.shape[1]]
            agree=float(np.mean(cv2.absdiff(actual,needle).max(axis=2)<=10))
            assert peak>.76 and agree>.80,(phase,x,y,peak,agree)
            def click(px,py):
                shell.drive("mousemove",x-9+px,y-9+py,"sleep",.15,"click",1)
            click(sx,sy)
            wait(Path(phase+"-draft").is_file,"draft "+phase,4)
            settle(.18)
            snap(phase+"-draft")
            click(ax,ay)
            shell.drive("mousemove",126,881)
            assert not calls,calls
        wait(lambda:app.poll() is not None,"close settings",9)
        assert app.returncode==0 and not calls,(app.returncode,calls)
        print("::notice title=Wayland F06-03 settings::GNOME real toggle and footer clicks. Default off, "
              "cancel, apply on, reopen, apply off. No ScreenCast session or persistent long-capture change.")
        return

    # This exact region is owned by the GTK child. A match at both ends
    # of the wheel step is required before publishing either video frame.
    rng=np.random.default_rng(60603)
    edge=mode in EDGES
    w,h=(1600,1000) if edge else (400,500)
    page=Image.fromarray(rng.integers(0,256,(h+48,w,3),dtype=np.uint8))
    window=Gtk.Window(title="FlyPin GTK document")
    stack.callback(window.destroy)
    window.set_titlebar(Gtk.HeaderBar(title="FlyPin GTK document",show_close_button=True))
    panel=Gtk.EventBox()
    pixels=Gtk.Image()
    panel.add(pixels)
    panel.set_above_child(True)
    surface=Gtk.Fixed()
    surface.put(panel,0 if edge else 12,0 if edge else 96)
    window.add(surface)
    def show(offset):
        raw=GLib.Bytes.new(page.crop((0,offset,w,h+offset)).tobytes())
        pixels.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(raw,GdkPixbuf.Colorspace.RGB,False,8,w,h,w*3))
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
    panel.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)
    panel.connect("button-press-event",lambda _,e:clicks.append((round(e.x),round(e.y),e.button)) or True)
    panel.connect("scroll-event",wheel)
    if edge: window.fullscreen()
    else: window.maximize()
    window.show_all()
    wait(window.is_active,"GTK foreground")
    settle(.65)
    shell.drive("mousemove",1460,910)
    first=snap("document")
    if edge:
        cx,cy=EDGES[mode]
        rect=(cx,cy,cx+320,cy+200)
        assert first.crop(rect).tobytes()==page.crop(rect).tobytes(),"fullscreen GTK crop"
        x,y=cx-24,cy-48
    else:
        patch=np.asarray(page.crop((0,0,400,500)))
        _,score,_,(x,y)=cv2.minMaxLoc(cv2.matchTemplate(np.asarray(first),patch,cv2.TM_CCOEFF_NORMED))
        rect=(x,y,x+400,y+500)
        assert score>.99 and x+400<450 and first.crop(rect).tobytes()==patch.tobytes(),("GTK pixels",score,rect)
    # Use the complete real composed output as the authorized source.
    # Only the crop and explicit session opt-in are set by the C# fixture.
    source=Source(first)
    node=stream(stack,out,wait,settle,source)
    os.environ.update(FLYPIN_WAYLAND_MONITOR="1",FLYPIN_WAYLAND_SCROLL_MASK="1")
    if mode in ("wrong-origin","wrong-size"):
        os.environ["FLYPIN_WAYLAND_BAD_MASK"]=mode
    if mode!="unknown":
        os.environ["FLYPIN_WAYLAND_MONITOR_INK"]="1"
    bind_cast(bus,"/org/freedesktop/portal/desktop",calls,node)
    Path("crop").write_text(f"{x+24} {y+48}")
    app=launch("flypin",["./FlyPin.Save",mode])
    expected=["CreateSession","SelectSources","Start"]
    if mode=="unknown":
        wait(lambda:app.poll() is not None,"missing position refusal",15)
        assert app.returncode==0 and calls==expected+["Close"] and active_links(node)==0,(app.returncode,calls)
        assert not Path("ready").exists() and not Path("result.png").exists()
        print("::notice title=Wayland F06-03 unknown::Monitor without position/size rejected before PipeWire, "
              "selection, mask or export. Single private session closed, no retry.")
        return
    expected.append("OpenPipeWireRemote")
    if mode in ("wrong-origin","wrong-size"):
        wait(lambda:app.poll() is not None,"reject inexact monitor",15)
        assert app.returncode==0 and calls==expected+["Close"] and active_links(node)==0,(app.returncode,calls)
        assert not Path("ready").exists() and not Path("result.png").exists()
        print(f"::notice title=Wayland mask {mode}::1px disagreement refused after first frame. "
              "No selection, toolbar or export. Private portal closed once, link released.")
        return
    def check_image(image,offset):
        if edge:
            assert image.crop(rect).tobytes()==page.crop((cx,cy+offset,cx+320,cy+200+offset)).tobytes(),"bar or shade in crop"
            return []
        plain=np.asarray(page.crop((0,offset,400,500+offset)))
        observed=np.asarray(image.crop(rect)).astype(np.int16)
        assert np.array_equal(observed[48:248,24:344],plain[48:248,24:344]),"crop obscured"
        shaded=np.rint(plain*.53+np.array([8,19,23])*.47).astype(np.int16)
        delta=np.abs(observed-shaded)
        sides=[delta[:48],delta[248:],delta[48:248,:24],delta[48:248,344:]]
        worst=[int(part.max()) for part in sides]
        assert max(worst)<=3,("mask RGB error top/bottom/left/right",worst,
            observed[15,15].tolist(),shaded[15,15].tolist(),plain[15,15].tolist())
        return worst
    def toolbar(stage,offset):
        wait(Path(stage).is_file,stage,17)
        stopped=stage=="stopped"
        if stopped:
            wait(lambda:calls==expected+["Close"] and active_links(node)==0,"release before user completion",6)
        else:
            assert calls==expected and active_links(node)==1,calls
        settle(.85)
        image=snap(stage)
        if stopped:
            assert image.crop(rect).tobytes()==page.crop((0,0,400,500)).tobytes(),"shade survived disable"
            worst=[]
        else:
            worst=check_image(image,offset)
        with Image.open(stage+".png") as img:
            sample=np.array(img.convert("RGB"))[:44]
            bh=img.height
        scene=np.asarray(image)
        needle=sample[3:-3,3:-3]
        _,peak,_,(bx,by)=cv2.minMaxLoc(cv2.matchTemplate(scene,needle,cv2.TM_CCOEFF_NORMED))
        bx,by=bx-3,by-3
        assert 0<=bx<=1600-694 and 0<=by<=1000-44,("bar position",bx,by,peak)
        if edge:
            expected_x=max(0,cx+320-694)
            expected_y=cy+210 if mode!="bottom" else cy-bh-10
            print("::notice title=Wayland F06-04 "+mode+"::"+str((stage,bx,by,bh,expected_x,expected_y,peak)))
            assert (bx,by)==(expected_x,expected_y),("placement",bx,by,expected_x,expected_y)
        bar=scene[by:by+44,bx:bx+694]
        agreement=float(np.mean(cv2.absdiff(bar[3:-3,3:-3],needle).max(axis=2)<=9))
        assert peak>.72 and agreement>.78,("command strip",peak,agreement)
        dx,dy=map(int,Path(stage).read_text().split())
        # KeepResult hides the disabled auto control and its two margins.
        expected_done=(590-(67+4),22) if stopped else (590,22)
        assert (dx,dy)==expected_done,(stage,(dx,dy),expected_done)
        print(stage,"bar",bx,by,"match",peak,agreement,"RGB errors",worst)
        return bx+dx,by+dy
    toolbar("ready",0)
    if mode=="detach":
        # The test compositor alone owns this private session bus and
        # in-memory settings profile. Never change a host extension.
        assert os.environ["GSETTINGS_BACKEND"]=="memory" and gnome.poll() is None
        assert bus.call_sync(name,"/org/freedesktop/DBus",name,"GetConnectionUnixProcessID",
            GLib.Variant("(s)",("org.gnome.Shell",)),None,Gio.DBusCallFlags.NONE,2500,None).unpack()==(gnome.pid,)
        assert bus.call_sync("org.gnome.Shell","/org/gnome/Shell","org.gnome.Shell.Extensions",
            "DisableExtension",GLib.Variant("(s)",("pin-above@flypin",)),None,
            Gio.DBusCallFlags.NONE,3500,None).unpack()==(True,)
        dx,dy=toolbar("stopped",0)
        source.update(Image.new("RGB",(1600,1000),"red"))
        settle(.43)
        assert active_links(node)==0 and app.poll() is None and not Path("result.png").exists()
        shell.drive("mousemove",dx,dy,"sleep",.13,"click",1)
        wait(lambda:app.poll() is not None,"Done after disable",16)
        assert app.returncode==0 and calls==expected+["Close"] and active_links(node)==0,(app.returncode,calls)
        with Image.open(shutil.copy2("result.png",out/"result.png")) as result:
            assert result.size==(320,200)
            assert result.convert("RGBA").tobytes()==page.crop((24,48,344,248)).convert("RGBA").tobytes()
        print("::notice title=Wayland F06-03 detach::Isolated extension disabled. Mask gone, links 1/0/0 "
              "before Done, late red source disconnected. All retained 64000 pixels exact.")
        return
    shell.drive("mousemove",x+120,y+118,"sleep",.13,"click",1)
    wait(lambda:bool(clicks),"actual GTK click")
    assert clicks==[(x+120,y+118,1)] if edge else clicks==[(120,118,1)],clicks
    shell.drive("mousemove",x+134,y+124,"sleep",.16,"click",5)
    wait(lambda:bool(events),"actual GTK wheel")
    settle(.43)
    assert len(events)==1 and events[0][2] and abs(events[0][0]-(x+134 if edge else 134))<=1 and abs(events[0][1]-(y+124 if edge else 124))<=1,events
    changed=snap("scrolled")
    check_image(changed,48)
    source.update(changed)
    dx,dy=toolbar("appended",48)
    shell.drive("mousemove",dx,dy,"sleep",.13,"click",1)
    wait(lambda:app.poll() is not None,"Done and detachment",16)
    assert app.returncode==0 and calls==expected+["Close"] and active_links(node)==0,(app.returncode,calls)
    assert len(clicks)==len(events)==1,(clicks,events)
    with Image.open(shutil.copy2("result.png",out/"result.png")) as result:
        assert result.size==(320,248)
        assert result.convert("RGBA").tobytes()==page.crop((cx,cy,cx+320,cy+248) if edge else (24,48,344,296)).convert("RGBA").tobytes()
    # The application has now exited successfully. Only the compositor
    # and the GTK page are expected to remain on the disposable seat.
    time.sleep(.35)
    assert gnome.poll() is None
    restored=snap("released")
    if edge:
        assert restored.crop(rect).tobytes()==page.crop((cx,cy+48,cx+320,cy+248)).tobytes()
        print(f"::notice title=Wayland edge {mode}::GTK click and wheel, Done, 79360 pixels exact, links 1/0, private portal")
        return
    assert restored.crop(rect).tobytes()==page.crop((0,48,400,548)).tobytes(),"mask survived completion"
    print("::notice title=Wayland F06-03 mask::GNOME 46 explicit fixture opt-in, private monitor-only "
          "1600x1000+0+0. 4 bands RGB within 3, 64000 bright pixels exact, GTK click and wheel once, "
          "real Done, 320x248 all 79360 pixels exact, source restored, links 1/0. System consent not exercised.")


if __name__=="__main__":
    if not (__debug__ and os.geteuid() and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("GITHUB_ACTIONS")=="true"):
        sys.exit("Requires a disposable GitHub-hosted Linux desktop")
    try:
        if sys.argv[1]=="--seat":
            assert len(sys.argv)==4 and sys.argv[3] in ("mask","unknown","detach","settings","secondary","secondary-confirm","secondary-direct","secondary-compact","secondary-unplug","record-gnome-ink-live","wrong-origin","wrong-size",*EDGES)
            out=Path(sys.argv[2])
            with ExitStack() as stack:
                run(stack,out,sys.argv[3])
        else:
            mode=sys.argv[2] if len(sys.argv)==3 else "mask"
            assert len(sys.argv) in (2,3) and mode in ("mask","unknown","detach","settings","secondary","secondary-confirm","secondary-direct","secondary-compact","secondary-unplug","record-gnome-ink-live","wrong-origin","wrong-size",*EDGES)
            supervise(Path(sys.argv[1]).resolve(strict=True),mode)
    except Exception as error:
        detail=""
        if sys.argv[1]=="--seat" and (out/"flypin.log").is_file():
            detail=(out/"flypin.log").read_text(errors="replace")[:490]
        print(f"::error title=Wayland F06-03 mask::{error} {detail}".replace("\n"," / ")[:900])
        raise

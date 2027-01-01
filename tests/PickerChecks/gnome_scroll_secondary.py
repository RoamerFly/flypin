"""One real GNOME ScreenCast grant on the right-hand output, no fixture portal."""
from pathlib import Path
import json
import os
import re
import shutil
import subprocess as sp
import time

import cv2
import numpy as np
from PIL import Image
import wayland_gnome_input as seat
from wayland_record_input import pipewire_snapshot


def verify(stack,out,launch):
    home=Path.home()
    confirm=out.name=="scroll-mask-secondary-confirm"
    assert (confirm or out.name=="scroll-mask-secondary") and os.environ["RUNNER_ENVIRONMENT"]=="github-hosted"
    env=seat.profile(dict(os.environ),out)
    observer=home/"data/gnome-shell/extensions/geometry@flypin"
    observer.mkdir()
    (observer/"metadata.json").write_text(json.dumps(dict(uuid=observer.name,name="Geometry",
        description="Private chooser geometry",**{"shell-version":["46","50"]})))
    shutil.copyfile(Path(__file__).with_name("gnome_cast_live.js"),observer/"extension.js")
    (home/"schemas/99_zcast.gschema.override").write_text("[org.gnome.shell]\n"
        "enabled-extensions=['pin-above@flypin','capture-observer@flypin','geometry@flypin']\n")
    sp.run(["glib-compile-schemas",home/"schemas"],check=True)
    os.environ.pop("DISPLAY")
    import gi
    gi.require_version("Atspi","2.0")
    from gi.repository import Atspi,GLib,Gio
    shell=app=None
    trace=out/"portal.log"

    def events():
        return trace.read_text(errors="replace") if trace.exists() else ""

    def state():
        file=home/"focus.json"
        return json.loads(file.read_text()) if file.exists() else {}

    def wait(check,label,seconds=8):
        end=time.monotonic()+seconds
        while True:
            for _ in range(25):
                if not GLib.MainContext.default().iteration(False): break
            if check(): return
            if time.monotonic()>end or (shell and shell.poll()!=None) or (app and app.poll()!=None):
                methods=re.findall(r"interface=org.freedesktop.portal.(\w+); member=(\w+)",events())
                raise RuntimeError((label,methods,state().get("windows",[])))
            time.sleep(.025)

    def settle(seconds):
        end=time.monotonic()+seconds
        wait(lambda:time.monotonic()>=end,"settle")

    def snap(label):
        seat.send("screen")
        path=home/"weston-frame.png"
        with Image.open(path) as shot:
            assert shot.size==(2880,1000),shot.size
            scene=shot.convert("RGB")
        path.unlink()
        scene.save(out/(label+".png"))
        return scene

    launch("pipewire",["pipewire"])
    wait((home/"pipewire-0").is_socket,"private PipeWire")
    launch("wireplumber",["wireplumber"])
    shell=launch("gnome",["gnome-shell","--headless","--virtual-monitor=1600x1000@60",
        "--virtual-monitor=1280x720@60","--wayland","--no-x11","--wayland-display=flypin-test"],env)
    wait(lambda:(home/"flypin-test").is_socket() and (out/"shell-ready").exists(),"GNOME",26)
    os.environ["WAYLAND_DISPLAY"]="flypin-test"
    sp.run(["dbus-update-activation-environment","WAYLAND_DISPLAY","DISPLAY=","GDK_BACKEND",
            "GTK_A11Y","XDG_CURRENT_DESKTOP"],check=True)
    gi.require_version("Gdk","3.0")
    gi.require_version("Gtk","3.0")
    from gi.repository import Gdk,GdkPixbuf,Gtk
    Atspi.init()
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    db="org.freedesktop.DBus"

    def pid(service):
        return bus.call_sync(db,"/org/freedesktop/DBus",db,"GetConnectionUnixProcessID",
            GLib.Variant("(s)",(service,)),None,0,2500,None).unpack()[0]

    assert pid("org.gnome.Shell")==shell.pid
    for name,exe in [("org.freedesktop.portal.Desktop","xdg-desktop-portal"),
                     ("org.freedesktop.impl.portal.desktop.gnome","xdg-desktop-portal-gnome")]:
        intro=sp.check_output(["gdbus","introspect","--session","--dest",name,
            "--object-path","/org/freedesktop/portal/desktop"],text=True,timeout=18)
        owner=pid(name)
        assert ".ScreenCast" in intro and Path(f"/proc/{owner}/exe").resolve().name==exe
    monitor=launch("portal",["stdbuf","-oL","dbus-monitor","--session",
        "interface='org.freedesktop.portal.ScreenCast'","interface='org.freedesktop.portal.Request'",
        "interface='org.freedesktop.portal.Session'","interface='org.freedesktop.impl.portal.ScreenCast'",
        "interface='org.flypin.Scroll'"])

    # GTK owns the complete secondary output. The primary must remain unshaded.
    window=Gtk.Window(title="FlyPin GTK document")
    stack.callback(window.destroy)
    screen=window.get_screen()
    screens=[screen.get_monitor_geometry(i) for i in range(screen.get_n_monitors())]
    geometry=[(r.x,r.y,r.width,r.height) for r in screens]
    print("::notice title=GNOME GTK screens::"+str(geometry))
    assert sorted(geometry)==[(0,0,1600,1000),(1600,0,1280,720)]
    view=Gtk.Image()
    panel=Gtk.EventBox()
    panel.add(view)
    panel.set_above_child(True)
    window.set_decorated(False)
    window.add(panel)
    page=Image.fromarray(np.random.default_rng(60604).integers(0,256,(768,1280,3),dtype=np.uint8))
    clicks,wheels=[],[]

    def paint(offset):
        raw=GLib.Bytes.new(page.crop((0,offset,1280,720+offset)).tobytes())
        view.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(raw,GdkPixbuf.Colorspace.RGB,False,8,1280,720,3840))

    def wheel(_,event):
        down=event.direction==Gdk.ScrollDirection.DOWN
        if event.direction==Gdk.ScrollDirection.SMOOTH:
            smooth,_,dy=event.get_scroll_deltas()
            if not smooth or not dy: return True
            down=dy>0
        wheels.append((round(event.x),round(event.y),down))
        if down: paint(48)
        return True

    panel.add_events(Gdk.EventMask.SCROLL_MASK|Gdk.EventMask.SMOOTH_SCROLL_MASK|Gdk.EventMask.BUTTON_PRESS_MASK)
    panel.connect("button-press-event",lambda _,e:clicks.append((round(e.x),round(e.y),e.button)) or True)
    panel.connect("scroll-event",wheel)
    paint(0)
    window.fullscreen_on_monitor(screen,geometry.index((1600,0,1280,720)))
    window.show_all()
    wait(window.is_active,"secondary GTK foreground")
    seat.drive("mousemove",410,480)
    settle(.8)
    original=snap("desktop")
    crop=(2560,220,2880,420)
    assert original.crop(crop).tobytes()==page.crop((960,220,1280,420)).tobytes(),"GTK secondary content"
    Path("crop").write_text("960 220")
    assert monitor.poll() is None
    if confirm:
        original.crop((0,0,1600,1000)).save("primary.png")
    app=launch("flypin",["./FlyPin.Save","secondary-confirm" if confirm else "secondary"])

    def chooser():
        info=state()
        rows=[w[:5] for w in info.get("windows",[]) if w[0] in (owner,shell.pid)
              and w[5]=="Share Screen" and w[:5]==info.get("focus")]
        return rows[0] if len(rows)==1 else None

    wait(chooser,"system screen chooser",14)
    settle(.45)
    snap("chooser")
    sender,=re.findall(r"sender=(:[\d.]+).*?interface=org\.freedesktop\.portal\.ScreenCast; member=Start",events())
    assert pid(sender)==app.pid and "interface=org.freedesktop.impl.portal.ScreenCast; member=Start" in events()

    def controls():
        result=[]
        desktop=Atspi.get_desktop(0)
        for i in range(desktop.get_child_count()):
            top=desktop.get_child_at_index(i)
            if not top or top.get_process_id()!=owner: continue
            nodes=[top]
            for item in nodes:
                assert len(nodes)<500
                for j in range(item.get_child_count()):
                    child=item.get_child_at_index(j)
                    if child: nodes.append(child)
                component=item.get_component_iface()
                if not component: continue
                r=component.get_extents(Atspi.CoordType.WINDOW)
                if r.width>0 and r.height>0:
                    result.append((item.get_role_name(),item.get_name() or "",r.x+r.width//2,
                                   r.y+r.height//2,r.width,r.height))
        return result

    def click(item):
        target=chooser()
        _,x,y,w,h=target
        assert 0<=item[2]<w and 0<=item[3]<h and chooser()==target
        seat.drive("mousemove",x+item[2],y+item[3],"sleep",.12,"click",1)
        settle(.35)

    items=controls()
    (out/"chooser.json").write_text(json.dumps(items,indent=2))
    buttons=[i for i in items if i[0] in ("toggle button","push button","button","check box")
             and i[4]>80 and i[5]>45 and i[4]>i[5]]
    print("::notice title=GNOME ScreenCast chooser::"+str([chooser(),buttons,[i for i in items if i[1]][:14]])[:900])
    # The two toggle buttons are laid out in the compositor's geometry.
    left,right=sorted(buttons,key=lambda i:i[2])
    assert left[2]<right[2] and left[4]>right[4] and left[5]>right[5],buttons
    click(right)
    if chooser():
        snap("selected")
        share=next(i for i in controls() if i[1].lower()=="share")
        click(share)
    seat.drive("mousemove",400,500)
    if confirm:
        wait(Path("mapped").is_file,"authorized monitor confirmation",15)
        def verify_picker(stage):
            scene=state()
            windows=[w for w in scene["windows"] if w[0]==app.pid]
            print(f"::notice title=GNOME {stage}::picker={windows}, crop={Path(stage).read_text()}")
            # Mutter can retain an unmapped 0x0 host actor. Require
            # precisely one non-empty FlyPin surface and keyboard focus.
            picker,=[w for w in windows if w[3]>0 and w[4]>0]
            assert picker[5]=="选择截图区域" and scene["focus"]==picker[:5]
            assert picker[1:5] in ([0,0,1600,1000],[1600,0,1280,720])
            assert not Path("ready").exists() and "member=AttachMonitor" not in events()
            snap(stage)
        verify_picker("mapped")
        with Image.open(shutil.copy2("authorized.png",out/"authorized.png")) as authorized:
            assert authorized.size==(1280,720)
            # Both the initial and edited selections must show the new GTK document.
            box=(959,220,1280,420)
            assert authorized.convert("RGB").crop(box).tobytes()==page.crop(box).tobytes(),"wrong confirmation source"
        seat.drive("key","--delay",90,"Right")
        wait(Path("adjusted").is_file,"one pixel keyboard adjustment",5)
        verify_picker("adjusted")
        seat.drive("key","--delay",90,"Return")
    wait(Path("ready").is_file,"secondary toolbar",17)
    wait(lambda:"interface=org.flypin.Scroll; member=AttachMonitor" in events(),"AttachMonitor")
    stream=re.search(r'string "streams"\s+variant\s+array\s*\[\s*struct\s*\{\s*uint32 (\d+)',events())
    assert stream,events().split('string "streams"')[-1][:380]
    node=int(stream[1])

    def links():
        return sum(p["type"]=="PipeWire:Interface:Link" and int(p["info"]["output-node-id"])==node
                   for p in pipewire_snapshot())

    assert links()==1
    primary=(130,700,1450,920)
    shade=(1620,390,1680,456)

    def toolbar(stage,offset,template):
        settle(.82)
        image=snap(stage)
        assert image.crop(primary).tobytes()==original.crop(primary).tobytes(),"primary output shaded"
        assert image.crop(crop).tobytes()==page.crop((960,220+offset,1280,420+offset)).tobytes(),"selection obscured"
        dim=np.asarray(image.crop(shade)).astype(np.int16)
        expected=np.asarray(page.crop((20,390+offset,80,456+offset)))*.53+np.array([8,19,23])*.47
        assert np.abs(dim-np.rint(expected)).max()<=3,"missing secondary mask"
        windows=[w for w in state().get("windows",[]) if w[0]==app.pid]
        print("::notice title=GNOME toolbar::"+str(windows))
        with Image.open(shutil.copy2(template+".png",out/(template+"-template.png"))) as bar:
            reference=np.asarray(bar.convert("RGB"))[3:41,3:-3]
            height=bar.height
        scene=np.asarray(image)
        _,score,_,(x,y)=cv2.minMaxLoc(cv2.matchTemplate(scene,reference,cv2.TM_CCOEFF_NORMED))
        x,y=x-3,y-3
        print(f"::notice title=GNOME mask {stage}::global={x},{y} height={height}, match={score}")
        assert [app.pid,x,y,694,height,"FlyPin 滚动截图"] in windows,windows
        assert score>.73 and 1600<=x<=2880-694 and 0<=y<=720-height
        assert x+694<=2560 or y+height<=220 or y>=420
        return x,y,height

    x,y,height=toolbar("initial",0,"ready")
    assert (x,y)==(2186,430) and height>44
    if not confirm:
        seat.drive("mousemove",x+12,y+21,"sleep",.14,"mousedown",1)
        try:
            for i in range(1,7):
                seat.drive("mousemove",x+12-62*i,y+21-52*i,"sleep",.11)
        finally:
            seat.drive("mouseup",1)
        seat.drive("mousemove",400,500)
        bx,by,_=toolbar("dragged",0,"ready")
        assert bx<x-260 and by<y-200,"toolbar did not follow the grip"
    seat.drive("mousemove",2670,324,"sleep",.14,"click",1)
    wait(lambda:clicks,"click through mask")
    seat.drive("mousemove",2670,325,"sleep",.15,"click",5)
    wait(lambda:wheels,"GTK manual wheel")
    assert clicks==[(1070,324,1)] and wheels==[(1070,325,True)],(clicks,wheels)
    wait(Path("appended").is_file,"GTK scroll appended",14)
    ax,ay,expanded=toolbar("scrolled",48,"appended")
    assert expanded>height and links()==1
    dx,dy=map(int,Path("appended").read_text().split())
    assert (dx,dy)==(590,22)
    seat.drive("mousemove",ax+dx,ay+dy,"sleep",.15,"click",1)
    wait(lambda:app.poll()!=None,"Done and close",10)
    assert app.returncode==0 and links()==0 and len(clicks)==len(wheels)==1
    assert re.findall(r"interface=org\.freedesktop\.portal\.ScreenCast; member=(\w+)",events())==[
        "CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert events().count("interface=org.freedesktop.portal.Session; member=Close")==1
    with Image.open(shutil.copy2("result.png",out/"result.png")) as image:
        assert image.size==(320,248)
        assert image.convert("RGBA").tobytes()==page.crop((960,220,1280,468)).convert("RGBA").tobytes()
    app=None
    settle(.4)
    restored=snap("released")
    assert restored.crop(shade).tobytes()==page.crop((20,438,80,504)).tobytes(),"mask survived completion"
    detail=("injected prior Shell primary 1600x1000 and Scroll action, real mapped preview, Right and Return"
            if confirm else "grip drag")
    print("::notice title=GNOME F06-04 secondary::system chooser, main unshaded, secondary 1280x720+1600, "
          +detail+", preview growth, GTK click and wheel, Done, 79360 pixels exact, links 1/0")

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


def mixed_outputs(bus, Gio, GLib):
    service="org.gnome.Mutter.DisplayConfig"
    def call(method,args=None):
        return bus.call_sync(service,"/org/gnome/Mutter/DisplayConfig",service,method,args,
                             None,Gio.DBusCallFlags.NONE,5000,None).unpack()
    serial,monitors,_,props=call("GetCurrentState")
    layout=[]
    assert len(monitors)==2
    for x,w,h,scale in [(0,2000,1250,1.25),(1600,1280,720,1.)]:
        (connector,mode,scales),=[(spec[0],m[0],m[5]) for spec,modes,_ in monitors
            for m in modes if tuple(m[1:3])==(w,h) and m[-1].get("is-current")]
        print("mixed output",connector,mode,scales)
        assert scale in scales
        layout.append((x,0,scale,0,x==0,[(connector,mode,{})]))
    options={"layout-mode":GLib.Variant("u",1)} if props.get("supports-changing-layout-mode") else {}
    call("ApplyMonitorsConfig",GLib.Variant("(uua(iiduba(ssa{sv}))a{sv})",(serial,1,layout,options)))
    _,_,live,props=call("GetCurrentState")
    print("::notice title=Live GNOME outputs::"+str(live))
    assert props.get("layout-mode")==1 and sorted(tuple(r[:5]) for r in live)==[r[:5] for r in layout]


def verify(stack,out,launch):
    home=Path.home()
    direct=out.name=="scroll-mask-secondary-direct"
    compact=out.name=="scroll-mask-secondary-compact"
    grow=compact and os.getenv("FLYPIN_SCROLL_GROW")=="1"
    confirm=out.name=="scroll-mask-secondary-confirm"
    unplug=out.name=="scroll-mask-secondary-unplug"
    live=out.name=="scroll-mask-record-gnome-ink-live"
    assert (live or compact or confirm or direct or unplug or out.name=="scroll-mask-secondary") and os.environ["RUNNER_ENVIRONMENT"]=="github-hosted"
    env=seat.profile(dict(os.environ),out)
    observer=home/"data/gnome-shell/extensions/geometry@flypin"
    observer.mkdir()
    (observer/"metadata.json").write_text(json.dumps(dict(uuid=observer.name,name="Geometry",
        description="Private chooser geometry",**{"shell-version":["46","50"]})))
    shutil.copyfile(Path(__file__).with_name("gnome_cast_live.js"),observer/"extension.js")
    (home/"schemas/99_zcast.gschema.override").write_text("[org.gnome.shell]\n"
        "enabled-extensions=['pin-above@flypin','capture-observer@flypin','geometry@flypin']\n")
    mixed=os.environ.get("FLYPIN_GNOME_MIXED_CAST")=="1"
    if mixed:
        assert live or direct
        (home/"schemas/99_mixed.gschema.override").write_text(
            "[org.gnome.mutter]\nexperimental-features=['scale-monitor-framebuffer']\n")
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

    def snap(label,width=2880):
        seat.send("screen")
        path=home/"weston-frame.png"
        with Image.open(path) as shot:
            if mixed:
                assert shot.size==(3600,1250),shot.size
                # Full-stage PNG uses the highest monitor scale. Inspect the
                # 1x document from its own native capture, never resample it.
                scene=shot.convert("RGB").resize((width,1000), Image.Resampling.NEAREST)
                native=home/"native-right.png"
                with Image.open(native) as right:
                    assert right.size==(1280,720),right.size
                    scene.paste(right.convert("RGB"), (1600,0))
                native.unlink()
            else:
                assert shot.size==(width,1000),shot.size
                scene=shot.convert("RGB")
        path.unlink()
        scene.save(out/(label+".png"))
        return scene

    mic=None
    if live and os.environ.get("FLYPIN_GNOME_SECONDARY_MIC")=="1":
        from gnome_secondary_mic import microphone
        mic=microphone(launch,wait)
        env["PULSE_SERVER"]=os.environ["PULSE_SERVER"]
    launch("pipewire",["pipewire"])
    wait((home/"pipewire-0").is_socket,"private PipeWire")
    launch("wireplumber",["wireplumber"])
    fixed=[] if unplug else ["--virtual-monitor=1280x720@60"]
    primary="2000x1250" if mixed else "1600x1000"
    shell=launch("gnome",["gnome-shell","--headless",f"--virtual-monitor={primary}@60",
        *fixed,"--wayland","--no-x11","--wayland-display=flypin-test"],env)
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
    if mixed:
        assert pid("org.gnome.Mutter.DisplayConfig")==shell.pid
        mixed_outputs(bus,Gio,GLib)
        settle(1)
    if unplug:
        from gnome_pin_unplug import VirtualOutput
        assert pid(VirtualOutput.cast)==pid(VirtualOutput.config)==shell.pid
        output=VirtualOutput(dict(os.environ,FLYPIN_GNOME_PIN_UNPLUG="1"),out,Path.cwd())
        stack.callback(output.close)
        output.attach()
        wait(lambda:Gdk.Display.get_default().get_n_monitors()==2,"GTK second output")
    for name,exe in [("org.freedesktop.portal.Desktop","xdg-desktop-portal"),
                     ("org.freedesktop.impl.portal.desktop.gnome","xdg-desktop-portal-gnome")]:
        intro=sp.check_output(["gdbus","introspect","--session","--dest",name,
            "--object-path","/org/freedesktop/portal/desktop"],text=True,timeout=18)
        owner=pid(name)
        assert ".ScreenCast" in intro and Path(f"/proc/{owner}/exe").resolve().name==exe
    monitor=launch("portal",["stdbuf","-oL","dbus-monitor","--session",
        "interface='org.freedesktop.portal.ScreenCast'","interface='org.freedesktop.portal.Request'",
        "interface='org.freedesktop.portal.Session'","interface='org.freedesktop.impl.portal.ScreenCast'",
        "interface='org.flypin.Scroll'","interface='org.flypin.Recording'"])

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
    if not live:
        panel.connect("button-press-event",lambda _,e:clicks.append((round(e.x),round(e.y),e.button)) or True)
    panel.connect("scroll-event",wheel)
    if live:
        import gnome_ink_live as ink
        ink.paint(view,0)
    else: paint(0)
    window.fullscreen_on_monitor(screen,geometry.index((1600,0,1280,720)))
    window.show_all()
    wait(window.is_active,"secondary GTK foreground")
    seat.drive("mousemove",410,480)
    settle(.8)
    original=snap("desktop")
    left_edge=230 if compact else 920 if direct else 960
    top,width,height0=(100,820,450 if grow else 520) if compact else (220,320,200)
    crop=(1600+left_edge,top,1600+left_edge+width,top+height0)
    def source(offset,extra=0):
        return page.crop((left_edge,top+offset,left_edge+width,top+height0+offset+extra))
    if live:
        ink.verify_screen(original,0)
    else:
        assert original.crop(crop).tobytes()==source(0).tobytes(),"GTK secondary content"
        Path("crop").write_text("230 100" if compact else "960 220")
    assert monitor.poll() is None
    if confirm:
        original.crop((0,0,1600,1000)).save("primary.png")
    app=launch("flypin",["./FlyPin.Save",out.name.removeprefix("scroll-mask-")])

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
    # Screen and window tabs may expose identical nodes for both monitors.
    # Never collapse buttons with a different role, name, or hit rectangle.
    left,right=sorted(set(buttons),key=lambda i:i[2])
    assert left[2]<right[2] and left[4]>right[4] and left[5]>right[5],buttons
    click(right)
    if chooser():
        snap("selected")
        share=next(i for i in controls() if i[1].lower()=="share")
        click(share)
    seat.drive("mousemove",400,500)
    if live:
        try:
            ink.run(out,app,window,view,events,snap,wait,settle,mic)
        finally:
            if Path("wayland-input.txt").is_file():
                shutil.copy2("wayland-input.txt",out/"wayland-input.txt")
                print("::notice title=GNOME live ink::"+Path("wayland-input.txt").read_text()[-580:].replace("\n"," / "))
        return
    if direct:
        wait(Path("drag-ready").is_file,"native secondary selector",14)
        scene=state()
        assert [app.pid,1600,0,1280,720,"选择截图区域"] in scene["windows"],scene
        assert scene["focus"]==[app.pid,1600,0,1280,720]
        assert "member=PlaceSelector" in events() and "member=AttachMonitor" not in events()
        before=snap("before-drag")
        assert before.crop((180,650,1450,900)).tobytes()==original.crop((180,650,1450,900)).tobytes()
        seat.drive("mousemove",crop[0],crop[1],"sleep",.15,"mousedown",1)
        try:
            for i in range(1,6):
                seat.drive("mousemove",crop[0]+64*i,crop[1]+40*i,"sleep",.10)
        finally:
            seat.drive("mouseup",1)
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
            assert picker[1:5]==[1600,0,1280,720] and "member=PlaceSelector" in events()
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
        assert image.crop(crop).tobytes()==source(offset).tobytes(),"selection obscured"
        dim=np.asarray(image.crop(shade)).astype(np.int16)
        expected=np.asarray(page.crop((20,390+offset,80,456+offset)))*.53+np.array([8,19,23])*.47
        assert np.abs(dim-np.rint(expected)).max()<=3,"missing secondary mask"
        windows=[w for w in state().get("windows",[]) if w[0]==app.pid]
        print("::notice title=GNOME toolbar::"+str(windows))
        with Image.open(shutil.copy2(template+".png",out/(template+"-template.png"))) as bar:
            reference=np.asarray(bar.convert("RGB"))[3:41,3:-3]
            height=bar.height
        scene=np.asarray(image)
        if mixed:
            # The in-process template renders at 96 dpi. Anchor to Mutter
            # geometry and compare icon shapes across subpixel rasterizations.
            (x,y),=[(w[1],w[2]) for w in windows if w[3:]==[694,height,"FlyPin 滚动截图"]]
            observed=scene[y+3:y+41,x+3:x+691]
            def shape(rgb):
                return cv2.GaussianBlur(rgb,(11,11),2.0)
            score=cv2.matchTemplate(shape(observed),shape(reference),cv2.TM_CCOEFF_NORMED)[0,0]
        else:
            _,score,_,(x,y)=cv2.minMaxLoc(cv2.matchTemplate(scene,reference,cv2.TM_CCOEFF_NORMED))
            x,y=x-3,y-3
        print(f"::notice title=GNOME mask {stage}::global={x},{y} height={height}, match={score}")
        assert [app.pid,x,y,694,height,"FlyPin 滚动截图"] in windows,windows
        assert score>.73 and 1600<=x<=2880-694 and 0<=y<=720-height
        assert x+694<=crop[0] or x>=crop[2] or y+height<=crop[1] or y>=crop[3]
        return x,y,height

    def manual_preview(x,y,offset):
        tx,ty=map(int,Path("toggle").read_text().split())
        assert 0<tx<694 and 0<ty<44
        seat.drive("mousemove",x+tx,y+ty,"sleep",.12,"click",1)
        wait(Path("previewing").is_file,"full preview fallback after toggle")
        inputs=(len(clicks),len(wheels))
        assert links()==1 and inputs==((1,1) if grow else (0,0))
        snap("full-preview")
        if grow:
            with Image.open(shutil.copy2("preview-source.png",out/"preview-source.png")) as preview:
                assert preview.size==(820,498)
                assert preview.convert("RGB").tobytes()==source(0,48).tobytes(),"stitch missing in manual preview"
        seat.drive("key","--delay",90,"Escape")
        wait(Path("resumed").is_file,"Esc returned to compact toolbar")
        seat.drive("mousemove",400,500)
        rx,ry,resumed=toolbar("resumed",offset,"resumed")
        assert resumed==44 and links()==1 and (len(clicks),len(wheels))==inputs
        return rx,ry

    x,y,height=toolbar("initial",0,"ready")
    if grow:
        # 196 px thumbnail content, 4 px padding, 8 px gap, 44 px controls.
        heights=[44+8+4+round(n*196/width) for n in (height0,height0+48)]
        assert heights==[164,175] and height==heights[0] and height<=720-crop[3]<heights[1]
        assert y>=crop[3] and y+height<=720
    elif compact:
        # The 200x128 thumbnail fits either side, but not the full 694x180 surface.
        assert height==44 and (y+height<=100 or y>=620)
        manual_preview(x,y,0)
    else:
        assert (x,y)==(crop[2]-694,430) and height>44
    if not compact and not confirm and not direct and not unplug:
        seat.drive("mousemove",x+12,y+21,"sleep",.14,"mousedown",1)
        try:
            for i in range(1,7):
                seat.drive("mousemove",x+12-62*i,y+21-52*i,"sleep",.11)
        finally:
            seat.drive("mouseup",1)
        seat.drive("mousemove",400,500)
        bx,by,_=toolbar("dragged",0,"ready")
        assert bx<x-260 and by<y-200,"toolbar did not follow the grip"
    local_x=640 if compact else 1070
    seat.drive("mousemove",1600+local_x,324,"sleep",.14,"click",1)
    wait(lambda:clicks,"click through mask")
    seat.drive("mousemove",1600+local_x,325,"sleep",.15,"click",5)
    wait(lambda:wheels,"GTK manual wheel")
    assert clicks==[(local_x,324,1)] and wheels==[(local_x,325,True)],(clicks,wheels)
    wait(Path("appended").is_file,"GTK scroll appended",14)
    ax,ay,expanded=toolbar("scrolled",48,"appended")
    assert (expanded==44 if compact else expanded>height) and links()==1
    if grow:
        ax,ay=manual_preview(ax,ay,48)
    dx,dy=map(int,Path("resumed" if grow else "appended").read_text().split())
    assert (dx,dy)==(590,22)
    if unplug:
        # This is the virtual connector's own session. Do not send Close to
        # FlyPin's separate, user-authorized stream or disconnect its node.
        assert node!=output.node and not Path("stopped").exists()
        session,=set(re.findall(r"/org/freedesktop/portal/desktop/session/[\d_]+/flypin_[\da-f]+",events()))
        close=f"path={session}; interface=org.freedesktop.portal.Session; member=Close\n"
        ended=f"path={session}; interface=org.freedesktop.portal.Session; member=Closed\n"
        assert close not in events() and ended not in events()
        seat.drive("mousemove",400,500)
        print(f"::notice title=GNOME removal::connector node={output.node}, granted node={node}, 248 px before stop")
        output.remove()
        wait(lambda:screen.get_n_monitors()==1,"GTK output removal")
        wait(Path("stopped").is_file,"automatic stop after withdrawal",12)
        wait(lambda:links()==0 and (close in events() or ended in events()),"release before Done")
        assert app.poll() is None and not Path("result.png").exists()
        notice=Path("retained").read_text()
        print(f"::notice title=GNOME retained::{notice} links=0 close={events().count(close)} closed={events().count(ended)}")
        # A late, entirely different document must never replace the last
        # valid frame. Also expose an accidentally retained dark shade.
        late=GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB,False,8,1280,720)
        late.fill(0xff00ffff)
        view.set_from_pixbuf(late)
        settle(.95)
        scene=np.asarray(snap("retained",1600))
        windows=[w for w in state().get("windows",[]) if w[0]==app.pid]
        print("::notice title=GNOME stopped toolbar::"+str(windows))
        stopped,=[w for w in windows if w[3]>0 and w[4]>0]
        _,ax,ay,bw,bh,title=stopped
        assert title=="FlyPin · 长截图已停止" and bw==694 and 0<=ax<=1600-bw and 0<=ay<=1000-bh
        with Image.open(shutil.copy2("stopped.png",out/"stopped-template.png")) as bar:
            reference=np.asarray(bar.convert("RGB"))[3:41,3:-3]
        actual=scene[ay+3:ay+41,ax+3:ax+bw-3]
        agreement=float(np.mean(cv2.absdiff(actual,reference).max(axis=2)<=9))
        unshaded=int(np.sum(np.all(scene==[255,0,255],axis=2)))
        print(f"::notice title=GNOME stopped visible::toolbar={agreement:.3f}, unshaded={unshaded}")
        assert agreement>.78 and unshaded>400000
        assert links()==0 and app.poll() is None and output.state()==output.initial
        dx,dy=map(int,Path("stopped").read_text().split())
        assert (dx,dy)==(519,22)
    seat.drive("mousemove",ax+dx,ay+dy,"sleep",.15,"click",1)
    wait(lambda:app.poll()!=None,"Done and close",10)
    assert app.returncode==0 and links()==0 and len(clicks)==len(wheels)==1
    assert re.findall(r"interface=org\.freedesktop\.portal\.ScreenCast; member=(\w+)",events())==[
        "CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    if unplug:
        assert events().count(close)<=1 and events().count(ended)<=1 and (close in events() or ended in events())
    else:
        assert events().count("interface=org.freedesktop.portal.Session; member=Close")==1
    with Image.open(shutil.copy2("result.png",out/"result.png")) as image:
        assert image.size==(width,height0+48)
        assert image.convert("RGBA").tobytes()==source(0,48).convert("RGBA").tobytes()
    app=None
    settle(.4)
    if unplug:
        assert output.state()==output.initial and links()==0
        snap("released",1600)
        Path("done").touch()
        print("::notice title=GNOME F06-04 secondary unplug::real monitor grant, 2 to 1, links 1/0 before Done, "
              "visible retained notice, late magenta ignored, 79360 pixels exact")
        return
    restored=snap("released")
    assert restored.crop(shade).tobytes()==page.crop((20,438,80,504)).tobytes(),"mask survived completion"
    if grow:
        print("::notice title=GNOME F06-04 growth::820x450 +48, 170 px free, toolbar 694x164 to 694x44, "
              "175 px would overlap. Manual preview and Done each 408360 pixels exact, Esc, links 1/0")
        return
    if compact:
        print("::notice title=GNOME F06-04 compact::secondary 1280x720, crop 230,100 820x520, "
              "694x44 dock collapsed, manual preview, Esc, GTK wheel +48, Done, 465760 pixels exact, links 1/0")
        return
    detail=("injected prior Shell primary 1600x1000 and Scroll action, real mapped preview, Right and Return"
            if confirm else "native picker drag 320x200" if direct else "grip drag")
    print("::notice title=GNOME F06-04 secondary::system chooser, main unshaded, secondary 1280x720+1600, "
          +detail+", preview growth, GTK click and wheel, Done, 79360 pixels exact, links 1/0")

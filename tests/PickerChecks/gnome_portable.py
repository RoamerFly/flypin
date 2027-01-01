"""Offline Wayland run of the unmodified Linux x64 candidate, on private GNOME."""
from contextlib import ExitStack
import hashlib
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time

import wayland_gnome_input as seat
from linux_portable_offline import digest, loaded, namespace, running
from linux_portable_audio import Monitor, SINK


def launch(products, version, mode="editor"):
    assert mode in ("editor","missing","copy","copy-click")
    archive=(products/f"FlyPin-{version}-linux-x64.tar.gz").resolve(strict=True)
    doc=json.loads((products/"candidate.json").read_bytes())
    entry,=[v for v in doc["artifacts"] if v["path"]==archive.name]
    assert doc["commit"]==os.environ["GITHUB_SHA"] and digest(archive)==entry["sha256"]
    out=Path("artifacts/parity/linux-x64/portable-offline").resolve()/("gnome" if mode=="editor" else "gnome-"+mode)
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-weston-",dir=os.environ["RUNNER_TEMP"]) as tmp:
        cmd=["sudo","-n","/usr/bin/unshare","--net","--","/usr/bin/setpriv",
             "--reuid",str(os.getuid()),"--regid",str(os.getgid()),"--clear-groups","--no-new-privs",
             "/usr/bin/env","-i","PATH=/usr/bin:/bin","LANG=C.UTF-8","LC_ALL=C.UTF-8","GITHUB_ACTIONS=true",
             "RUNNER_ENVIRONMENT=github-hosted","RUNNER_TEMP="+os.environ["RUNNER_TEMP"],"HOME="+tmp,
             "XDG_RUNTIME_DIR="+tmp,"XDG_DATA_HOME="+tmp+"/data","XDG_CONFIG_HOME="+tmp+"/config",
             "XDG_CACHE_HOME="+tmp+"/cache","XDG_SESSION_TYPE=wayland","GDK_BACKEND=wayland","GTK_USE_PORTAL=0",
             "GTK_A11Y=atspi","XDG_CURRENT_DESKTOP=GNOME","XDG_SESSION_DESKTOP=gnome","DESKTOP_SESSION=gnome",
             "GSETTINGS_BACKEND=memory","LIBGL_ALWAYS_SOFTWARE=1",
             "xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp","dbus-run-session","--",
             "/usr/bin/python3","-Bu",Path(__file__).resolve(),"--seat",namespace(),str(os.getuid()),archive,out,
             doc["commit"],entry["sha256"],mode]
        with (out/"seat.log").open("wb") as log:
            result=sp.run(cmd,cwd=tmp,stdout=log,stderr=sp.STDOUT,timeout=210)
        log=(out/"seat.log").read_text(errors="replace")
        for line in log.splitlines():
            if line.startswith("::notice"): print(line)
        if result.returncode:
            print(log[-3100:])
            result.check_returncode()


def isolated(stack,outer,uid,archive,output,commit,sha,mode):
    import fcntl,socket,struct
    from PIL import Image
    home=Path.home()
    out=Path(output)
    assert os.geteuid()==int(uid)!=0 and namespace()!=outer and home==Path.cwd()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-weston-")
    with socket.socket(socket.AF_INET,socket.SOCK_DGRAM) as probe:
        flags={name:struct.unpack_from("H",fcntl.ioctl(probe,0x8913,struct.pack("256s",name.encode())),16)[0]
               for _,name in socket.if_nameindex()}
    routes=Path("/proc/net/route").read_text().splitlines()[1:]
    assert "lo" in flags and all(not value&1 for value in flags.values()) and not routes
    report=dict(commit=commit,archive=sha,hostNamespace=outer,namespace=namespace(),flags=flags,routes=routes)
    missing=mode=="missing"
    normal=mode in ("copy","copy-click")
    direct=missing or normal
    base=home/"中文 空格便携版"
    base.mkdir()
    sp.run(["tar","--no-same-owner","-xzf",archive,"-C",base],check=True)
    app=base/"flypin"
    assert not (app/"env/data").exists() and (app/"FlyPin.Save").resolve(strict=True)==app/"FlyPin.Save"
    config=home/"config/xdg-desktop-portal"
    config.mkdir(parents=True)
    (config/"portals.conf").write_text("[preferred]\ndefault=gnome;gtk;\norg.freedesktop.impl.portal.ScreenCast=gnome\n"
        "org.freedesktop.impl.portal.Screenshot=gnome\norg.freedesktop.impl.portal.FileChooser=gtk\n")
    pulse=home/"pulse"
    pulse.mkdir(mode=0o700)
    os.environ.update(PULSE_RUNTIME_PATH=str(pulse),PULSE_SERVER="unix:"+str(pulse/"native"))
    env=seat.profile(dict(os.environ),out,resident=True)
    observer=home/"data/gnome-shell/extensions/geometry@flypin"
    observer.mkdir()
    (observer/"metadata.json").write_text(json.dumps(dict(uuid=observer.name,name="Geometry",
        description="Private chooser geometry",**{"shell-version":["46"]})))
    shutil.copyfile(Path(__file__).with_name("gnome_cast_live.js"),observer/"extension.js")
    # Restrict extra virtual keys and the screenshot-ready signal to this disposable Shell.
    module=observer.parent/"capture-observer@flypin/extension.js"
    source="import St from 'gi://St';\n"+module.read_text()
    settings=home/"schemas/99_flypin.gschema.override"
    settings.write_text(settings.read_text().replace("enable-animations=false","enable-animations=true"))
    assert source.count("'Return','z']")==1 and source.count("const path = home + '/command';")==1
    observer_body="""
            // Read-only timestamps from the private compositor. Neither the
            // capture handler nor the animation settings are modified.
            if (ui && !this.timeline) {
                this.timeline={};
                const note=name=>{
                    this.timeline[name]=GLib.get_monotonic_time();
                    this.timeline.factor=St.Settings.get().slow_down_factor;
                    this.timeline.animations=St.Settings.get().enable_animations;
                    GLib.file_set_contents(home+'/timeline',JSON.stringify(this.timeline));
                };
                ui.connectObject('screenshot-taken',()=>note('taken'),'closed',()=>note('closed'),this);
                note('started');
            }
            if (ui?.visible && ui.mapped && Main.modalCount>0 && ui._selectionButton?.checked) {
                const rect=ui._areaSelector?.getGeometry?.();
                if (rect?.join(',')==='0,0,1600,1000') {
                    const button=ui._captureButton;
                    const prior=this.timeline.button;
                    if (button?.mapped) {
                        const [x,y]=button.get_transformed_position();
                        const [width,height]=button.get_transformed_size();
                        this.timeline.button=[Math.round(x+width/2),Math.round(y+height/2)];
                    }
                    if (!this.timeline.ready || prior?.join()!==this.timeline.button?.join()) {
                        this.timeline.ready=GLib.get_monotonic_time();
                        GLib.file_set_contents(home+'/timeline',JSON.stringify(this.timeline));
                    }
                }
            }
    """ if normal else """
            // GNOME 46 may close the chooser before writing the approved file.
            // Only adjust transition duration in this isolated headless session.
            const slow=GLib.file_test(home+'/slow-close',GLib.FileTest.EXISTS);
            if (slow && this.normalSpeed===undefined) {
                this.normalSpeed=St.Settings.get().slow_down_factor;
                St.Settings.get().slow_down_factor=5;
                GLib.file_set_contents(home+'/adjusted','5');
            } else if (!slow && this.normalSpeed!==undefined) {
                St.Settings.get().slow_down_factor=this.normalSpeed;
                this.normalSpeed=undefined;
                GLib.file_set_contents(home+'/restored','ok');
            }
    """
    module.write_text(source.replace("'Return','z']","'Return','z','g','s','Down','Right','Left','End','Control_L','a','l','e','d','i','t','m','p','period','4']")
        .replace("const path = home + '/command';","const ui=Main.screenshotUI;"+observer_body+"""
            if (ui?.visible && ui.mapped && Main.modalCount>0)
                GLib.file_set_contents(home+'/selection', JSON.stringify(ui._areaSelector?.getGeometry?.() ?? []));
            const path = home + '/command';"""))
    (home/"schemas/99_zcast.gschema.override").write_text("[org.gnome.shell]\n"
        "enabled-extensions=['capture-observer@flypin','geometry@flypin']\n")
    sp.run(["glib-compile-schemas",home/"schemas"],check=True)
    os.environ.pop("DISPLAY")
    import gi
    gi.require_version("Atspi","2.0")
    from gi.repository import Atspi,GLib,Gio
    shell=editor=None

    def start(name,cmd,environment=None):
        log=stack.enter_context((out/(name+".log")).open("wb"))
        return stack.enter_context(running(cmd,env=environment,stdout=log,stderr=sp.STDOUT))

    def events():
        trace=out/"portal.log"
        return trace.read_text(errors="replace") if trace.exists() else ""

    def state():
        file=home/"focus.json"
        return json.loads(file.read_text()) if file.exists() else {}

    def wait(check,label,seconds=15):
        end=time.monotonic()+seconds
        while True:
            for _ in range(25):
                if not GLib.MainContext.default().iteration(False): break
            for process in (shell,editor):
                if process: assert process.poll() is None,(label,process.returncode)
            value=check()
            if value: return value
            if time.monotonic()>end:
                raise TimeoutError((label,state().get("windows",[])))
            time.sleep(.04)

    def settle(seconds):
        end=time.monotonic()+seconds
        wait(lambda:time.monotonic()>=end,"settle")

    def snap(label):
        print("::notice title=GNOME offline::"+label+" "+str(state().get("windows",[]))[:420])
        seat.send("screen")
        path=home/"weston-frame.png"
        with Image.open(path) as shot:
            assert shot.size==(1600,1000),shot.size
            scene=shot.convert("RGB")
        path.unlink()
        scene.save(out/(label+".png"))
        return scene

    start("pulse",["pulseaudio","-n","--daemonize=no","--use-pid-file=no","--exit-idle-time=-1",
        "--log-target=stderr","--load=module-null-sink sink_name="+SINK+" rate=48000 channels=1 channel_map=mono",
        "--load=module-native-protocol-unix"])
    wait((pulse/"native").is_socket,"PulseAudio")
    start("pipewire",["pipewire"])
    wait((home/"pipewire-0").is_socket,"PipeWire")
    start("wireplumber",["wireplumber"])
    shell=start("gnome",["gnome-shell","--headless","--force-animations","--virtual-monitor=1600x1000@60",
        "--wayland","--no-x11","--wayland-display=flypin-test"],env)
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
        assert ".ScreenCast" in intro and ".Screenshot" in intro and Path(f"/proc/{owner}/exe").resolve().name==exe
    monitor=start("portal",["stdbuf","-oL","dbus-monitor","--session",
        *["interface='org.freedesktop."+k+"'" for k in ("portal.ScreenCast","portal.Request","portal.Session",
          "impl.portal.ScreenCast","portal.Screenshot","impl.portal.Screenshot","portal.FileChooser")]])
    window=Gtk.Window(title="FlyPin GTK document")
    stack.callback(window.destroy)
    view=Gtk.Image()
    window.set_decorated(False)
    window.add(view)

    def paint(color):
        pix=GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB,False,8,1600,1000)
        pix.fill(int(color[1:]+"ff",16))
        view.set_from_pixbuf(pix)
        settle(.48)

    crop=(140,100,460,260)
    if direct:
        page=Image.new("RGB",(1600,1000),(217,41,135))
        page.paste((21,137,219),(300,0,1600,1000))
        raw=GLib.Bytes.new(page.tobytes())
        view.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(raw,GdkPixbuf.Colorspace.RGB,False,8,1600,1000,4800))
    else:
        paint("#0000ff")
    window.fullscreen()
    window.show_all()
    wait(window.is_active,"GTK foreground")
    seat.drive("mousemove",850,705)
    settle(.85)
    desktop=snap("desktop").crop(crop)
    if direct:
        client=dict(os.environ,PATH="" if missing else "/usr/bin:/bin")
        assert desktop.tobytes()==page.crop(crop).tobytes()
        clipboard=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        assert not clipboard.wait_is_image_available()
        encoder=app/"env/bin/ffmpeg"
    if missing:
        held=home/"ffmpeg-held.bin"
        assert encoder.resolve(strict=True)==encoder and not os.path.lexists(held)
        assert not (app/"env/data").exists() and os.access(app/"env/bin/wl-copy",os.X_OK)
        original=digest(encoder)
        encoder.rename(held)

        def restore():
            assert not os.path.lexists(encoder) and digest(held)==original
            held.rename(encoder)
            assert digest(encoder)==original and os.access(encoder,os.X_OK)

        rollback=stack.enter_context(ExitStack())
        rollback.callback(restore)
        assert not os.path.lexists(encoder) and digest(held)==original
    elif not normal:
        assert desktop.getcolors(2)==[(51200,(0,0,255))]
        tools=home/"audio-tools"
        tools.mkdir()
        for name in ("pactl","pacat"):
            (tools/name).symlink_to("/usr/bin/"+name)
        client=dict(os.environ,PATH=str(tools))
        audio=Monitor(client,running)
        stack.callback(audio.stop)
    assert monitor.poll() is None and not any(k.startswith("FLYPIN_") for k in client)
    editor=start("flypin",[app/"FlyPin.Save","--capture-copy" if direct else "--capture"],client)

    def key(*names):
        for name in names:
            seat.send("key",name,True)
            settle(.07)
            seat.send("key",name,False)
            settle(.12)
        settle(.22)

    def grant(interface,method):
        prefix="portal."+interface+"; member="+method
        wait(lambda:"interface=org.freedesktop.impl."+prefix in events(),prefix,24)
        sender,=re.findall(r"sender=(:[\d.]+).*?interface=org\.freedesktop\."+re.escape(prefix),events())
        assert pid(sender)==editor.pid

    def picker():
        wait(lambda:any(w[0]==editor.pid and w[5]=="选择截图区域" for w in state()["windows"]),"actual region picker")
        settle(.75)

    def confirm_normal(bounds):
        timeline=home/"timeline"
        def read_timing():
            return json.loads(timeline.read_text()) if timeline.exists() else {}
        wait(lambda:read_timing().get("ready"),"GNOME area mode and full monitor")
        # Wait out any pointer-release and control repositioning animation.
        # Never synthesize two confirms or request another Screenshot.
        settle(.8)
        timing=read_timing()
        assert timing["factor"]==1 and timing["animations"] and "closed" not in timing,timing
        assert json.loads(bounds.read_text())==[0,0,1600,1000]
        if mode=="copy-click":
            x,y=timing["button"]
            assert 0<x<1600 and 0<y<1000
            seat.drive("mousemove",x,y,"sleep",.18)
        confirmed=GLib.get_monotonic_time()
        assert confirmed-read_timing()["ready"]>=500_000,read_timing()
        if mode=="copy-click": seat.drive("click",1)
        else: key("Return")
        token,=set(re.findall(r"flypin_[a-f0-9]{32}",events()))
        def responses():
            return re.findall(rf"path=\S+/{token}; interface=org\.freedesktop\.portal\.Request; member=Response\s+uint32 (\d+)",events())
        try:
            wait(responses,"Screenshot portal result")
            # Shell can emit screenshot-taken after a failure has already
            # reached FlyPin. Observe the order, never search for a late file.
            settle(.8)
        finally:
            trace=read_timing()
            trace.update(confirm=confirmed,method=mode,response=responses(),
                         requests=events().count("interface=org.freedesktop.portal.Screenshot; member=Screenshot"))
            if "closed" in trace and "taken" in trace:
                trace["takenMinusClosedUs"]=trace["taken"]-trace["closed"]
            report["screenshotAnimation"]=trace
            (out/"authorization.json").write_text(json.dumps(trace,indent=2))
            print("::notice title=GNOME 46 normal authorization::"+str(trace))
        assert trace["factor"]==1 and trace["requests"]==1 and trace["response"]==["0"],trace
        picker()

    def authorize():
        grant("Screenshot","Screenshot")
        bounds=home/"selection"
        wait(bounds.exists,"Shell screenshot selection")
        settle(.55)
        key("s")
        seat.drive("mousemove",1599,0,"sleep",.16,"mousedown",1,"sleep",.16,"mousemove",900,410,
                   "sleep",.15,"mousemove",0,999,"sleep",.18,"mouseup",1)
        wait(lambda:json.loads(bounds.read_text())==[0,0,1600,1000],"Shell whole screen")
        if normal:
            confirm_normal(bounds)
        else:
            snap("screenshot")
            slow=home/"slow-close"
            slow.touch()
            wait((home/"adjusted").exists,"isolated Shell animation factor")
            print("::notice title=GNOME 46::screenshot close factor 5 only during authorization")
            try:
                key("Return")
                picker()
            finally:
                slow.unlink()
            wait((home/"restored").exists,"restore Shell animation speed")
            assert (home/"restored").read_text()=="ok"
            report["screenshotAnimation"]={"closeFactor":5,"restored":True}
        if direct:
            report["loaded"]=loaded(editor,app,"FlyPin.Save",["FlyPin.Save.dll","FlyPin.Core.dll",
                "libcoreclr.so","libSkiaSharp.so","Avalonia.Wayland.dll"])
            if missing: assert not os.path.lexists(encoder)
            snap("direct-picker")
        seat.drive("mousemove",140,100,"sleep",.2,"mousedown",1,"sleep",.15,"mousemove",300,180,
                   "sleep",.15,"mousemove",460,260,"sleep",.15,"mouseup",1)
        settle(.52)
        snap("01-drag")
        if direct: return
        key("g")
        grant("ScreenCast","Start")
        share()
        seat.drive("mousemove",850,705)
        picker()
        snap("confirm")
        key("Return")
        report["loaded"]=loaded(editor,app,"FlyPin.Save",["FlyPin.Save.dll","FlyPin.Core.dll",
            "libcoreclr.so","libSkiaSharp.so","Avalonia.Wayland.dll","env/bin/libflypin-portal.so"])

    def share():
        def chooser():
            info=state()
            rows=[w[:5] for w in info.get("windows",[]) if w[0] in (owner,shell.pid)
                  and w[5]=="Share Screen" and w[:5]==info.get("focus")]
            return rows[0] if len(rows)==1 else None

        wait(chooser,"system screen chooser",14)
        settle(.45)
        snap("chooser")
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
                    if item.get_name()=="Share" and not item.get_state_set().contains(Atspi.StateType.SENSITIVE):
                        continue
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

        # With only one monitor the system can preselect it.
        monitors=sorted(set(buttons))
        assert len(monitors)==1,monitors
        def enabled_share():
            return next((i for i in controls() if i[1].lower()=="share"),None)
        if not enabled_share():
            click(monitors[0])
        if chooser():
            button=wait(enabled_share,"enabled Share button")
            snap("selected")
            click(button)

    def check_copy():
        wait(lambda:not any(w[0]==editor.pid and w[5]=="选择截图区域" for w in state()["windows"]),
             "direct copy on release")
        # Wayland only delivers selection offers to the focused client.
        # Shell publishes its entire screen while granting Screenshot. The picker
        # can close before FlyPin has encoded and offered the selected PNG. Do not
        # steal focus from wl-copy while it is still acquiring the clipboard.
        started=time.monotonic()
        offers=[]
        png=Gdk.Atom.intern("image/png",False)
        def selected_offer():
            if not window.is_active() or not clipboard.wait_is_target_available(png):
                return None
            offered=clipboard.wait_for_contents(png)
            if not offered or offered.get_length()<=0:
                return None
            data=bytes(offered.get_data())
            with Image.open(io.BytesIO(data),formats=["PNG"]) as image:
                size=image.size
            if not offers or offers[-1]["size"]!=size:
                offers.append(dict(size=size,seconds=round(time.monotonic()-started,3),
                                   sha256=hashlib.sha256(data).hexdigest()))
                print("::notice title=GNOME clipboard offer::"+str(offers[-1]))
                (out/"offers.json").write_text(json.dumps(offers,indent=2))
                (out/f"offer-{len(offers)}.png").write_bytes(data)
            # Only the known pre-existing full-monitor offer can be transient.
            # Any other incorrect size or pixel mismatch fails immediately.
            return None if size==page.size else data
        if not window.is_active():
            settle(.55)
            if not window.is_active():
                seat.drive("mousemove",75,730,"sleep",.15,"click",1)
        wait(window.is_active,"GTK reader foreground")
        raw=wait(selected_offer,"selected PNG after Shell screenshot",10)
        (out/"offered.png").write_bytes(raw)
        pixbuf=clipboard.wait_for_image()
        assert pixbuf and window.is_active()
        for payload in (raw,pixbuf.save_to_bufferv("png",[],[])[1]):
            with Image.open(io.BytesIO(payload),formats=["PNG"]) as image:
                rgb=image.convert("RGB")
                assert rgb.size==desktop.size==(320,160) and rgb.tobytes()==desktop.tobytes(),rgb.size
        assert editor.poll() is None
        assert "interface=org.freedesktop.portal.ScreenCast;" not in events()
        if normal:
            assert encoder.is_file()
            return dict(command="--capture-copy",crop=crop,exactRgbPixels=51200,offers=offers,
                        sourceSha256=hashlib.sha256(desktop.tobytes()).hexdigest(),
                        clipboardSha256=hashlib.sha256(rgb.tobytes()).hexdigest())
        assert not os.path.lexists(encoder)
        # The application still starts without any PATH fallback. The packaged
        # wl-copy must handle its own stdin dependency without changing this.
        assert client["PATH"]=="" and shutil.which("cat",path=client["PATH"]) is None
        assert "exec cat:" not in (out/"flypin.log").read_text(errors="replace")
        rollback.close()
        return dict(command="--capture-copy",missingBeforeAndAfter=True,emptyClientPath=True,
                    crop=crop,exactRgbPixels=51200,offers=offers,
                    sourceSha256=hashlib.sha256(desktop.tobytes()).hexdigest(),
                    clipboardSha256=hashlib.sha256(rgb.tobytes()).hexdigest(),
                    encoderBefore=original,encoderRestored=digest(encoder))

    try:
        authorize()
        if direct:
            report[mode]=check_copy()
            (out/"results.json").write_text(json.dumps(report,indent=2))
            label="copy without FFmpeg" if missing else "normal-speed authorized copy"
            print(f"::notice title=GNOME offline {label} passed::"+str(report[mode]))
            return
        from gnome_portable_editor import exercise
        report["editor"]=exercise(app,audio,out,editor,state,wait,settle,snap,key,paint)
        report["audio"]=audio.report
        (out/"results.json").write_text(json.dumps(report,indent=2))
        print("::notice title=GNOME offline editor passed::"+str(report["editor"]))
    except Exception as error:
        print("::notice title=GNOME offline exception::"+repr(error)[:480].replace("\n"," "))
        print("::notice title=GNOME offline failed::"+str(state())[:710])
        print("::notice title=Portal methods::"+str(re.findall(r"interface=org.freedesktop.portal.(\w+); member=(\w+)",events())))
        for label in ("flypin","gnome","pulse"):
            print(label,(out/(label+".log")).read_text(errors="replace")[-540:])
        if shell.poll() is None: snap("failure")
        raise


if __name__=="__main__":
    assert os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.getenv("GITHUB_ACTIONS")=="true"
    assert os.geteuid()!=0 and sys.platform=="linux"
    if sys.argv[1]=="--seat":
        with ExitStack() as stack: isolated(stack,*sys.argv[2:])
    else:
        launch(Path(sys.argv[1]),*sys.argv[2:])

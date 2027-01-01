"""F09-03/05. Called only from the isolated wayland_classic_input seat.

The outer desktop supplies pointer and key events. The private ScreenCast
service grants only its own generated PipeWire stream. Its Start response
is not evidence of desktop consent or that FlyPin started recording.
"""
from contextlib import ExitStack
import ctypes as ct
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess as sp


def prepare(binary,app,env):
    for k in list(env):
        if k.startswith(("PIPEWIRE_","PULSE_","FLYPIN_XVFB")):
            del env[k]
    env["FLYPIN_WAYLAND_RECORD"] = "1"
    if env.get("FLYPIN_REVOKE_AUDIO_UI")=="1":
        pulse=Path(env["HOME"])/"pulse"
        pulse.mkdir(mode=0o700)
        env.update(PULSE_SERVER="unix:"+str(pulse/"native"),PULSE_RUNTIME_PATH=str(pulse),
                   PULSE_STATE_PATH=str(pulse),PULSE_COOKIE=str(pulse/"cookie"))
    worker = binary.parent.parent/"FlyPin.Recording"/"release"
    required = [worker/("FlyPin.Recording"+ext) for ext in ("",".deps.json",".runtimeconfig.json",".dll")]
    missing = [str(p) for p in required if not p.is_file() or not p.stat().st_size]
    missing += [p for p in ("ffmpeg","pipewire","wireplumber","pw-dump","gst-launch-1.0","gst-inspect-1.0")
                if not shutil.which(p)]
    if missing:
        raise RuntimeError(f"Missing recording components: {missing}")
    shutil.copytree(worker,app/"env/recorder")
    (app/"env/bin").mkdir()
    shutil.copy2(shutil.which("ffmpeg"),app/"env/bin/ffmpeg")
    if env.get("FLYPIN_QUICK_EMPTY")=="1":
        assert env["RUNNER_ENVIRONMENT"]=="github-hosted" and env["GITHUB_ACTIONS"]=="true"
        assert env["FLYPIN_MONITOR_REOPEN"]=="1" and env.get("FLYPIN_INTERRUPT_BOTH")!="1"
        assert app.parent==Path(env["HOME"]) and app.parent.parent==Path(env["RUNNER_TEMP"])
        assert app.parent.name.startswith("flypin-weston-") and app.name=="FlyPin"
        private=app/"env/bin/ffmpeg"
        private.rename(private.with_name("ffmpeg-original"))
        shutil.copyfile(Path(__file__).with_name("wayland_quick_empty.py"),private)
        private.chmod(0o755)
    if env.get("FLYPIN_INTERRUPT_BOTH")=="1":
        from wayland_resize_live import interrupt_private_encoder
        interrupt_private_encoder(app,env)
        del env["FLYPIN_WAYLAND_ENCODER_LIVE"]


def watch_workers(stack):
    # An IN_OPEN watch on the two actual private executables also catches a
    # worker that starts and exits before the next UI check. No process scan.
    libc = ct.CDLL(None,use_errno=True)
    fd = libc.inotify_init1(os.O_NONBLOCK|os.O_CLOEXEC)
    assert fd>=0,ct.get_errno()
    stack.callback(os.close,fd)
    watches = {}
    for binary in ("env/recorder/FlyPin.Recording","env/bin/ffmpeg"):
        wd = libc.inotify_add_watch(fd,os.fsencode(binary),32)
        assert os.access(binary,os.X_OK) and wd>=0,binary
        watches[wd] = Path(binary).name

    def check(workbench=False,allow_staging=False):
        try:
            opened = os.read(fd,4096)
        except BlockingIOError:
            opened = b""
        assert allow_staging or not opened,"Unexpected recorder/encoder executable open before Start"
        films = [p.name for p in Path.home().rglob("*") if p.is_file() and
                 not (workbench and p.suffix.lower()==".flypin") and
                 p.suffix.lower() in {".mp4",".gif",".webp",".mkv",".ffconcat",".flypin",".mov",".avi",".part"}]
        assert not films,films
        if allow_staging:
            # File watches carry no name. Report where the empty stream was
            # rejected without conflating an idle worker with a running clip.
            import struct
            return sorted({watches[wd] for wd,mask,_,size in struct.iter_unpack("iIII",opened) if mask&32})
    return check


def stream(stack,out,wait,settle,source=None):
    def start(program,*args,**kwargs):
        log = stack.enter_context((out/(Path(program).name+".log")).open("wb"))
        proc = sp.Popen([program,*args],stdout=log,stderr=sp.STDOUT,**kwargs)
        def stop():
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=2)
        stack.callback(stop)
        return proc

    assert Path(os.environ["XDG_RUNTIME_DIR"])==Path.home() and "DISPLAY" not in os.environ
    sock = Path.home()/"pipewire-0"
    assert not sock.exists()
    for plugin in ("pipewiresink","pipewiresrc","videotestsrc","videoconvert","appsink","identity"):
        assert sp.run(["gst-inspect-1.0",plugin],stdout=sp.DEVNULL,timeout=5).returncode==0,("missing",plugin)
    server = start("pipewire")
    wait(sock.is_socket,"private PipeWire socket")
    manager = start("wireplumber")
    settle(.7)
    if os.getenv("FLYPIN_REVOKE_AUDIO_UI")=="1":
        import array, math
        assert os.environ["FLYPIN_WAYLAND_NATIVE_PAUSED"]=="1"
        private=Path.home()/"pulse"/"native"
        assert os.environ["PULSE_SERVER"]=="unix:"+str(private) and not private.exists()
        daemon=start("pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",
                     "-L","module-null-sink sink_name=tone800 rate=48000",
                     "-L","module-native-protocol-unix socket="+str(private))
        wait(private.is_socket,"private Pulse socket")
        tone=Path.home()/"tone.raw"
        tone.write_bytes(array.array("h",(round(8400*math.sin(math.tau*n/60)) for n in range(60))).tobytes()*800*90)
        player=start("pacat","--playback","--raw","--format=s16le","--channels=1","--rate=48000",
                     "--latency-msec=70","--device=tone800",stdin=stack.enter_context(tone.open("rb")))
        settle(.7)
        assert daemon.poll() is None and player.poll() is None
    sink = ["!","pipewiresink","mode=provide","stream-properties=props,media.class=Video/Source"]
    if os.getenv("FLYPIN_WAYLAND_RESIZE_LIVE")=="1":
        driver=Path(os.environ["RUNNER_TEMP"])/"flypin-resize-source"
        assert driver.is_file() and not driver.is_symlink()
        mode=out/"source-mode"
        mode.write_text("0")
        video=start(str(driver),str(mode))
    elif source is None:
        video = start("gst-launch-1.0","-q","videotestsrc","is-live=true","pattern=green","!",
                      "video/x-raw,format=BGRx,width=800,height=500,framerate=10/1",*sink)
    else:
        width,height = source.size
        video = start("gst-launch-1.0","-q","fdsrc","fd=0","!","rawvideoparse","format=bgrx",
                      f"width={width}",f"height={height}","framerate=10/1",*sink,stdin=sp.PIPE)
        source.feed(stack,video.stdin)
    nodes = []
    def ready():
        for p in (server,manager,video):
            assert p.poll() is None,(p.args[0],p.returncode,(out/(Path(p.args[0]).name+".log")).read_text()[-220:])
        nodes[:] = [n["id"] for n in pipewire_snapshot()
                    if n["type"]=="PipeWire:Interface:Node" and
                    n["info"]["props"].get("media.class")=="Video/Source"]
        return bool(nodes)
    wait(ready,"private Video/Source")
    node, = nodes
    return node


def pipewire_snapshot():
    # A link can disappear during pw-dump. If the tool outputs multiple
    # batches, request a fresh, single snapshot. Never merge graph epochs.
    import time
    for attempt in range(4):
        data=sp.check_output(["pw-dump"],timeout=4)
        try:
            entries=json.loads(data)
        except json.JSONDecodeError as error:
            if error.msg!="Extra data" or attempt==3:
                raise
            time.sleep(.08)
            continue
        assert isinstance(entries,list)
        return entries


def active_links(node):
    # Count only outgoing links of this fixture's live synthetic source.
    # A terminated provider must not count as a successful client detach.
    assert Path(os.environ["XDG_RUNTIME_DIR"])==Path.home() and "DISPLAY" not in os.environ
    entries=pipewire_snapshot()
    assert any(n["id"]==node and n["type"]=="PipeWire:Interface:Node" and
               n["info"]["props"].get("media.class")=="Video/Source" for n in entries),"provider disappeared"
    return sum(int(n["info"]["output-node-id"])==node for n in entries if n["type"]=="PipeWire:Interface:Link")


def bind_cast(bus,root,calls,node):
    from gi.repository import Gio,GLib
    V = GLib.Variant
    schema = Gio.DBusNodeInfo.new_for_xml("""<node>
    <interface name="org.freedesktop.portal.ScreenCast">
      <method name="CreateSession"><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="SelectSources"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="Start"><arg type="o" direction="in"/><arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="OpenPipeWireRemote"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="h" direction="out"/></method>
    </interface>
    <interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
    </node>""")
    # The ordinary revoke scenarios use a monitor. A separate window grant
    # keeps the control bar visible while its modal question is open.
    monitor = os.getenv("FLYPIN_WAYLAND_MONITOR")=="1" and os.getenv("FLYPIN_REVOKE_MODAL_UI")!="1"
    client = session = None
    def receive(conn,sender,path,interface,method,args,reply):
        nonlocal client,session
        try:
            if method=="Close":
                assert client==sender and session==path
                calls.append(method)
                reply.return_value(V("()",()))
                return
            values = args.unpack()
            opts = values[-1]
            if method!="CreateSession":
                assert sender==client and values[0]==session
            if method=="OpenPipeWireRemote":
                assert node is not None and calls[-1]=="Start"
                with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as remote:
                    remote.connect(str(Path.home()/"pipewire-0"))
                    fds = Gio.UnixFDList.new()
                    index = fds.append(remote.fileno())
                    calls.append(method)
                    reply.return_value_with_unix_fd_list(V("(h)",(index,)),fds)
                return
            owner = sender[1:].replace(".","_")+"/"
            request = root+"/request/"+owner+opts["handle_token"]
            status,result = 0,{}
            if method=="CreateSession":
                assert not calls
                client = sender
                session = root+"/session/"+owner+opts["session_handle_token"]
                conn.register_object(session,schema.interfaces[1],receive)
                result["session_handle"] = V("s",session)
            elif method=="SelectSources":
                if os.getenv("FLYPIN_WAYLAND_SCROLL_MASK")=="1":
                    assert opts["types"]==1 and not opts["multiple"],opts
                else:
                    assert opts["types"] in (2,3) and not opts["multiple"],opts
                if monitor:
                    assert opts["types"] & 1,opts
            elif method=="Start":
                if node is None:
                    status = 1
                else:
                    kind = 1 if monitor else 2
                    metadata = {"source_type":V("u",kind)}
                    if os.getenv("FLYPIN_WAYLAND_NATIVE_PAUSED")=="1":
                        assert kind==1
                        provider,=[n for n in pipewire_snapshot()
                                   if n["id"]==node and n["type"]=="PipeWire:Interface:Node"]
                        serial=int(provider["info"]["props"]["object.serial"])
                        assert serial>0
                        metadata["pipewire-serial"]=V("t",serial)
                    if os.getenv("FLYPIN_WAYLAND_MONITOR_INK")=="1":
                        assert kind==1
                        mismatch=os.getenv("FLYPIN_WAYLAND_BAD_MASK") if os.getenv("FLYPIN_WAYLAND_SCROLL_MASK")=="1" else None
                        origin=-1 if mismatch=="wrong-origin" else 0
                        width=1599 if mismatch=="wrong-size" else 1600
                        if os.getenv("FLYPIN_GNOME_INK_SECONDARY")=="1":
                            assert os.getenv("FLYPIN_WAYLAND_SCROLL_MASK")!="1"
                            metadata.update(position=V("(ii)",(1600,0)),size=V("(ii)",(1280,720)))
                        else:
                            metadata.update(position=V("(ii)",(origin,0)),size=V("(ii)",(width,1000)))
                    result["streams"] = V("a(ua{sv})",[(node,metadata)])
            calls.append(method)
            reply.return_value(V("(o)",(request,)))
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(status,result)))
        except Exception as exc:
            calls.append(repr(exc))
            reply.return_dbus_error("org.freedesktop.portal.Error.Failed",str(exc))
    bus.register_object(root,schema.interfaces[0],receive)

    def revoke():
        # Signal only this private grant, independently of the provider.
        # Keep its PipeWire node alive to catch use after revocation.
        assert client and session and calls[-1]=="OpenPipeWireRemote",calls
        bus.emit_signal(client,session,"org.freedesktop.portal.Session","Closed",V("(a{sv})",({},)))
        calls.append("Closed")

    return revoke


def options(out,observed,snap,wait,settle):
    import cv2
    import numpy as np
    cv2.setNumThreads(1)
    wait(lambda:any(s.startswith(("options ready","options error")) for s in observed()),"independent options dialog")
    lines = observed()
    line, = [s for s in lines if s.startswith(("options ready","options error"))]
    # Fractional initial scaling rounds the offscreen client bitmap up
    # independently of the fixed logical content and button bounds.
    sizes=("455x406","456x407") if os.getenv("FLYPIN_GNOME_MIXED_CAST")=="1" else ("455x406",)
    assert any(line.endswith(f"size={size} body=455x365 defaults=True fixed=True") for size in sizes),line
    cx,cy = map(int,line.split()[2:4])
    assert (cx,cy)==(218,366),(cx,cy)
    expected = {"systemAudio":(79,12,62,32),"microphone":(79,55,62,32),"systemAudioDevice":(147,10,286,34),
                "microphoneDevice":(147,53,286,34),"loadCameras":(18,124,415,36),"cameraCorner":(18,170,415,35),
                "inputCues":(18,213,415,36),"quick":(18,255,415,36),"cancel":(166,307,104,36),"start":(289,307,144,36)}
    for field,rect in expected.items():
        row, = [s.split() for s in lines if s.startswith("field "+field+" ")]
        assert row[-1]=="visible=True" and all(abs(int(a)-b)<=1 for a,b in zip(row[2:6],rect)),row
    ref = shutil.copy2("record-options.png",out/"record-options.png")
    patch = cv2.imread(str(ref))[4:-4,4:-4]
    assert patch.std()>2
    # Locate the real dialog in the nested compositor. Only the external
    # driver sees the Xvfb coordinates, never the application under test.
    for _ in range(6):
        screen = np.ascontiguousarray(np.asarray(snap("options"))[:,:,::-1])
        _,score,_,(px,py) = cv2.minMaxLoc(cv2.matchTemplate(screen,patch,cv2.TM_CCOEFF_NORMED))
        seen = screen[py:py+patch.shape[0],px:px+patch.shape[1]]
        agreement = np.mean(cv2.absdiff(patch,seen).max(axis=2)<=8)
        if score>.72 and agreement>.78:
            return px-4+cx,py-4+cy,round(float(agreement),3)
        settle(.15)
    raise AssertionError(("dialog not visible",score,agreement))


def run(name,out,bus,root,cast,origin,actions,requested,drag,move,xd,key,wait,settle,snap,observed):
    button,denied,cancel = name in ("record-button","record-gnome-ink"),name=="record-denied",name=="record-cancel"
    secondary=name=="record-gnome-ink" and os.getenv("FLYPIN_GNOME_INK_SECONDARY")=="1"
    def click(x,y):
        move(x,y)
        settle(.15)
        xd("mousedown",1,"sleep",".12","mouseup",1)
        settle(.2)

    with ExitStack() as stack:
        check = watch_workers(stack)
        if secondary:
            log=stack.enter_context((out/"placement.log").open("wb"))
            observer=sp.Popen(["stdbuf","-oL","dbus-monitor","--session","interface='org.flypin.Recording'"],
                              stdout=log,stderr=sp.STDOUT)
            def stop_observer():
                if observer.poll() is None:
                    observer.terminate()
                    observer.wait(timeout=3)
            stack.callback(stop_observer)
        reuse = os.getenv("FLYPIN_WAYLAND_REUSE")=="1"
        if not reuse:
            source = None
            if name in ("record-monitor","record-gnome-ink","record-encoder-live","record-revoked","record-revoked-quick","record-revoked-paused"):
                from PIL import Image
                from wayland_reuse_input import Source
                source=Source(Image.new("RGB",(1280,720) if secondary else (800,500),"lime"))
            node = None if denied else stream(stack,out,wait,settle,source)
            revoke=bind_cast(bus,root,cast,node)
        wait(lambda:len(actions)>=2 and origin.is_active(),"F1 binding and GTK foreground")
        assert not Path("env/data/settings.xml").exists(),"unexpected customized profile"
        move(1380,830)
        key("F1")
        wait(lambda:"open Avalonia.Wayland passive=False" in observed(),"F1 -> ordinary native picker",14)
        settle(.85)
        assert requested==[True] and actions==["CreateSession","BindShortcuts","F1"],actions
        if secondary:
            # A 525x229 crop of the 1600x1000 primary maps to 420x165
            # in the independently granted secondary monitor stream.
            xd("mousemove",400,250,"sleep",.12,"mousedown",1,"sleep",.18,
               "mousemove",670,360,"sleep",.12,"mousemove",925,479,"sleep",.15,"mouseup",1)
            settle(.7)
            snap("drag")
        else:
            drag()
        before = observed()
        toolbar="toolbar 400,250,525,229" if secondary else "toolbar 250,170,840,330"
        assert toolbar in before and not cast and "options opened" not in before,before
        if reuse:
            import wayland_reuse_input as workbench
            return workbench.test(name,out,bus,root,cast,requested,stack,check,move,xd,key,click,wait,settle,snap,observed)
        record, = [s for s in before if s.startswith("record-button ")]
        assert "release=True enabled=True text=False" in record and "Edit,Scroll,Record,Pin,Save" in record,record
        if button:
            click(*map(int,record.split()[1:3]))
        else:
            key("g")
        wait(lambda:"Start" in cast,"independent ScreenCast session")
        assert ("record clicked" if button else "key G") in observed(),observed()
        expected = ["CreateSession","SelectSources","Start"]
        phase = "private ScreenCast declined, no PipeWire remote"
        if not denied:
            expected.append("OpenPipeWireRemote")
            if secondary:
                mark="1280x720 320,180,420,165 custom=True toolbar=False"
                wait(lambda:"grant initial "+mark in observed(),"secondary editable confirmation",14)
                settle(.65)
                assert cast==expected and "options opened" not in observed(),cast
                snap("confirmation")
                check()
                key("Return")
                assert "grant Return "+mark in observed(),observed()
                cx,cy,_=options(out,observed,snap,wait,settle)
                check()
                if os.getenv("FLYPIN_SECONDARY_RESIZE")=="1":
                    from wayland_resize_live import check_interruption
                    detail=check_interruption(node,out,bus,root,cast,cx,cy,move,click,wait,settle,snap,observed,None)
                else:
                    from wayland_monitor_input import check_monitor
                    detail=check_monitor(source,out,bus,root,cast,origin,actions,cx,cy,move,key,click,wait,settle,snap,observed,xd)
                assert observer.poll() is None
                wait(lambda:active_links(node)==0,"release monitor link")
                assert cast==expected+["Close"] and requested==[True],(cast,requested)
                return detail
            initial = "grant initial 800x500 125,85,420,165 custom=True toolbar=False"
            wait(lambda:initial in observed(),"shared source remapped to editable confirmation",14)
            move(1380,830)
            settle(.65)
            assert cast==expected and "options opened" not in observed(),cast
            frame = snap("confirmation")
            def green(frame,p):
                r,g,b = frame.getpixel(p)
                return r<16 and g>240 and b<16
            assert green(frame,(295,300)) and not green(frame,(1140,300)),frame.getpixel((295,300))
            move(640,330)
            xd("mousedown",1)
            try:
                settle(.12)
                move(692,354)
                settle(.12)
                move(744,378)
                settle(.15)
            finally:
                xd("mouseup",1)
            move(1380,830)
            settle(.35)
            after = snap("moved")
            assert not green(after,(295,300)) and green(after,(1140,300)),"reselected frame not visible"
            check()
            assert "options opened" not in observed() and cast==expected
            event = "Escape" if cancel else "Return"
            key(event)
            assert f"grant {event} 800x500 177,109,420,165 custom=True toolbar=False" in observed(),observed()
            phase = "private ScreenCast accepted, real PipeWire green 800x500, remap 125,85 -> 177,109"
            if cancel:
                phase += ", Esc during confirmation"
            else:
                cx,cy,score = options(out,observed,snap,wait,settle)
                assert cast==expected and observed().count("closed")==2
                if os.getenv("FLYPIN_REVOKE_AUDIO_UI")=="1":
                    # Opening options queries the real worker --audio-devices.
                    # No encoder, audio reader or movie may exist before Start.
                    assert set(check(allow_staging=True))=={"FlyPin.Recording"}
                else:
                    check()
                def pause():
                    wait(lambda:origin.is_active(),"GTK receiver ready for physical pause shortcut")
                    before=actions.count("F1")
                    key("F1")
                    wait(lambda:actions.count("F1")==before+1,"GTK sent F1 to the pause binding")
                if name in ("record-resize-live","record-encoder-live"):
                    from wayland_resize_live import check_interruption
                    stall=os.getenv("FLYPIN_INTERRUPT_STALL")=="1"
                    manual=stall or os.getenv("CLOCK_CAMERA_UI")=="1"
                    detail=check_interruption(node,out,bus,root,cast,cx,cy,move,click,wait,settle,snap,observed,source,
                                              pause if manual else None,key)
                    pauses=3 if os.getenv("FLYPIN_RETAKE_CAMERA")=="1" and os.getenv("FLYPIN_RETAKE_RACE")!="1" else int(manual)
                    assert cast==expected+["Close"] and actions==["CreateSession","BindShortcuts","F1"]+["F1"]*pauses,(cast,actions)
                    return detail
                if name in ("record-revoked","record-revoked-quick","record-revoked-paused"):
                    from wayland_record_revoked import check_revoked
                    paused=name=="record-revoked-paused"
                    detail=check_revoked(stack,name.endswith("-quick"),source,node,out,bus,root,cast,revoke,
                                         cx,cy,move,click,wait,settle,snap,observed,pause if paused else None,key)
                    ending=["Close"] if os.getenv("FLYPIN_WAYLAND_RESIZE_LIVE")=="1" else ["Closed","Close"]
                    assert cast==expected+ending and requested==[True],(cast,requested)
                    expected_pauses=2 if os.getenv("FLYPIN_RETRY_LOSS")=="1" else int(paused)
                    assert actions==["CreateSession","BindShortcuts","F1"]+["F1"]*expected_pauses,actions
                    return detail
                if name in ("record-monitor","record-gnome-ink"):
                    from wayland_monitor_input import check_monitor
                    detail=check_monitor(source,out,bus,root,cast,origin,actions,cx,cy,move,key,click,wait,settle,snap,observed,
                                         xd if name=="record-gnome-ink" else None)
                    if os.getenv("FLYPIN_QUICK_EMPTY")=="1":
                        wait(lambda:active_links(node)==0,"release after quick resume failure")
                    assert cast==expected+["Close"] and requested==[True],(cast,requested)
                    return detail
                if name=="record-ink":
                    if os.getenv("FLYPIN_WAYLAND_CUES")=="1":
                        import wayland_manual_cues as ink
                    else:
                        import wayland_ink_input as ink
                    detail = ink.record(out,bus,root,cast,origin,cx,cy,move,xd,key,click,wait,settle,snap,observed)
                    assert cast==expected+["Close"] and requested==[True],cast
                    return f"{phase}, {detail}"
                click(cx,cy)
                wait(lambda:"options closed" in observed(),"physical Cancel closes options")
                assert observed().count("options cancel clicked")==1,observed()
                phase += f", 455x365+41 options, 10 controls, audio/camera/cues/quick off, pixels={score}, Cancel"
        wait(lambda:cast[-1]=="Close" and origin.is_active(),"release share and restore GTK",12)
        settle(.55)
        lines = observed()
        assert cast==expected+["Close"] and requested==[True],cast
        assert lines.count("closed")==1+(not denied) and lines.count("options opened")==int(not (denied or cancel)),lines
        assert "options start clicked" not in lines and not any("FlyPin · 录屏" in s for s in lines),lines
        check()
        snap("returned")
        return (f"F1 -> 840x330 -> {'button' if button else 'G'} -> {phase}, "
                "session closed, no recorder/encoder open, no movie")

"""F09-07/15. A named audio device disappears before Start or during a take.

Only private null sinks and remapped sources below are loaded. The
non-default source returns under a new index and label, with the same ID.
The X11 modes capture a real Xvfb surface instead of generated frames.
In x11-output-stop the missing output stays offline through editing and export.
The x11-pulse-stop mode ends only its private Pulse daemon, retries offline and exports.
The paused-loss mode manually pauses before unplug and tries Continue twice.
The quick-mix-loss mode keeps a second, named playback source live throughout.
With both default-stream flags, verify a live monitor move before cutting
only the application's capture reader, in ordinary or quick mode.
"""
from contextlib import ExitStack
from pathlib import Path
import array
import cmath
import json
import math
import os
import shutil
import subprocess as sp
import sys
import tempfile
import time


def levels(samples,frames,frequencies=(800,1200)):
    # Same central 75 ms windows and thresholds as record_pause_audio.py.
    peaks=[]
    for hz in frequencies:
        wave=[cmath.exp(-1j*math.tau*hz*n/48000) for n in range(3600)]
        rows=[]
        for frame in range(1,frames-1):
            start=4000*frame+200
            data=samples[start:start+3600]
            assert len(data)==3600
            rows.append(round(abs(sum(a*b for a,b in zip(wave,data)))/1800))
        peaks.append((min(rows),max(rows)))
    return peaks


def check_colors(movie,frames,before):
    video=sp.check_output(["ffmpeg","-v","error","-nostdin","-protocol_whitelist","file","-i",movie,
                           "-map","0:v:0","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],timeout=10)
    size=320*128*3
    assert len(video)==frames*size,(frames,len(video))
    peak=0
    for i in range(frames):
        image=video[size*i:size*(i+1)]
        g,b=image[1::3],image[2::3]
        if i>=before:
            g,b=b,g
        peak=max(peak,max(image[::3]),max(g),255-min(b))
        assert peak<=12,("blue/green order or paused frame",i,peak)
    return peak


def bands(samples,hz):
    wave=[cmath.exp(-1j*math.tau*hz*n/48000) for n in range(3600)]
    starts=[*range(0,len(samples)-3600,400),len(samples)-3600]
    return [round(abs(sum(a*b for a,b in zip(wave,samples[s:s+3600])))/1800) for s in starts]


def verify_loss(movie,samples,frames,segments,manual=False,reference=None,quick=False):
    single=quick or reference is not None
    assert len(segments)==(1 if single else 2),segments
    before,after=(segments[0],0) if single else segments
    assert min(segments)>=12 and frames==before+after,(segments,frames)
    peak=check_colors(movie,frames,before)
    # Cover the entire track, including the cut and both ends. The unavailable
    # source may go quiet before Pause seals it. A default-route tone anywhere
    # is a failure, including during that gap.
    unwanted=bands(samples,800)
    left=levels(samples[:4000*12],12)[1]
    if quick:
        # Only the microphone was removed. Require both components in each
        # active window and the unaffected playback through the last interior frame.
        monitor,=levels(samples,frames,(1600,))
        report=(f"{frames} blue frames match sealed length, all RGB peak {peak}, {len(samples)} samples, "
                f"1200Hz mic before loss {left}, 1600Hz output interior {monitor}, "
                f"800Hz max {max(unwanted)} in {len(unwanted)} overlapping windows")
        assert max(unwanted)<300 and min(left[0],monitor[0])>=1000,report
        return report
    if reference is not None:
        # The last frames can fall silent as the writer exits. Require every
        # audible frame in the original to survive the export, including ends.
        active=bands(samples,1200)[::10][:frames]
        assert len(active)==frames
        report=(f"{frames} blue frames, all RGB peak {peak}, {len(samples)} samples, "
                f"800Hz max {max(unwanted)} in {len(unwanted)} windows, "
                f"1200Hz active {left}, audible frames {sum(v>=1000 for v in active)}")
        assert max(unwanted)<300 and left[0]>=1000,report
        if reference:
            assert all(a<1000 or b>=1000 for a,b in zip(reference,active,strict=True)),(report,reference,active)
        else:
            reference.extend(active)
        return report
    tails=levels(samples[:4000*before],before)[1],levels(samples[4000*before:],after)[1]
    right=levels(samples[4000*before+4000:],after-1)[1]
    report=(f"{before}+{after} frames, blue/green all RGB peak {peak}, {len(samples)} samples, "
            f"800Hz max {max(unwanted)} at {unwanted.index(max(unwanted))*400}, "
            f"1200Hz segments {tails}, active {left}/{right}, {len(unwanted)} overlapping windows")
    assert max(unwanted)<300 and min(left[0],right[0])>=1000,report
    if manual:
        # Removal was wholly inside the pause. Both active clips must
        # retain the selected tone across all complete interior frames.
        assert min(pair[0] for pair in tails)>=1000,report
    return report


def decode_samples(movie):
    raw=Path(movie).suffix==".mkv"
    probe=["ffprobe","-v","error"]+(["-count_frames"] if raw else [])
    streams=json.loads(sp.check_output([*probe,"-show_streams","-of","json",movie],
                                       timeout=6))["streams"]
    assert len(streams)==2,"expected a single video and a single audio track"
    video,=[s for s in streams if s["codec_type"]=="video"]
    audio,=[s for s in streams if s["codec_type"]=="audio"]
    frames=int(video["nb_read_frames" if raw else "nb_frames"])
    assert (video["width"],video["height"],video["r_frame_rate" if raw else "avg_frame_rate"])==(320,128,"12/1")
    assert int(audio["sample_rate"])==48000 and frames>=14,frames
    pcm=sp.check_output(["ffmpeg","-v","error","-nostdin","-protocol_whitelist","file","-i",movie,
                         "-map","0:a:0","-ac","1","-ar","48000","-f","s16le","pipe:1"],timeout=8)
    samples=array.array("h",pcm)
    assert abs(len(samples)-4000*frames)<(1 if raw else 2400),(len(samples),frames)
    return frames,samples


def decode(movie,segments=None,manual=False,reference=None,quick=False):
    frames,samples=decode_samples(movie)
    if segments:
        return verify_loss(movie,samples,frames,segments,manual,reference,quick)
    peaks=levels(samples,frames)
    report=f"{frames} frames, 48 kHz {len(samples)} samples, per-frame 800/1200 Hz min-max {peaks}"
    assert peaks[0][1]<300 and peaks[1][0]>=1000,report
    return report


def watch_sealed(stack,clip):
    # Watch the private session and its parent. A final listing alone cannot
    # distinguish no recording from a substitute clip created and deleted.
    import ctypes as ct
    import struct
    libc=ct.CDLL(None,use_errno=True)
    fd=libc.inotify_init1(os.O_NONBLOCK|os.O_CLOEXEC)
    assert fd>=0,ct.get_errno()
    stack.callback(os.close,fd)
    for folder in (clip.parent,clip.parent.parent):
        assert libc.inotify_add_watch(fd,os.fsencode(folder),0x100|0x80|0x400|0x800)>=0,ct.get_errno()

    def verify():
        while True:
            try:
                data=os.read(fd,16384)
            except BlockingIOError:
                return
            at=0
            while at<len(data):
                _,mask,_,length=struct.unpack_from("iIII",data,at)
                name=data[at+16:at+16+length].rstrip(b"\0")
                assert not (mask & (0x4000|0x8000|0x400|0x800)),("session watch lost",mask)
                assert not name.endswith(b".mkv") and not name.startswith(b".FlyPin-"),"new clip or session during failed retry"
                at+=16+length
    return verify


def stop_private_pulse(pulse,path):
    # Bind the verified socket peer to the Popen child through a pidfd.
    # Never search by executable name, use a system service or signal a bare PID.
    import signal
    import socket
    import struct
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and
            os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.getenv("GITHUB_ACTIONS")=="true"):
        raise RuntimeError("Private GitHub-hosted Linux runner required")
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-audio-")
    assert path==home/"pulse/native" and path.resolve(strict=True)==path and path.is_socket()
    assert os.environ["PULSE_SERVER"]=="unix:"+str(path) and path.stat().st_uid==os.geteuid()
    assert pulse.poll() is None and pulse.pid>1 and pulse.args[0]=="pulseaudio"
    assert "--daemonize=no" in pulse.args and "module-native-protocol-unix socket="+str(path) in pulse.args
    handle=os.pidfd_open(pulse.pid)
    try:
        proc=Path("/proc")/str(pulse.pid)
        assert (proc/"exe").samefile("/usr/bin/pulseaudio")
        assert f"PPid:\t{os.getpid()}" in (proc/"status").read_text().splitlines()
        with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as peer:
            peer.settimeout(2)
            peer.connect(str(path))
            pid,uid,_=struct.unpack("3i",peer.getsockopt(socket.SOL_SOCKET,socket.SO_PEERCRED,12))
            assert pid==pulse.pid and uid==os.geteuid() and pulse.poll() is None
            signal.pidfd_send_signal(handle,signal.SIGTERM)
        pulse.wait(timeout=5)
        assert not path.exists(),"private server did not remove its socket"
        return pid
    finally:
        os.close(handle)


def seat(stack,out,loss,x11,output,manual,quick):
    default_stream=os.getenv("FLYPIN_DEFAULT_STREAM_LOSS")=="1"
    follow=os.getenv("FLYPIN_DEFAULT_MONITOR")=="1"
    muted_retake=sys.argv[-1] in ("retake-muted","x11-retake-muted")
    quick_paused=sys.argv[-1]=="quick-paused-loss"
    mute_reconnect=sys.argv[-1] in ("mute-reconnect","x11-mute-reconnect")
    startup_export=sys.argv[-1] in ("x11-startup-export","weston-startup-export")
    late_output=os.getenv("FLYPIN_LATE_DEVICE")=="output"
    switch_mic=os.getenv("FLYPIN_LATE_DEVICE")=="switch-mic"
    no_pcm=switch_mic or os.getenv("FLYPIN_LATE_DEVICE")=="no-pcm"
    default_mic=no_pcm or os.getenv("FLYPIN_LATE_DEVICE")=="default-mic"
    late_mic=default_mic or os.getenv("FLYPIN_LATE_DEVICE") in ("mic","camera-mic")
    late=late_output or late_mic
    if late:
        assert startup_export and not sys.flags.optimize
    startup_retry=startup_export or sys.argv[-1] in ("x11-startup-retry","weston-startup-retry")
    mixed=quick or muted_retake or startup_retry
    retake_default=os.getenv("FLYPIN_RETAKE_DEFAULT")=="1"
    modal_loss=os.getenv("FLYPIN_MODAL_DEFAULT")=="1"
    assert not modal_loss or (follow and not quick and not retake_default)
    assert not retake_default or (follow and not quick)
    assert not follow or default_stream
    if default_stream:
        assert loss and not (x11 or output or manual) and sys.argv[-1] in ("loss","quick-mix-loss")
    output=output or follow
    expected_sink="tone800"
    default_source="tone800.monitor" if output else "flypin_default"
    selected_source="tone1200.monitor" if output else "flypin_selected"
    kind="output monitor" if output else "microphone"
    platform="X11" if x11 else "Wayland"
    stop_only=x11 and output
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-audio-") and Path.cwd()==home/"FlyPin"
    socket=home/"pulse/native"
    assert os.environ["PULSE_SERVER"]=="unix:"+str(socket) and not socket.exists()
    if x11:
        display=os.environ["DISPLAY"]
        auth=os.environ["XAUTHORITY"]
        assert "WAYLAND_DISPLAY" not in os.environ and display.startswith(":") and display[1:].isdecimal()
        assert Path(auth)==home/"x11.auth" and Path(auth).is_file() and os.environ["XDG_SESSION_TYPE"]=="x11"
        server=Path("/proc")/str(int(Path("/tmp/.X"+display[1:]+"-lock").read_text()))
        args=(server/"cmdline").read_text().split("\0")
        pairs=list(zip(args,args[1:]))
        assert (server/"comm").read_text().strip()=="Xvfb" and display in args
        assert ("-auth",auth) in pairs and ("-nolisten","tcp") in pairs
    else:
        assert "DISPLAY" not in os.environ and os.environ["WAYLAND_DISPLAY"]=="flypin-audio"
        assert not (home/"flypin-audio").exists()

    def launch(name,*cmd):
        log=stack.enter_context((out/(name+".log")).open("wb"))
        p=sp.Popen(cmd,stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT)
        def stop():
            if p.poll() is None:
                p.terminate()
                try:
                    p.wait(timeout=3)
                except sp.TimeoutExpired:
                    p.kill()
                    p.wait()
        stack.callback(stop)
        return p

    desktop=launch("openbox","openbox","--sm-disable") if x11 else launch(
        "weston","weston","--backend=headless-backend.so","--socket=flypin-audio",
        "--width=1600","--height=1000","--idle-time=0")
    startup=["-L","module-null-sink sink_name=tone800 rate=48000 sink_properties=device.description=FlyPin-M800"] if output else [
        "-L","module-null-sink sink_name=tone800 rate=48000","-L","module-null-sink sink_name=tone1200 rate=48000"]
    if mixed and not follow and not late_output:
        startup.extend(["-L","module-null-sink sink_name=tone1600 rate=48000 sink_properties=device.description=FlyPin-S1600"])
    pulse=launch("pulse","pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",*startup,
                 "-L","module-native-protocol-unix socket="+str(socket))
    players=[desktop,pulse]
    app=None

    def wait(test,label,seconds=12):
        end=time.monotonic()+seconds
        while not test():
            assert time.monotonic()<end and all(p.poll() is None for p in players) and (
                app is None or app.poll() is None),label
            time.sleep(.05)

    wait(lambda:socket.is_socket() and (x11 or (home/"flypin-audio").is_socket()),"private Pulse/"+platform)

    def ctl(*cmd):
        return sp.check_output(["pactl",*cmd],text=True,timeout=4).strip()

    def remap(hz,source,label):
        index=ctl("load-module","module-remap-source",f"master=tone{hz}.monitor","source_name="+source,
                  "source_properties=device.description="+label)
        assert index.isdecimal(),index
        return index

    def sources():
        if not follow:
            assert ctl("get-default-source")==default_source,"unexpected default input change"
        if output or mixed:
            assert ctl("get-default-sink")==expected_sink,"unexpected default playback change"
        if output:
            monitors=json.loads(ctl("-f","json","list","sources"))
            sinks={s["name"]+".monitor":s for s in json.loads(ctl("-f","json","list","sinks"))}
            assert set(sinks)=={s["name"] for s in monitors},"unmatched playback monitors"
            return {s["name"]:(s["index"],sinks[s["name"]]["description"],sinks[s["name"]]["index"])
                    for s in monitors}
        return {s["name"]:(s["index"],s["description"]) for s in json.loads(ctl("-f","json","list","sources"))
                if not s["name"].endswith(".monitor")}

    def routes():
        if default_stream:
            return [item["source"] for item in recorder_streams()]
        return [s["source"] for s in json.loads(ctl("-f","json","list","source-outputs"))
                if s["properties"].get("media.name","").startswith("flypin-")]

    def recorder_streams():
        # Require the exact private app -> worker -> capture reader lineage.
        # The witness shares the target source, never the capture stream ID.
        assert app.poll() is None and witness.poll() is None
        rows=[row for row in json.loads(ctl("-f","json","list","source-outputs"))
              if row["source"] in {v[0] for v in initial.values()}]
        def pid(row): return int(row["properties"]["application.process.id"])
        def parent(proc):
            return int(next(s.split()[1] for s in (proc/"status").read_text().splitlines() if s.startswith("PPid:")))
        observer,=[row for row in rows if pid(row)==witness.pid]
        assert observer["source"]==initial[witness_source][0]
        take=[row for row in rows if pid(row)!=witness.pid]
        for row in take:
            process=Path("/proc")/str(pid(row))
            worker=Path("/proc")/str(parent(process))
            assert (process/"exe").samefile("env/bin/ffmpeg" if follow else "/usr/bin/pacat")
            assert (worker/"exe").samefile("env/recorder/FlyPin.Recording")
            assert parent(worker)==app.pid and row["index"]!=observer["index"]
            args=(process/"cmdline").read_bytes().decode().split(chr(0))
            if follow:
                # Exclude the video encoder and require the exact Pulse stream.
                name=row["properties"]["media.name"]
                assert name.startswith("flypin-") and args[args.index("-stream_name")+1]==name
                assert args[args.index("-f")+1]=="pulse" and args[args.index("-i")+1] in initial
                assert args[-2]=="pipe:1"
            else:
                assert "--device="+default_source in args
                assert row["source"]==initial[default_source][0]
        return take

    def cut_default_stream():
        import socket as unix
        import struct
        def check_peer(peer,path):
            assert pulse.poll() is None and path.is_socket() and path.resolve(strict=True)==path
            peer.settimeout(3)
            peer.connect(str(path))
            pid,uid,_=struct.unpack("3i",peer.getsockopt(unix.SOL_SOCKET,unix.SO_PEERCRED,12))
            assert pid==pulse.pid and uid==os.geteuid()
        with unix.socket(unix.AF_UNIX,unix.SOCK_STREAM) as peer:
            check_peer(peer,socket)
            target,=recorder_streams()
            index=target["index"]
            assert type(index) is int and index>=0 and [target["source"]]==active
            if "kill-source-output" in ctl("--help"):
                ctl("kill-source-output",str(index))
            else:
                # Pulse 16 has no pactl kill-source-output. Close only this
                # worker's audio reader, pinned across the lineage recheck.
                import signal
                pid=int(target["properties"]["application.process.id"])
                assert pid>1 and pid!=witness.pid
                fd=os.pidfd_open(pid)
                try:
                    current,=recorder_streams()
                    assert current["index"]==index and int(current["properties"]["application.process.id"])==pid
                    signal.pidfd_send_signal(fd,signal.SIGTERM)
                    print("stopped isolated audio reader",pid,index)
                finally:
                    os.close(fd)
        return index

    def endpoint(label):
        if not output:
            return remap(1200,selected_source,label)
        index=ctl("load-module","module-null-sink","sink_name=tone1200","rate=48000",
                  "sink_properties=device.description="+label)
        assert index.isdecimal(),index
        return index

    def playback():
        return sorted(s["sink"] for s in json.loads(ctl("-f","json","list","sink-inputs")))

    def play(hz,suffix=""):
        return launch(str(hz)+suffix,"pacat","--playback","--raw","--format=s16le","--channels=1","--rate=48000",
                      "--latency-msec=70",f"--device=tone{hz}",home/f"{hz}.raw")

    def add_selected_output():
        module=ctl("load-module","module-null-sink","sink_name=tone1600","rate=48000",
                   "sink_properties=device.description=FlyPin-S1600")
        assert module.isdecimal(),module
        return module

    if late_output:
        selected_output=add_selected_output()
    if output or mixed:
        ctl("set-default-sink","tone800")
    if not output:
        default_module=remap(800,default_source,"FlyPin-M800")
    selected=endpoint("FlyPin-Z1200")
    ctl("set-default-source",default_source)
    initial=sources()
    assert set(initial)=={default_source,selected_source} and initial[selected_source][1]=="FlyPin-Z1200",initial
    active=[initial[default_source if default_stream else selected_source][0]]
    if follow:
        sinks=sorted(row[2] for row in initial.values())
    elif mixed:
        monitor,=[s["index"] for s in json.loads(ctl("-f","json","list","sources")) if s["name"]=="tone1600.monitor"]
        if not default_stream: active.append(monitor)
        sinks=sorted(s["index"] for s in json.loads(ctl("-f","json","list","sinks")))
        assert len(sinks)==3
    def start_players():
        for hz in ((800,1200,1600) if mixed and not follow else (800,1200)):
            wave=array.array("h",(round(8400*math.sin(math.tau*hz*n/48000)) for n in range(48000//hz)))
            raw=home/f"{hz}.raw"
            raw.write_bytes(wave.tobytes()*hz*60)
            players.append(play(hz))
        time.sleep(.7)

    if startup_retry:
        assert not default_stream and not output and x11==sys.argv[-1].startswith("x11-")
        app=launch("app","./FlyPin.Save",sys.argv[-1])
        wait(Path("selected").is_file,"first worker READY" if late else "first dialog closed after successful device checks",18)
        def empty(ready=False):
            # READY owns an empty ClipStore, unlike pre-launch device loss.
            assert not routes() and len(list(Path.cwd().rglob(".FlyPin-*")))==int(ready)
            assert not list(Path.cwd().rglob("*.mkv")) and not list(Path.cwd().rglob("*.mp4"))
        empty(late)
        assert sources()==initial
        if late_output:
            def pulse_ids(kind):
                return {s["name"]:s["index"] for s in json.loads(ctl("-f","json","list",kind))}
            old_sinks=pulse_ids("sinks")
            old_output=old_sinks.pop("tone1600")
            ctl("unload-module",selected_output)
            wait(lambda:pulse_ids("sinks")==old_sinks and "tone1600.monitor" not in pulse_ids("sources"),
                 "remove only the named playback device after READY")
            assert sources()==initial
        elif default_mic:
            # With no physical input left Pulse chooses a monitor. The worker
            # must reject this as a microphone rather than duplicate playback.
            ctl("unload-module",selected)
            ctl("unload-module",default_module)
            def only_monitors():
                endpoints={s["name"]:s["index"] for s in json.loads(ctl("-f","json","list","sources"))}
                return (set(endpoints)=={"tone800.monitor","tone1200.monitor","tone1600.monitor"} and
                        endpoints["tone1600.monitor"]==monitor and ctl("get-default-source") in endpoints and
                        ctl("get-default-sink")==expected_sink)
            wait(only_monitors,"remove both microphone inputs after READY")
            if no_pcm:
                # A source exists and accepts a real pacat connection, but
                # no writer opens this private FIFO. No PCM can reach the worker.
                assert x11 or switch_mic
                fifo=home/"empty-input"
                pipe_module=ctl("load-module","module-pipe-source","source_name=empty_input",
                                "file="+str(fifo),"format=s16le","rate=48000","channels=2")
                assert fifo.is_fifo()
                ctl("set-default-source","empty_input")
                assert ctl("get-default-source")=="empty_input"
                pipe_id,=[s["index"] for s in json.loads(ctl("-f","json","list","sources"))
                          if s["name"]=="empty_input"]
        else:
            ctl("unload-module",selected)
            wait(lambda:sources()=={default_source:initial[default_source]},"remove only the named mic")
        Path("removed").touch()
        if no_pcm:
            def connected():
                for stream in json.loads(ctl("-f","json","list","source-outputs")):
                    if stream["source"]!=pipe_id: continue
                    proc=Path("/proc")/stream["properties"]["application.process.id"]
                    if (proc/"exe").samefile("/usr/bin/pacat"):
                        return True
                return False
            wait(connected,"live pacat connected to empty source",9)
            assert not list(Path.cwd().rglob("*.mkv"))
        reason="NO_MONITOR" if late_output else "NO_MICROPHONE" if late_mic else "NO_AUDIO_DEVICE"
        wait(Path("rejected").is_file,reason+" and second dialog",18)
        empty()
        reply=Path("worker.txt").read_text().strip()
        wanted_mic="default" if default_mic else "flypin_selected"
        assert f"reply={reason} exit=3 output=tone1600 mic={wanted_mic}" in reply
        if late_output:
            assert sources()==initial and pulse_ids("sinks")==old_sinks
            add_selected_output()
            wait(lambda:"tone1600.monitor" in pulse_ids("sources"),"restore playback before mic-only Start")
            new_sinks=pulse_ids("sinks")
            assert {k:v for k,v in new_sinks.items() if k!="tone1600"}==old_sinks
            assert new_sinks["tone1600"]!=old_output and pulse_ids("sources")["tone1600.monitor"]!=monitor
            sinks=sorted(new_sinks.values())
            restored=sources()
            assert restored==initial
        elif default_mic:
            if no_pcm:
                assert ctl("get-default-source")=="empty_input"
                ctl("unload-module",pipe_module)
                wait(only_monitors,"unload stalled microphone")
            assert only_monitors()
            retry_notice=Path("retry-notice.txt").read_text()
            assert "麦克风打开失败" in retry_notice and "权限" not in retry_notice,retry_notice
            remap(800,default_source,"FlyPin-M800")
            endpoint("FlyPin-A1200")
            ctl("set-default-source",default_source)
            restored=sources()
            assert set(restored)==set(initial) and all(restored[name][0]!=initial[name][0] for name in initial)
        else:
            assert sources()=={default_source:initial[default_source]}
            endpoint("FlyPin-A1200")
            restored=sources()
            assert restored[default_source]==initial[default_source] and restored[selected_source][1]=="FlyPin-A1200"
            assert restored[selected_source][0]!=initial[selected_source][0]
        if startup_export:
            start_players()
            assert playback()==sinks and not routes()
            Path("restored").touch()
            wait(Path("recording").is_file,"explicit Start in second dialog",18)
            if switch_mic:
                late=late_mic=False  # both routes must be live in the new take
            expected=[restored[selected_source][0]] if late_output else [monitor] if late_mic else sorted([restored[selected_source][0],monitor])
            wait(lambda:sorted(routes())==expected,"named mic only" if late_output else "system only" if late_mic else "reconnected mic and named system playback")
            deadline=time.monotonic()+1.8
            while time.monotonic()<deadline:
                assert sorted(routes())==expected and playback()==sinks and app.poll() is None
                time.sleep(.1)
            root=Path("env/temp")
            assert len(list(root.glob(".FlyPin-*/pending-*.part.mkv")))==1
            Path("stop-ready").touch()
            wait(Path("editing").is_file,"Stop and edit with one recovered recording",18)
            assert not routes() and sources()==restored and not Path("named.mp4").exists()
            clip,=root.glob(".FlyPin-*/clip-*.mkv")
            frames=int(Path("segments.txt").read_text())
            assert frames==int(clip.stem.split("-")[2])
            def verify_mix(movie):
                count,pcm=decode_samples(movie)
                assert count==frames
                peak=check_colors(movie,count,count)
                amplitudes=levels(pcm,count,(800,1200,1600))
                if late:
                    # Include the first and last samples in the leakage checks.
                    leakage=[max(bands(pcm,hz)) for hz in (800,1600 if late_output else 1200)]
                    assert amplitudes[1 if late_output else 2][0]>1000 and max(leakage)<300,(amplitudes,leakage)
                    return count,len(pcm),peak,amplitudes,leakage
                assert amplitudes[0][1]<300 and min(amplitudes[1][0],amplitudes[2][0])>1000,amplitudes
                return count,len(pcm),peak,amplitudes
            raw_report=verify_mix(shutil.copy2(clip,out/clip.name))
            Path("verified").touch()
            assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
            assert not routes() and not list(Path.cwd().rglob(".FlyPin-*")) and sources()==restored
            assert all(p.poll() is None for p in players)
            mp4_report=verify_mix(shutil.copy2("named.mp4",out/"named.mp4"))
            source="Xvfb x11grab" if x11 else "Weston synthetic shared frames"
            event=(f"Removed output after READY, disabled system sound, restored tone1600 sink "
                   f"{old_output} to {new_sinks['tone1600']}, mic only, 800/1600 Hz leakage peaks appended"
                   if late_output else "Removed mic after READY, disabled mic, restored mic, system only, 800/1200 Hz leakage peaks appended"
                   if late_mic else "Restored mic at index 2 to 1")
            if os.getenv("FLYPIN_LATE_DEVICE")=="camera-mic":
                event+="; missing camera warning present before reselect, absent after disabling camera"
            if default_mic:
                event=f"Removed both mics after READY, monitor-only default rejected. {retry_notice}. Restored both inputs after disabling mic, 1600 Hz only, 800/1200 Hz leakage peaks appended"
            if no_pcm:
                event=f"Default FIFO mic present, pacat connected but no PCM. {retry_notice}. No clip before retry; 1600 Hz only after disabling mic"
            if switch_mic:
                event=f"Stalled default FIFO rejected. {retry_notice}. Named microphone selected after refresh, mixed 1200 and 1600 Hz, excluded default 800 Hz"
            text=(f"{source}, private Pulse, routed UI. {reply}. {event}, "
                  f"explicit Start, sources {expected}, Stop and edit, export, cleanup. "
                  f"320x128 12fps, 48 kHz. Frames, samples, all-blue pixel peak, 800/1200/1600 Hz ranges: "
                  f"MKV {raw_report}, MP4 {mp4_report}.")
            (out/"result.txt").write_text(text+"\n")
            print(f"::notice title={platform} F09-07 startup export::"+text)
            return
        Path("restored").touch()
        assert app.wait(timeout=18)==0 and Path("step.txt").read_text()=="done"
        empty()
        assert sources()==restored
        text=(f"{platform} private Pulse. Removed flypin_selected after first confirmation, before worker launch. {reply}. "
              "Second dialog blocked Start and retained both IDs. Restored renamed mic at index 2 to 1, "
              "refreshed and cancelled. No recording session, MKV or MP4 left.")
        (out/"result.txt").write_text(text+"\n")
        print(f"::notice title={platform} F09-07 startup retry::"+text)
        return
    start_players()
    app=launch("app","./FlyPin.Save",*([sys.argv[-1]] if loss else []))
    wait(Path("selected").is_file,"select named "+kind,18)
    if loss:
        # Keep the independent default input live throughout the unplug.
        guard=home/"default.raw"
        witness_source=selected_source if follow else default_source
        witness=launch("default","pacat","--record","--raw","--format=s16le","--channels=1","--rate=48000",
                       "--latency-msec=50","--device="+witness_source,guard)
        time.sleep(1.6)
        assert witness.poll() is None and sorted(routes())==sorted(active),("initial stream or default witness",routes(),active)
        assert guard.stat().st_size>=48000,"inaudible default route before unplug"
        root=Path.cwd() if quick else Path("env/temp")
        assert len(list(root.glob(".FlyPin-*/pending-*.part.mkv")))==1,"no active clip"
        if quick:
            assert playback()==sinks and not Path("named.mp4").exists()
            witness_before=guard.stat().st_size//2
    else:
        assert not routes(),"premature capture"
    if muted_retake:
        assert playback()==sinks and not Path("named.mp4").exists()
        Path("request-pause").touch()
        wait(Path("manual-paused").is_file,"paused and muted")
        original,=root.glob(".FlyPin-*/"+Path("manual-paused").read_text())
        def verify(path,cut=None):
            n,pcm=decode_samples(path)
            peak=check_colors(path,n,n if cut is None else 0)
            if cut is None:
                normal=levels(pcm,n,(800,1200,1600))
                assert normal[0][1]<300 and min(normal[1][0],normal[2][0])>1000,normal
                return n,peak,normal
            assert n==sum(segments)
            muted=pcm[:4000*cut]
            unmuted=pcm[4000*cut:]
            # Check the very first output samples too. Interior-frame probes
            # alone would miss a short leak before the new worker received mute.
            mic=max(bands(muted,1200))
            playback=min(bands(muted,1600))
            after=levels(unmuted,n-cut,(1200,1600))
            assert mic<300 and playback>1000 and min(pair[0] for pair in after)>1000,(mic,playback,after)
            assert max(bands(pcm,800))<300,"default route mixed in"
            return n,peak,mic,playback,after
        before=verify(shutil.copy2(original,out/"before.mkv"))
        assert not routes()
        Path("request-retake").touch()
        wait(Path("editing").is_file,"retake then explicitly unmute and resume",22)
        assert not original.exists() and not routes() and playback()==sinks and sources()==initial
        a,b=sorted(root.glob(".FlyPin-*/clip-*.mkv"))
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        assert segments==tuple(int(p.stem.split("-")[2]) for p in (a,b)) and min(segments)>=14
        for p in (a,b): shutil.copy2(p,out/p.name)
        n,silenced=decode_samples(a)
        assert n==segments[0] and check_colors(a,n,0)<=12
        muted_peak=max(bands(silenced,1200))
        assert muted_peak<300 and min(bands(silenced,1600))>1000,muted_peak
        n,restored=decode_samples(b)
        assert n==segments[1] and check_colors(b,n,0)<=12
        assert min(pair[0] for pair in levels(restored,n,(1200,1600)))>1000
        Path("verified").touch()
        assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
        assert not list(root.glob(".FlyPin-*")) and all(p.poll() is None for p in players)
        result=verify(shutil.copy2("named.mp4",out/"named.mp4"),segments[0])
        seat_name="Xvfb x11grab 320x128" if x11 else "Weston synthetic frames"
        text=(f"{seat_name} routed UI, private Pulse. Blue before {before}, green replacement {segments}, "
              f"muted MKV 1200Hz peak {muted_peak}, MP4 frames/color peak/muted mic peak/system min/"
              f"explicit unmute 1200/1600 Hz {result}.")
        (out/"result.txt").write_text(text+"\n")
        print(f"::notice title={platform} F09-15 muted retake::"+text)
        return
    def export_original(clip,digest,stamp):
        import hashlib
        unchanged=watch_sealed(stack,clip)
        Path("stop-original").touch()
        wait(Path("editing").is_file,"original in editor",15)
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        assert segments==(int(clip.stem.split("-")[2]),),segments
        def verify_original(path):
            n,pcm=decode_samples(path)
            assert n==segments[0]
            peak=check_colors(path,n,n)
            observed=levels(pcm,n)
            assert observed[0][0]>1000 and observed[1][1]<300,observed
            return n,peak,observed
        original=verify_original(shutil.copy2(clip,out/clip.name))
        assert clip.stat().st_mtime_ns==stamp and hashlib.sha256(clip.read_bytes()).hexdigest()==digest
        unchanged()
        assert witness.poll() is None and not routes() and not Path("named.mp4").exists()
        Path("verified").touch()
        assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
        assert not list(root.glob(".FlyPin-*")) and all(p.poll() is None for p in players)
        report=verify_original(shutil.copy2("named.mp4",out/"named.mp4"))
        return original,report
    if modal_loss:
        import hashlib
        pending,=root.glob(".FlyPin-*/pending-*.part.mkv")
        Path("request-exit").touch()
        wait(Path("exit-visible").is_file,"live exit recording prompt")
        time.sleep(.4)
        assert pending.is_file() and not list(root.glob(".FlyPin-*/clip-*.mkv"))
        assert sources()==initial and playback()==sinks and routes()==active
        index=cut_default_stream()
        mark=time.monotonic()
        Path("removed").touch()
        wait(lambda:Path("paused").is_file() and Path("paused").stat().st_size>0,"dismiss exit prompt and pause")
        elapsed=round((time.monotonic()-mark)*1000)
        clip,=root.glob(".FlyPin-*/clip-*.mkv")
        assert clip.parent==pending.parent and clip.name==Path("paused").read_text()
        assert not routes() and sources()==initial and playback()==sinks
        assert list(clip.parent.glob("*.mkv"))==[clip] and not Path("named.mp4").exists()
        digest=hashlib.sha256(clip.read_bytes()).hexdigest()
        original,report=export_original(clip,digest,clip.stat().st_mtime_ns)
        text=(f"Exit recording unanswered, default monitor stream {index} lost. Prompt auto-dismissed and "
              f"recording paused in {elapsed} ms, SHA256 {digest} and mtime unchanged. Original {original}, export {report}.")
        (out/"result.txt").write_text(text)
        print("::notice title=Weston F09-15 exit prompt audio loss::"+text)
        return
    if retake_default:
        import hashlib
        ready=home/"retake-audio-ready"
        assert not ready.exists()
        Path("request-pause").touch()
        wait(lambda:Path("manual-paused").is_file() and Path("manual-paused").stat().st_size>0,"original pause")
        clip,=root.glob(".FlyPin-*/clip-*.mkv")
        assert clip.name==Path("manual-paused").read_text() and not routes() and sources()==initial
        digest=hashlib.sha256(clip.read_bytes()).hexdigest()
        stamp=clip.stat().st_mtime_ns
        Path("request-retake").touch()
        wait(ready.is_file,"new take first encoded frame")
        candidate,=[p for p in root.glob(".FlyPin-*") if p!=clip.parent]
        pending,=candidate.glob("pending-*.part.mkv")
        assert pending.is_file() and routes()==active and sources()==initial
        index=cut_default_stream()
        wait(lambda:not routes() or index not in [r["index"] for r in recorder_streams()],"candidate audio stopped",2)
        age=(time.time_ns()-ready.stat().st_mtime_ns)/1_000_000
        assert 0<=age<3000,("missed replacement window",age)
        Path("removed").touch()
        wait(lambda:Path("paused").is_file() and Path("paused").stat().st_size>0,"retry and Stop on original controller")
        assert not candidate.exists() and list(root.glob(".FlyPin-*"))==[clip.parent]
        assert not routes() and sources()==initial and playback()==sinks
        assert list(clip.parent.glob("*.mkv"))==[clip] and Path("paused").read_text()==clip.name
        original,report=export_original(clip,digest,stamp)
        text=(f"Default monitor stream {index} lost {age:.1f} ms after replacement first frame before RECORDING. "
              f"Original SHA256 {digest} and mtime unchanged, candidate removed, retry and edit available. "
              f"Original {original}, export {report}.")
        (out/"result.txt").write_text(text)
        print("::notice title=Weston F09-15 default monitor retake::"+text)
        return
    if default_stream:
        if follow:
            original,=recorder_streams()
            assert playback()==sinks and sources()==initial
            pending,=root.glob(".FlyPin-*/pending-*.part.mkv")
            expected_sink="tone1200"
            # Only the two test players are pinned. Pulse can move playback
            # clients too when the server default changes. Never touch the
            # recorder's source-output or its independent witness here.
            def players_by_pid():
                return {int(item["properties"]["application.process.id"]):item
                        for item in json.loads(ctl("-f","json","list","sink-inputs"))}
            before=players_by_pid()
            assert set(before)=={p.pid for p in players[-2:]}
            ctl("set-default-sink",expected_sink)
            after=players_by_pid()
            print("playback at switch",playback(),"expected",sinks,flush=True)
            for child in players[-2:]:
                old=before[child.pid]
                now=after[child.pid]
                assert child.poll() is None and now["index"]==old["index"]
                if now["sink"]!=old["sink"]:
                    ctl("move-sink-input",str(now["index"]),str(old["sink"]))
            assert playback()==sinks,(playback(),sinks)
            active=[initial[selected_source][0]]
            wait(lambda:routes()==active,"default monitor migration",4)
            time.sleep(2.4)
            moved,=recorder_streams()
            assert moved["index"]==original["index"] and moved["source"]==active[0]
            for key in ("application.process.id","media.name"):
                assert moved["properties"][key]==original["properties"][key]
            assert sources()==initial and playback()==sinks and pending.is_file(),(
                sources(),initial,playback(),sinks,pending.is_file())
            assert not list(root.glob(".FlyPin-*/clip-*.mkv")) and not Path("named.mp4").exists()
            print("same monitor stream",moved["index"],"migrated",original["source"],"to",moved["source"])
            Path("migrated").touch()
            wait(Path("migration-confirmed").is_file,"recording uninterrupted after output change")
        size=guard.stat().st_size
        index=cut_default_stream()
        mark=time.monotonic()
        Path("removed").touch()
        wait(Path("quick-ready" if quick else "paused").is_file,"auto-save" if quick else "automatic pause")
        elapsed=round((time.monotonic()-mark)*1000)
        assert sources()==initial and not routes() and witness.poll() is None
        if not quick:
            clip,=root.glob(".FlyPin-*/clip-*.mkv")
            assert clip.name==Path("paused").read_text() and not Path("named.mp4").exists()
            unchanged=watch_sealed(stack,clip)
            Path("restored").touch()
            wait(Path("retry-ready").is_file,"paused with default source still live")
            for _ in range(8):
                assert not routes() and sources()==initial,"unrequested retry"
                time.sleep(.08)
            unchanged()
            Path("retry-now").touch()
            wait(Path("recording").is_file,"explicit resume")
            current,=recorder_streams()
            assert current["index"]!=index and routes()==active
        time.sleep(1.65)
        assert sources()==initial and routes()==([] if quick else active)
        control=array.array("h",guard.read_bytes()[size:])
        assert len(control)>48000
        strength=levels(control,len(control)//4000,(1200,800) if follow else (800,1200))
        assert strength[0][0]>=1000 and strength[1][1]<300,("witness interrupted",strength)
        Path("verified").touch()
        assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
        assert witness.poll() is None and sources()==initial and all(p.poll() is None for p in players)
        movie=shutil.copy2("named.mp4",out/"named.mp4")
        segments=[int(s) for s in Path("segments.txt").read_text().split()]
        frames,samples=decode_samples(movie)
        assert len(segments)==(1 if quick else 2) and min(segments)>=12 and sum(segments)==frames
        peak=check_colors(movie,frames,segments[0])
        action="auto-save, one notice" if quick else "paused, retained original, explicit Continue and edit"
        if follow:
            # 75 ms windows in both steady portions of the original take,
            # clear of the switch and the final audio loss. Subsequent
            # playback must never include the old sink, which stays audible.
            assert segments[0]>=36 and index==original["index"],(segments,index)
            left=levels(samples[:4000*12],12)
            start=4000*(segments[0]-22)
            moved=levels(samples[start:start+4000*12],12)
            right=None if quick else levels(samples[4000*(segments[0]+1):],segments[1]-1)
            wrong=max(bands(samples[start:],800))
            print("800/1200 Hz at start, moved, resumed",left,moved,right,"stale",wrong)
            assert left[0][0]>=1000 and left[1][1]<300 and moved[1][0]>=1000
            assert wrong<300 and (quick or right[1][0]>=1000)
            assert playback()==sinks
            report=(f"Same monitor stream {index} moved 800 to 1200 Hz, then disconnected, {action} in {elapsed} ms. "
                    f"Weston routed controls, synthetic frames {segments}, RGB peak {peak}, "
                    f"800/1200Hz start {left}, moved {moved}, resumed {right}, stale max {wrong}, witness {strength}.")
        else:
            left=levels(samples[:4000*12],12)[0]
            right=None if quick else levels(samples[4000*(segments[0]+1):],segments[1]-1)[0]
            wrong=max(bands(samples,1200))
            assert left[0]>=1000 and (quick or right[0]>=1000) and wrong<300,(left,right,wrong)
            report=(f"Default mic unchanged, killed private recorder stream {index}, {action} in {elapsed} ms. "
                    f"Weston routed controls, synthetic frames {segments}, RGB peak {peak}, 800Hz mic {left}/{right}, "
                    f"1200Hz max {wrong}, independent live witness {strength}.")
        (out/"result.txt").write_text(report)
        print("::notice title=Wayland F09-15 default "+("monitor" if follow else "microphone")+"::"+report)
        return
    if sys.argv[-1]=="retake-audio-race":
        import hashlib
        assert loss and x11 and not (output or manual or quick)
        ready=home/"retake-audio-ready"
        assert not ready.exists()
        Path("request-pause").touch()
        wait(lambda:Path("manual-paused").is_file() and Path("manual-paused").stat().st_size>0,"original pause")
        clip,=root.glob(".FlyPin-*/clip-*.mkv")
        assert clip.name==Path("manual-paused").read_text() and not routes() and sources()==initial
        digest=hashlib.sha256(clip.read_bytes()).hexdigest()
        stamp=clip.stat().st_mtime_ns
        Path("request-retake").touch()
        wait(ready.is_file,"replacement first encoded frame")
        candidate,=[p for p in root.glob(".FlyPin-*") if p!=clip.parent]
        pending,=candidate.glob("pending-*.part.mkv")
        assert pending.is_file() and routes()==active and sources()==initial
        assert clip.stat().st_mtime_ns==stamp and hashlib.sha256(clip.read_bytes()).hexdigest()==digest
        # The module ID came from this seat's own private remap-source call.
        assert pulse.poll() is None and socket.is_socket() and socket.resolve(strict=True)==socket
        ctl("unload-module",selected)
        wait(lambda:selected_source not in sources(),"detach named mic before RECORDING",2)
        age=(time.time_ns()-ready.stat().st_mtime_ns)/1_000_000
        assert 0<=age<3000,("missed replacement window",age)
        Path("removed").touch()
        wait(lambda:Path("paused").is_file() and Path("paused").stat().st_size>0,"retry and Stop on original controller")
        assert not candidate.exists() and list(root.glob(".FlyPin-*"))==[clip.parent]
        assert not routes() and sources()=={default_source:initial[default_source]}
        assert list(clip.parent.glob("*.mkv"))==[clip] and Path("paused").read_text()==clip.name
        unchanged=watch_sealed(stack,clip)
        Path("stop-original").touch()
        wait(Path("editing").is_file,"original in editor",15)
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        assert segments==(int(clip.stem.split("-")[2]),),segments
        reference=[]
        original=decode(shutil.copy2(clip,out/clip.name),segments,reference=reference)
        assert clip.stat().st_mtime_ns==stamp and hashlib.sha256(clip.read_bytes()).hexdigest()==digest
        unchanged()
        assert witness.poll() is None and not routes() and not Path("named.mp4").exists()
        samples=array.array("h",guard.read_bytes())
        control=levels(samples,len(samples)//4000)
        assert len(samples)>=48000 and control[0][1]>=1000 and control[1][1]<300,control
        Path("verified").touch()
        assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
        assert not list(root.glob(".FlyPin-*")) and not routes() and all(p.poll() is None for p in players)
        report=decode(shutil.copy2("named.mp4",out/"named.mp4"),segments,reference=reference)
        text=(f"X11 selected mic removed {age:.1f} ms after replacement initial frame before RECORDING. "
              f"Original SHA256 {digest} and mtime unchanged, candidate removed, same controls, retry enabled, "
              f"Stop and edit with mic absent. Default witness {control}. Original: {original}. Export: {report}.")
        (out/"result.txt").write_text(text+"\n")
        print("::notice title=X11 F09-15 retake microphone::"+text)
        return
    if sys.argv[-1]=="x11-pulse-stop":
        import hashlib
        assert loss and x11 and not (output or manual or quick)
        assert sources()==initial and routes()==active
        assert all(player.poll() is None for player in players)
        # The two playback writers and the independent witness also lose
        # their server. Only the private desktop and editor must stay alive.
        players[:]=[desktop]
        detached=time.monotonic()
        pid=stop_private_pulse(pulse,socket)
        Path("removed").touch()
        wait(lambda:Path("paused").is_file() and Path("paused").stat().st_size>0,"automatic pause after Pulse exit")
        elapsed=round((time.monotonic()-detached)*1000)
        clip,=root.glob(".FlyPin-*/clip-*.mkv")
        assert clip.name==Path("paused").read_text() and not list(root.glob(".FlyPin-*/*.part.mkv"))
        unchanged=watch_sealed(stack,clip)
        digest=hashlib.sha256(clip.read_bytes()).hexdigest()
        witness.wait(timeout=3)
        samples=array.array("h",guard.read_bytes())
        control=levels(samples,len(samples)//4000)
        assert len(samples)>=48000 and control[0][1]>=1000 and control[1][1]<300,control
        print(f"::notice title=F09-15 private Pulse::PID {pid} verified via parent and socket. "
              f"Auto-paused after {elapsed} ms, retained {clip.name}, default witness {control}")
        Path("retry-offline").touch()
        wait(lambda:Path("offline-rejected").is_file() and Path("offline-rejected").stat().st_size>0,
             "manual retry without server")
        assert Path("offline-rejected").read_text().lower()==digest and not socket.exists()
        unchanged()
        Path("stop-offline").touch()
        wait(Path("editing").is_file,"stop and edit with Pulse offline",15)
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        assert segments==(int(clip.stem.split("-")[2]),),segments
        reference=[]
        original=decode(clip,segments,reference=reference)
        unchanged()
        assert hashlib.sha256(clip.read_bytes()).hexdigest()==digest and not socket.exists()
        Path("verified").touch()
        assert app.wait(timeout=24)==0 and Path("step.txt").read_text()=="done"
        assert not socket.exists() and not list(root.glob(".FlyPin-*")) and desktop.poll() is None
        movie=shutil.copy2("named.mp4",out/"named.mp4")
        report=decode(movie,segments,reference=reference)
        text=(f"X11 private Pulse PID {pid} stopped, automatic pause {elapsed} ms. Named microphone, "
              f"offline Continue refused, same controller, no substitute clip, sealed SHA256 {digest}. "
              f"Stop and edit with service still offline. Original: {original}. Export: {report}.")
        (out/"result.txt").write_text(text+"\n")
        print("::notice title=X11 F09-15 service outage::"+text)
        return
    if manual or quick_paused:
        Path("request-pause").touch()
        wait(lambda:Path("manual-paused").is_file() and Path("manual-paused").stat().st_size>0,"user Pause before unplug")
        clip,=root.glob(".FlyPin-*/clip-*.mkv")
        assert clip.name==Path("manual-paused").read_text() and not list(clip.parent.glob("*.part.mkv"))
        assert not routes() and sources()==initial,"selected microphone not cleanly released on Pause"
        if manual: unchanged=watch_sealed(stack,clip)
        if quick_paused: assert not Path("named.mp4").exists()
        witness_before=guard.stat().st_size//2
    if output:
        assert playback()==sorted(s[2] for s in initial.values()),"incorrect playback routes"
        # Stop only the 1200 Hz writer before unplug, so the server cannot
        # move the writer onto the default sink and spoil the 800 Hz witness.
        writer=players.pop()
        assert writer.poll() is None
        writer.terminate()
        writer.wait(timeout=3)
        wait(lambda:playback()==[initial[default_source][2]],"release test writer",3)
        assert routes()==[initial[selected_source][0]],"monitor stopped before unplug"
        witness_before=guard.stat().st_size//2
    detached=time.monotonic()
    ctl("unload-module",selected)
    wait(lambda:selected_source not in sources(),"detach "+kind,4)
    Path("removed").touch()
    if loss:
        seen=[]
        def paused():
            if quick and Path("quick-ready").is_file():
                return True
            if Path("paused").is_file() and Path("paused").stat().st_size>0:
                return True
            path=routes()
            if not seen or seen[-1]!=path:
                seen.append(path)
            return False
        wait(paused,"automatic save and notice" if quick else "Continue refused after unplug" if manual else "automatic pause after "+kind+" loss")
        elapsed=round((time.monotonic()-detached)*1000)
        assert not routes() and witness.poll() is None,"audio stream did not release"
        if not quick:
            first=Path("paused").read_text()
            assert len(list(Path("env/temp").glob(".FlyPin-*/"+first)))==1,"missing retained first clip"
            assert not list(Path("env/temp").glob(".FlyPin-*/*.part.mkv")),"unsealed first clip"
        if manual:
            assert first==clip.name and not any(seen),("substitute route during retry",seen)
            unchanged()
    else:
        wait(Path("rejected").is_file,"reject missing mic")
        assert not routes() and not list(Path("env/temp").glob(".FlyPin-*")),"recorded with substitute"
    if output or manual or quick:
        time.sleep(.4)
        witness_absent=guard.stat().st_size//2
        assert witness_absent>=witness_before+12000,"default source stalled at removal"
        assert sources()=={default_source:initial[default_source]}
        if output:
            assert playback()==[initial[default_source][2]]
        assert not routes(),"unexpected recording while selected source absent"
    old=initial[selected_source][0]
    reference=[] if stop_only else None
    if quick:
        restored={default_source:initial[default_source]}
        assert playback()==sinks and all(i in active for route in seen for i in route),("unexpected reroute",seen)
        print(f"::notice title={platform} F09-15 quick save::Mic {old}, output {monitor}, default {initial[default_source][0]}, "
              f"after unplug {seen}. Automatic MP4 and recovery notice in {elapsed} ms, both capture routes closed.")
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        report=decode(Path("named.mp4"),segments,quick=True)
        print(f"::notice title={platform} F09-15 MP4 before confirmation::"+report)
    elif stop_only:
        clip,=Path("env/temp").glob(".FlyPin-*/"+first)
        unchanged=watch_sealed(stack,clip)
        restored={default_source:initial[default_source]}
        print(f"::notice title=X11 F09-15 unplug::Auto-paused with playback loss notice in {elapsed} ms, "
              f"Continue and Stop available, {first} sealed. Removed monitor {old}, "
              f"default index {initial[default_source][0]}, route samples after unplug {seen}.")
        Path("stop-without-output").touch()
        wait(Path("editing").is_file,"Stop and edit without reconnecting",15)
        assert sources()==restored and not routes()
        segments=tuple(map(int,Path("segments.txt").read_text().split()))
        assert segments==(int(clip.stem.split("-")[2]),),segments
        original=decode(clip,segments,reference=reference)
        print("::notice title=X11 F09-15 original in editor::"+original)
    else:
        assert endpoint("FlyPin-A1200")!=selected
        restored=sources()
        assert restored[default_source]==initial[default_source] and restored[selected_source][1]=="FlyPin-A1200"
        new=restored[selected_source][0]
        assert old!=new,(old,new)
        if output:
            assert initial[selected_source][2]!=restored[selected_source][2],"stale sink index"
            players.append(play(1200,"-reconnected"))
            wait(lambda:playback()==sorted(s[2] for s in restored.values()),"reconnect tone to same sink ID",4)
            time.sleep(.45)
            assert not routes(),"unrequested automatic resume"
            print(f"::notice title=Wayland F09-15 sinks::tone1200 sink index {initial[selected_source][2]} to "
                  f"{restored[selected_source][2]}, monitor {old} to {new}, default sink {initial[default_source][2]} "
                  f"monitor {initial[default_source][0]}, no capture before explicit resume.")
        if manual:
            print(f"::notice title=Wayland F09-15 paused::User Pause before unplug, then Continue rejected. "
                  f"Selected input unavailable, Continue and Stop still enabled. Retained {first}, "
                  f"route samples {seen}, same named endpoint {old} to {new}, default {initial[default_source][0]}.")
        elif loss:
            print(f"::notice title={platform} F09-15 unplug::Auto-paused with {kind} loss notice in {elapsed} ms, "
                  f"Continue and Stop available, {first} sealed. Named source {old} to {new}, "
                  f"default index {initial[default_source][0]}, route samples after unplug {seen}.")
        else:
            print(f"::notice title=Wayland F09-07 unplug::Two virtual mics. Start rejected with disconnect notice, "
                  f"same options, no recording. Same endpoint ID reloaded, Pulse index {old} to {new}.")
        Path("restored").touch()
        if manual or mute_reconnect:
            wait(Path("retry-ready").is_file,"same toolbar stays paused after reconnect")
            assert not routes() and sources()==restored,"unexpected automatic retry"
            if manual: unchanged()
            Path("retry-now").touch()
        wait(Path("recording").is_file,"explicit start and "+kind+" stream",18)
        assert routes()==[new],routes()

    # Prove the default route is independently audible during this take.
    # This separate witness can read only our private 800 Hz remap.
    if loss:
        time.sleep(1.6)
        assert witness.poll() is None
        witness.terminate()
        witness.wait(timeout=3)
        raw=guard.read_bytes()
    else:
        with sp.Popen(["pacat","--record","--raw","--format=s16le","--channels=1","--rate=48000",
                       "--latency-msec=50","--device=flypin_default"],stdout=sp.PIPE) as witness:
            try:
                witness.communicate(timeout=1.6)
                raise RuntimeError("default microphone stopped unexpectedly")
            except sp.TimeoutExpired:
                witness.terminate()
                raw=witness.communicate(timeout=3)[0]
    samples=array.array("h",raw)
    assert len(samples)>=24000,("default source samples",len(samples))
    control=levels(samples,len(samples)//4000)
    assert control[0][1]>=1000 and control[1][1]<300,("default route not distinct",control)
    if output or manual or quick:
        windows=[samples[witness_before-12000:witness_before],samples[witness_before:witness_absent],
                 samples[-16000:-4000]]
        evidence=[levels(block,len(block)//4000) for block in windows]
        assert all(primary[0]>=1000 and other[1]<300 for primary,other in evidence),("default playback interrupted",evidence)
        if output:
            assert playback()==sorted(s[2] for s in restored.values()),"playback moved"
        if quick:
            assert playback()==sinks and levels(samples,len(samples)//4000,(1600,))[0][1]<300
        print(f"::notice title={platform} F09-15 default {kind}::Before, absent, after 800/1200 Hz controls {evidence}")
    assert sources()==restored and routes()==([] if stop_only or quick else [new]),kind+" route changed"
    if stop_only:
        unchanged()
    Path("verified").touch()
    code=app.wait(timeout=24)
    if Path("named.mp4").is_file():
        movie=shutil.copy2("named.mp4",out/"named.mp4")
        if not quick:
            segments=tuple(map(int,Path("segments.txt").read_text().split())) if loss else None
            if mute_reconnect:
                before,after=segments
                frames,pcm=decode_samples(movie)
                assert frames==before+after and before>=14 and after>=30,segments
                peak=check_colors(movie,frames,before)
                left=levels(pcm[:4000*12],12)[1]
                muted=pcm[before*4000:(before+12)*4000]
                unmuted=levels(pcm[(frames-12)*4000:],12)[1]
                wrong=max(bands(pcm,800))
                quiet=max(bands(muted,1200))
                report=(f"{before}+{after} frames, RGB peak {peak}, named 1200 Hz before {left}, "
                        f"muted first resumed second peak {quiet}, explicit unmute {unmuted}, default peak {wrong}")
                assert min(left[0],unmuted[0])>=1000 and quiet<300 and wrong<300,report
            else:
                report=decode(movie,segments,manual,reference)
            print(f"::notice title={platform} "+("F09-15" if loss else "F09-07")+" MP4::"+report)
    else:
        raise AssertionError(("no MP4",code))
    assert code==0,("export and reopen",code)
    assert Path("step.txt").read_text()=="done" and not routes() and sources()==restored,kind+" not released"
    assert all(p.poll() is None for p in players)
    if quick:
        event="Manual Pause, mic removed, explicit Continue" if quick_paused else "Mic removed during recording"
        text=(f"Named mic and playback mixed. {event}. Auto-save before one notice in {elapsed} ms, "
              f"no editor or retry, hash unchanged on OK, default 800 Hz control {control[0]}, {report}. "
              f"Routed UI controls, private Pulse, {'X11 x11grab 320x128' if x11 else 'synthetic frames'} and private output path.")
    elif loss:
        assert all(index==old for route in seen for index in route),("stream moved after unplug",seen)
        frames="Xvfb 1600x1000 local x11grab, 320x128 actual crop" if x11 else "synthetic frames"
        event="Paused unplug, Continue rejected without creating any new MKV or session" if manual else "Live unplug"
        if mute_reconnect: event="Live unplug, automatic pause, mute, Continue rejected, offline unmute and mute"
        action="Stop and edit without reconnect, one sealed clip" if stop_only else "explicit Continue with same ID, two sealed clips"
        text=(f"{event}, same paused controller, first clip hash unchanged, {action}, "
              f"default 800 Hz control {control[0]}, {report}. "
              f"Routed UI controls, private virtual {kind} and {frames}.")
    else:
        text=(f"Real options on Weston, routed control events, Refresh restored ID at changed position 2 to 1, "
              f"explicit Start only, default 800 Hz control peak {control[0][1]}, {report}, "
              "next take defaults. Synthetic video and private virtual microphones.")
    (out/"result.txt").write_text(text+"\n")
    case="F09-15 quick" if quick else "F09-15 stop" if stop_only else "F09-15 reconnect" if loss else "F09-07 reconnect"
    print(f"::notice title={platform} {case}::"+text)


def supervise(binary,loss,x11):
    name={"x11-loss":"x11-audio-loss","loss":"audio-loss"}.get(sys.argv[-1],sys.argv[-1]) if loss else "audio-reconnect"
    isolated(binary,name,__file__,[sys.argv[-1]] if loss else [],x11)


def isolated(binary,name,script,args,x11=False):
    out=Path.cwd()/"artifacts/parity/wayland-input"/name
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-audio-",dir=os.environ["RUNNER_TEMP"]) as temp:
        app=Path(temp)/"FlyPin"
        if binary is None:
            app.mkdir()
        else:
            worker=binary.parent.parent/"FlyPin.Recording/release"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            shutil.copytree(worker,app/"env/recorder")
            (app/"env/bin").mkdir()
            shutil.copy2(shutil.which("ffmpeg"),app/"env/bin/ffmpeg")
        pulse=Path(temp)/"pulse"
        pulse.mkdir(mode=0o700)
        env={k:v for k,v in os.environ.items() if k not in ("DISPLAY","XAUTHORITY","SWAYSOCK") and not
             k.startswith(("PULSE_","DBUS_","XDG_","WAYLAND_","FLYPIN_","PIPEWIRE_"))}
        env.update(HOME=temp,TMPDIR=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",XDG_DATA_HOME=temp+"/data",
                   XDG_CACHE_HOME=temp+"/cache",XDG_SESSION_TYPE="wayland",WAYLAND_DISPLAY="flypin-audio",
                   PULSE_SERVER="unix:"+str(pulse/"native"),PULSE_RUNTIME_PATH=str(pulse),PULSE_STATE_PATH=str(pulse),
                   PULSE_COOKIE=str(pulse/"cookie"),LANG="C.UTF-8",NO_AT_BRIDGE="1",LIBGL_ALWAYS_SOFTWARE="1")
        if os.getenv("FLYPIN_LATE_DEVICE") in ("output","mic","camera-mic","default-mic","no-pcm","switch-mic"):
            assert args in (["x11-startup-export"],["weston-startup-export"]) and Path(script).resolve()==Path(__file__).resolve()
            env["FLYPIN_LATE_DEVICE"]=os.environ["FLYPIN_LATE_DEVICE"]
        if os.getenv("FLYPIN_DEFAULT_STREAM_LOSS")=="1":
            assert not x11 and args in (["loss"],["quick-mix-loss"]) and Path(script).resolve()==Path(__file__).resolve()
            env["FLYPIN_DEFAULT_STREAM_LOSS"]="1"
            if os.getenv("FLYPIN_DEFAULT_MONITOR")=="1":
                env["FLYPIN_DEFAULT_MONITOR"]="1"
                if os.getenv("FLYPIN_RETAKE_DEFAULT")=="1":
                    assert args==["loss"]
                    env["FLYPIN_RETAKE_DEFAULT"]="1"
                if os.getenv("FLYPIN_MODAL_DEFAULT")=="1":
                    assert args==["loss"] and "FLYPIN_RETAKE_DEFAULT" not in env
                    env["FLYPIN_MODAL_DEFAULT"]="1"
        command=["dbus-run-session","--",sys.executable,"-Bu",Path(script).resolve(),"--seat",out,*args]
        if x11:
            env.pop("WAYLAND_DISPLAY")
            env["XDG_SESSION_TYPE"]="x11"
            auth=Path(temp)/"x11.auth"
            auth.touch(mode=0o600,exist_ok=False)
            command=["xvfb-run","-a","-f",auth,"-s","-screen 0 1600x1000x24 -dpi 96 -nolisten tcp",*command]
        try:
            sp.run(command,
                   cwd=app,env=env,check=True,timeout=80)
        finally:
            for name in ("step.txt","failure.txt","segments.txt","worker.txt"):
                if (app/name).is_file():
                    shutil.copy2(app/name,out/name)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("GITHUB_ACTIONS")=="true"):
        sys.exit("Requires a disposable GitHub-hosted Linux runner")
    x11=sys.argv[-1] in ("x11-startup-export","x11-startup-retry","x11-mute-reconnect","x11-retake-muted","x11-loss","x11-output-stop","x11-quick-mix-loss","x11-pulse-stop","retake-audio-race")
    output=sys.argv[-1] in ("output-loss","x11-output-stop")
    manual=sys.argv[-1]=="paused-loss"
    quick=sys.argv[-1] in ("quick-paused-loss","quick-mix-loss","x11-quick-mix-loss")
    loss=x11 or output or manual or quick or sys.argv[-1] in ("loss","retake-muted","mute-reconnect","weston-startup-retry","weston-startup-export")
    try:
        if len(sys.argv)==2+int(loss):
            supervise(Path(sys.argv[1]).resolve(strict=True),loss,x11)
        else:
            assert len(sys.argv)==3+int(loss) and sys.argv[1]=="--seat"
            out=Path(sys.argv[2])
            with ExitStack() as stack:
                seat(stack,out,loss,x11,output,manual,quick)
    except Exception as error:
        detail=""
        if sys.argv[1]=="--seat":
            detail=" / ".join(p.read_text(errors="replace")[:360] for p in (
                Path("step.txt"),Path("failure.txt"),out/"app.log",out/"pulse.log",
                out/("openbox.log" if x11 else "weston.log")) if p.is_file())
        elif isinstance(error,sp.CalledProcessError):
            sys.exit(error.returncode)
        case="F09-15" if loss else "F09-07"
        platform="X11" if x11 else "Wayland"
        print(f"::error title={platform} {case}::{type(error).__name__} {error} {detail}".replace("\n"," / ")[:1050])
        raise

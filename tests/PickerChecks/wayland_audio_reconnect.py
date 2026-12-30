"""F09-07. A named microphone disappears before confirmation in private Weston.

Only the two private null sinks and remapped sources below are loaded. The
non-default source returns under a new index and label, with the same ID.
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


def levels(samples,frames):
    # Same central 75 ms windows and thresholds as record_pause_audio.py.
    peaks=[]
    for hz in (800,1200):
        wave=[cmath.exp(-1j*math.tau*hz*n/48000) for n in range(3600)]
        rows=[]
        for frame in range(1,frames-1):
            start=4000*frame+200
            data=samples[start:start+3600]
            assert len(data)==3600
            rows.append(round(abs(sum(a*b for a,b in zip(wave,data)))/1800))
        peaks.append((min(rows),max(rows)))
    return peaks


def decode(movie):
    streams=json.loads(sp.check_output(["ffprobe","-v","error","-show_streams","-of","json",movie],
                                       timeout=6))["streams"]
    assert len(streams)==2,"expected a single video and a single audio track"
    video,=[s for s in streams if s["codec_type"]=="video"]
    audio,=[s for s in streams if s["codec_type"]=="audio"]
    frames=int(video["nb_frames"])
    assert (video["width"],video["height"],video["avg_frame_rate"])==(320,128,"12/1")
    assert int(audio["sample_rate"])==48000 and frames>=14,frames
    pcm=sp.check_output(["ffmpeg","-v","error","-nostdin","-protocol_whitelist","file","-i",movie,
                         "-map","0:a:0","-ac","1","-ar","48000","-f","s16le","pipe:1"],timeout=8)
    samples=array.array("h",pcm)
    assert abs(len(samples)-4000*frames)<2400,(len(samples),frames)
    peaks=levels(samples,frames)
    report=f"{frames} frames, 48 kHz {len(samples)} samples, per-frame 800/1200 Hz min-max {peaks}"
    assert peaks[0][1]<300 and peaks[1][0]>=1000,report
    return report


def seat(stack,out):
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-audio-") and Path.cwd()==home/"FlyPin" and "DISPLAY" not in os.environ
    socket=home/"pulse/native"
    assert os.environ["PULSE_SERVER"]=="unix:"+str(socket) and not socket.exists()
    assert os.environ["WAYLAND_DISPLAY"]=="flypin-audio" and not (home/"flypin-audio").exists()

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

    weston=launch("weston","weston","--backend=headless-backend.so","--socket=flypin-audio",
                  "--width=1600","--height=1000","--idle-time=0")
    pulse=launch("pulse","pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",
                 "-L","module-null-sink sink_name=tone800 rate=48000",
                 "-L","module-null-sink sink_name=tone1200 rate=48000",
                 "-L","module-native-protocol-unix socket="+str(socket))
    players=[weston,pulse]
    app=None

    def wait(test,label,seconds=12):
        end=time.monotonic()+seconds
        while not test():
            assert time.monotonic()<end and all(p.poll() is None for p in players) and (
                app is None or app.poll() is None),label
            time.sleep(.05)

    wait(lambda:socket.is_socket() and (home/"flypin-audio").is_socket(),"private Pulse/Weston")

    def ctl(*cmd):
        return sp.check_output(["pactl",*cmd],text=True,timeout=4).strip()

    def remap(hz,source,label):
        index=ctl("load-module","module-remap-source",f"master=tone{hz}.monitor","source_name="+source,
                  "source_properties=device.description="+label)
        assert index.isdecimal(),index
        return index

    def sources():
        assert ctl("get-default-source")=="flypin_default","unexpected default input change"
        return {s["name"]:(s["index"],s["description"]) for s in json.loads(ctl("-f","json","list","sources"))
                if not s["name"].endswith(".monitor")}

    def routes():
        return [s["source"] for s in json.loads(ctl("-f","json","list","source-outputs"))
                if s["properties"].get("media.name","").startswith("flypin-")]

    remap(800,"flypin_default","FlyPin-M800")
    selected=remap(1200,"flypin_selected","FlyPin-Z1200")
    ctl("set-default-source","flypin_default")
    initial=sources()
    assert set(initial)=={"flypin_default","flypin_selected"} and initial["flypin_selected"][1]=="FlyPin-Z1200",initial
    for hz in (800,1200):
        wave=array.array("h",(round(8400*math.sin(math.tau*hz*n/48000)) for n in range(48000//hz)))
        raw=home/f"{hz}.raw"
        raw.write_bytes(wave.tobytes()*hz*60)
        players.append(launch(str(hz),"pacat","--playback","--raw","--format=s16le","--channels=1","--rate=48000",
                              "--latency-msec=70",f"--device=tone{hz}",raw))
    time.sleep(.7)
    app=launch("app","./FlyPin.Save")
    wait(Path("selected").is_file,"select named mic")
    assert not routes(),"premature capture"
    ctl("unload-module",selected)
    wait(lambda:"flypin_selected" not in sources(),"detach selected remap",4)
    Path("removed").touch()
    wait(Path("rejected").is_file,"reject missing mic")
    assert not routes() and not list(Path("env/temp").glob(".FlyPin-*")),"recorded with substitute"
    assert remap(1200,"flypin_selected","FlyPin-A1200")!=selected
    restored=sources()
    assert restored["flypin_default"]==initial["flypin_default"] and restored["flypin_selected"][1]=="FlyPin-A1200"
    old,new=initial["flypin_selected"][0],restored["flypin_selected"][0]
    assert old!=new,(old,new)
    print(f"::notice title=Wayland F09-07 unplug::Two virtual mics. Start rejected with disconnect notice, "
          f"same options, no recording. Same endpoint ID reloaded, Pulse index {old} to {new}.")
    Path("restored").touch()
    wait(Path("recording").is_file,"refresh, explicit Start and microphone stream",18)
    assert routes()==[new],routes()

    # Prove the default route is independently audible during this take.
    # This separate witness can read only our private 800 Hz remap.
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
    assert sources()==restored and routes()==[new],"active microphone route changed"
    Path("verified").touch()
    code=app.wait(timeout=24)
    if Path("named.mp4").is_file():
        movie=shutil.copy2("named.mp4",out/"named.mp4")
        report=decode(movie)
        print("::notice title=Wayland F09-07 MP4::"+report)
    else:
        raise AssertionError(("no MP4",code))
    assert code==0,("export and reopen",code)
    assert Path("step.txt").read_text()=="done" and not routes() and sources()==restored,"mic not released"
    assert all(p.poll() is None for p in players)
    text=(f"Real options on Weston, routed control events, Refresh restored ID at changed position 2 to 1, "
          f"explicit Start only, default 800 Hz control peak {control[0][1]}, {report}, "
          "next take defaults. Synthetic video and private virtual microphones.")
    (out/"result.txt").write_text(text+"\n")
    print("::notice title=Wayland F09-07 reconnect::"+text)


def supervise(binary):
    out=Path.cwd()/"artifacts/parity/wayland-input/audio-reconnect"
    out.mkdir(parents=True)
    worker=binary.parent.parent/"FlyPin.Recording/release"
    with tempfile.TemporaryDirectory(prefix="flypin-audio-",dir=os.environ["RUNNER_TEMP"]) as temp:
        app=Path(temp)/"FlyPin"
        shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
        shutil.copytree(worker,app/"env/recorder")
        (app/"env/bin").mkdir()
        shutil.copy2(shutil.which("ffmpeg"),app/"env/bin/ffmpeg")
        pulse=Path(temp)/"pulse"
        pulse.mkdir(mode=0o700)
        env={k:v for k,v in os.environ.items() if k not in ("DISPLAY","SWAYSOCK") and not
             k.startswith(("PULSE_","DBUS_","XDG_","WAYLAND_","FLYPIN_","PIPEWIRE_"))}
        env.update(HOME=temp,TMPDIR=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",XDG_DATA_HOME=temp+"/data",
                   XDG_CACHE_HOME=temp+"/cache",XDG_SESSION_TYPE="wayland",WAYLAND_DISPLAY="flypin-audio",
                   PULSE_SERVER="unix:"+str(pulse/"native"),PULSE_RUNTIME_PATH=str(pulse),PULSE_STATE_PATH=str(pulse),
                   PULSE_COOKIE=str(pulse/"cookie"),LANG="C.UTF-8",NO_AT_BRIDGE="1",LIBGL_ALWAYS_SOFTWARE="1")
        try:
            sp.run(["dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out],
                   cwd=app,env=env,check=True,timeout=80)
        finally:
            for name in ("step.txt","failure.txt"):
                if (app/name).is_file():
                    shutil.copy2(app/name,out/name)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("GITHUB_ACTIONS")=="true"):
        sys.exit("Requires a disposable GitHub-hosted Linux runner")
    try:
        if len(sys.argv)==2:
            supervise(Path(sys.argv[1]).resolve(strict=True))
        else:
            assert len(sys.argv)==3 and sys.argv[1]=="--seat"
            out=Path(sys.argv[2])
            with ExitStack() as stack:
                seat(stack,out)
    except Exception as error:
        detail=""
        if sys.argv[1]=="--seat":
            detail=" / ".join(p.read_text(errors="replace")[:360] for p in (
                Path("step.txt"),Path("failure.txt"),out/"app.log",out/"pulse.log",out/"weston.log") if p.is_file())
        elif isinstance(error,sp.CalledProcessError):
            sys.exit(error.returncode)
        print(f"::error title=Wayland F09-07::{type(error).__name__} {error} {detail}".replace("\n"," / ")[:1050])
        raise

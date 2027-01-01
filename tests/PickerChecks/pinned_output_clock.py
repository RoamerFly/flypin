"""F09-15. Real x11grab and a selected Pulse monitor for one uninterrupted take."""
from contextlib import ExitStack
import json
import os
from pathlib import Path
import select
import shutil
import subprocess as sp
import sys
import tempfile
import time
import numpy as np


DURATION=65
MARKS=(2,32,62)
FPS=12
RATE=48000


def intervals(on):
    ends=np.flatnonzero(np.diff(np.r_[0,on,0]))
    return ends.reshape(-1,2)


def levels(raw):
    # 20 ms windows, 50 Hz per bin. Keep independent default and marker probes.
    pcm=np.frombuffer(raw,dtype="<i2")
    windows=pcm[:len(pcm)//960*960].reshape(-1,960)
    return np.abs(np.fft.rfft(windows)[:,[16,24,36]])/480


def verify(out,frames,elapsed,reference):
    movie=out/"selected.mp4"
    streams=json.loads(sp.check_output(["ffprobe","-v","error","-show_streams","-of","json",movie],
                                       timeout=10))["streams"]
    assert len(streams)==2
    video,=[s for s in streams if s["codec_type"]=="video"]
    audio,=[s for s in streams if s["codec_type"]=="audio"]
    assert (video["width"],video["height"],video["avg_frame_rate"],int(video["nb_frames"]))==(320,128,"12/1",frames)
    assert int(audio["sample_rate"])==RATE and audio["channels"]==1
    assert abs(float(video["duration"])-elapsed)<.65 and abs(float(audio["duration"])-frames/FPS)<.05
    assert abs(float(audio["start_time"])-float(video["start_time"]))<.025
    def decode(*args):
        return sp.check_output(["ffmpeg","-nostdin","-v","error","-protocol_whitelist","file",
                                "-i",movie,*args,"pipe:1"],timeout=16)
    pixels=decode("-map","0:v:0","-vf","scale=2:2:flags=area","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo")
    colors=np.frombuffer(pixels,np.uint8).reshape(-1,4,3).mean(axis=1)
    blue=(colors[:,2]>190)&(colors[:,1]<100)
    green=(colors[:,1]>190)&(colors[:,2]<100)
    assert len(colors)==frames and np.all(blue|green),("unexpected captured frame",colors[~(blue|green)][:3])
    pcm=decode("-map","0:a:0","-f","s16le")
    samples=len(pcm)//2
    assert abs(samples-4000*frames)<=1024,(frames,samples)
    # Raw decoding ignores the edit list. Also check the actual timestamps
    # in sample units, as in the independent drift recovery check.
    crc=sp.check_output(["ffmpeg","-nostdin","-v","error","-copyts","-i",movie,
        "-map","0:v:0","-map","0:a:0","-vf","scale=1:1,format=gray","-fps_mode","passthrough",
        "-enc_time_base:v","1:48000","-enc_time_base:a","1:48000","-f","framecrc","-"],timeout=14)
    ticks=[0,0]
    for row in crc.splitlines():
        if row.startswith(b"#"): continue
        track,_,pts,duration,size=map(int,row.split(b",")[:5])
        step=4000 if track==0 else size//2
        assert pts==ticks[track] and duration==step>0,("timestamp gap",track,pts,ticks,duration,step)
        ticks[track]+=step
    assert ticks==[4000*frames,samples],ticks
    default,carrier,marker=levels(pcm).T
    # Retain the 75 ms / 400-sample leakage gate from the short
    # disconnect checks as well as the 20 ms marker analysis.
    data=np.frombuffer(pcm,dtype="<i2")
    starts=np.r_[np.arange(0,len(data)-3600,400),len(data)-3600]
    partial=np.r_[0j,np.cumsum(data*np.exp(-2j*np.pi*800*np.arange(len(data))/RATE))]
    leakage=np.max(np.abs(partial[starts+3600]-partial[starts]))/1800
    v=intervals(green)/FPS
    a=intervals(marker>2600)*.02
    witness=levels(reference)[50:-50]
    assert len(witness)>60*50 and np.min(witness[:,0])>2500 and np.max(witness[:,1:])<400,"default witness invalid"
    live=carrier[20:-10]
    report=dict(frames=frames,samples=samples,seconds=round(elapsed,3),green=v.round(3).tolist(),
                tone=a.round(3).tolist(),carrierMin=int(live.min()),defaultMax=int(default.max()),
                defaultWitnessMin=int(witness[:,0].min()),default75ms=round(float(leakage),2))
    (out/"measurements.json").write_text(json.dumps(report,indent=2))
    assert leakage<300 and len(v)==len(a)==len(MARKS),report
    assert np.max(abs(v[:,0]-MARKS))<.65 and np.max(abs(np.diff(v)-1))<.18,report
    assert np.max(abs(np.diff(a)-1))<.12 and np.min(live)>1800 and np.max(default)<550,report
    offsets=(a-v)*1000
    drift=offsets[-1]-offsets[0]
    report.update(avMs=offsets.round(2).tolist(),endMinusStartMs=drift.round(2).tolist())
    (out/"measurements.json").write_text(json.dumps(report,indent=2))
    # A frame spans 83.3 ms, an audio probe 20 ms. Check both edges,
    # including the middle marker; a matching total alone can mask drift.
    assert np.max(abs(offsets))<250 and np.max(np.ptp(offsets,axis=0))<150,report
    return report


def seat(stack,out,portal=None):
    home=Path.home()
    assert home.name.startswith("pinned-") and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert Path.cwd()==home==Path(os.environ["XDG_RUNTIME_DIR"])
    if portal is None:
        assert os.environ["XAUTHORITY"]==str(home/"xauth")
        assert os.environ["DISPLAY"].startswith(":") and not os.environ.get("WAYLAND_DISPLAY")
    else:
        assert not os.getenv("DISPLAY") and os.getenv("WAYLAND_DISPLAY")=="flypin-clock"
    socket=home/"pulse/native"
    assert os.environ["PULSE_SERVER"]=="unix:"+str(socket) and not socket.exists()
    processes=[]
    def start(label,*cmd,**kw):
        log=stack.enter_context((out/(label+".log")).open("wb"))
        proc=sp.Popen(cmd,stderr=log,**kw)
        processes.append(proc)
        def close():
            if proc.poll() is None:
                proc.terminate()
                try: proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait()
        stack.callback(close)
        return proc
    def ctl(*cmd):
        return sp.check_output(["pactl",*cmd],text=True,timeout=3).strip()
    def listing(kind):
        return json.loads(ctl("-f","json","list",kind))
    start("pulse","pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",
          "-L","module-null-sink sink_name=baseline rate=48000",
          "-L","module-null-sink sink_name=chosen rate=48000",
          "-L","module-native-protocol-unix socket="+str(socket))
    for _ in range(70):
        if socket.is_socket() and sp.run(["pactl","info"],stdout=sp.DEVNULL).returncode==0: break
        time.sleep(.08)
    else: raise RuntimeError("private Pulse server unavailable")
    ctl("set-default-sink","baseline")
    sinks={s["name"]:s["index"] for s in listing("sinks")}
    monitors={s["name"]:s["index"] for s in listing("sources")}
    assert set(sinks)=={"baseline","chosen"} and set(monitors)=={"baseline.monitor","chosen.monitor"}
    if portal is not None:
        portal.open(home,start)
    def pacat(label,device,record=False):
        start(label,"pacat","--record" if record else "--playback","--raw","--format=s16le",
              "--channels=1","--rate=48000","--latency-msec=60","--stream-name="+label,
              "--device="+device,home/(label+".raw"))
    for hz,target in [(800,"baseline"),(1200,"chosen"),(1800,"chosen")]:
        label="tone"+str(hz)
        block=(6500*np.sin(2*np.pi*hz*np.arange(RATE)/RATE)).round().astype("<i2")
        (home/(label+".raw")).write_bytes(block.tobytes()*100)
        pacat(label,target)
    pacat("control","baseline.monitor",True)
    time.sleep(1.2)
    sources={s["properties"]["media.name"]:s for s in listing("sink-inputs")}
    for hz,target in [(800,"baseline"),(1200,"chosen"),(1800,"chosen")]:
        assert sources["tone"+str(hz)]["sink"]==sinks[target]
    mark=str(sources["tone1800"]["index"])
    ctl("set-sink-input-mute",mark,"1")
    def paint(on):
        if portal is not None: return portal.paint(on)
        sp.run(["xsetroot","-solid","#12e42e" if on else "#163dea"],check=True,timeout=2)
    paint(False)
    folder=home/"take"
    source=["--x11"] if portal is None else ["--portal-window",portal.address]
    origin="20" if portal is None else "0"
    camera=portal is not None and os.getenv("CLOCK_CAMERA")=="1"
    worker_env=dict(os.environ,FLYPIN_RECORD_OUTPUT_ID="chosen")
    if camera:
        worker_env.update(FLYPIN_XVFB_TEST="1",FLYPIN_XVFB_CAMERA="1")
        if os.getenv("CLOCK_CAMERA_REVOKE")=="1":
            # Keep the event stream alive through export. Snapshots alone can
            # miss a briefly opened and immediately closed second input.
            events=stack.enter_context((out/"pulse-events.txt").open("wb"))
            portal.audio_watch=start("pulse-watch","stdbuf","-oL","pactl","subscribe",
                                     stdout=events,env=dict(os.environ,LC_ALL="C"))
    size=["60","44"] if camera and os.getenv("CLOCK_SMALL_PIP")=="1" else ["320","128"]
    pip=["--pip",os.getenv("CLOCK_CORNER","0"),"--camera","fixture"] if camera else []
    worker=start("worker",home/"env/recorder/FlyPin.Recording",folder,"False","--selected-audio",
                 *source,"--monitor",*pip,"--region",origin,origin,*size,stdin=sp.PIPE,stdout=sp.PIPE,
                 text=True,env=worker_env)
    def reply(cmd,expected,timeout=12):
        if cmd: print(cmd,file=worker.stdin,flush=True)
        assert select.select([worker.stdout],[],[],timeout)[0],("worker timeout",cmd)
        line=worker.stdout.readline().strip()
        assert line.startswith(expected),(cmd,line)
        return line
    def routes():
        assert ctl("get-default-sink")=="baseline"
        readings=listing("source-outputs")
        assert any(r["source"]==monitors["baseline.monitor"] and r["properties"].get("media.name")=="control"
                   for r in readings),"default witness missing"
        return [r for r in readings if r["properties"].get("media.name","").startswith("flypin-")]
    reply(None,"READY 0 0 0")
    assert not routes()
    if camera:
        return portal.camera_take(worker,reply,routes,folder,out)
    reply("start","RECORDING")
    t0=time.monotonic()
    def deadline(seconds):
        time.sleep(max(0,t0+seconds-time.monotonic()))
        assert all(p.poll() is None for p in processes),"process interrupted"
    indices=[]
    cut=0
    paused=portal is not None and os.getenv("CLOCK_PAUSE")=="1"
    for target in MARKS:
        if paused and target==32:
            deadline(29)
            cut=int(reply("pause","PAUSED 1 ").split()[2])
            assert abs(cut/FPS-29)<.5 and not routes(),cut
            portal.probe()
            # Both stimuli during the pause must be absent from the movie.
            paint(True)
            ctl("set-sink-input-mute",mark,"0")
            time.sleep(1.5)
            ctl("set-sink-input-mute",mark,"1")
            paint(False)
            Path("prepare").touch()
            portal.wait(Path("prepared").is_file,"prepare resumed shared crop")
            assert not routes()
            reply("start","RECORDING")
            t0=time.monotonic()-cut/FPS
            print(f"::notice title=Wayland pause::sealed {cut}, resumed on PipeWire {portal.serial}, same grant")
        deadline(target-.8)
        route,=routes()
        assert route["source"]==monitors["chosen.monitor"] and str(route["properties"]["application.process.id"])==str(worker.pid)
        indices.append(route["index"])
        if portal is not None: portal.probe()
        for stamp,on in ((target,True),(target+1,False)):
            deadline(stamp)
            ctl("set-sink-input-mute",mark,"0" if on else "1")
            paint(on)
            assert time.monotonic()-t0-stamp<.09,"stimulus scheduling delay"
    deadline(DURATION)
    elapsed=time.monotonic()-t0
    frames=int(reply("pause","PAUSED 2 " if paused else "PAUSED 1 ").split()[2])
    assert len(set(indices))==(2 if paused else 1) and not routes(),("monitor reconnected or leaked",indices)
    witness=(home/"control.raw").read_bytes()
    if portal is not None: portal.close()
    assert reply("export","EXPORTED ",30)==f"EXPORTED {frames}"
    print("quit",file=worker.stdin,flush=True)
    assert worker.wait(timeout=6)==0
    shutil.copy2(folder/"output.mp4",out/"selected.mp4")
    logfile=(out/"worker.log").read_text()
    events=[s for s in logfile.splitlines() if s.startswith(("MONITOR_","MIC_"))]
    assert events==["MONITOR_CONNECTED","MONITOR_UNDERRUNS 0"]*(2 if paused else 1),events
    result=verify(out,frames,elapsed,witness)
    if portal is not None:
        result.update(portal.verify_corners(out,frames,cut if paused else None))
        (out/"measurements.json").write_text(json.dumps(result,indent=2))
    return result


def main(worker):
    assert (worker/"FlyPin.Recording").is_file()
    out=Path.cwd()/"artifacts/parity/wayland-input/pinned-output-clock"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="pinned-",dir=os.environ["RUNNER_TEMP"]) as work:
        home=Path(work)
        shutil.copytree(worker,home/"env/recorder")
        (home/"env/bin").mkdir()
        shutil.copy2(shutil.which("ffmpeg"),home/"env/bin/ffmpeg")
        pulse=home/"pulse"
        pulse.mkdir(mode=0o700)
        auth=home/"xauth"
        auth.touch(mode=0o600)
        env={k:v for k,v in os.environ.items() if k not in ("DISPLAY","XAUTHORITY","SWAYSOCK") and not
             k.startswith(("PULSE_","DBUS_","XDG_","WAYLAND_","FLYPIN_","PIPEWIRE_"))}
        env.update(HOME=work,TMPDIR=work,XDG_RUNTIME_DIR=work,XDG_SESSION_TYPE="x11",
                   PULSE_SERVER="unix:"+str(pulse/"native"),PULSE_RUNTIME_PATH=str(pulse),
                   PULSE_STATE_PATH=str(pulse),PULSE_COOKIE=str(pulse/"cookie"),LANG="C.UTF-8")
        sp.run(["xvfb-run","-a","-f",auth,"-s","-screen 0 800x600x24 -dpi 96 -noreset -nolisten tcp",
                sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out],cwd=home,env=env,timeout=145,check=True)


if __name__=="__main__":
    assert sys.platform=="linux" and os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        main(Path(sys.argv[1]).resolve(strict=True))
    else:
        out=Path(sys.argv[2])
        try:
            with ExitStack() as stack:
                result=seat(stack,out)
            print(f"::notice title=Pinned output clock::65 s X11, 800 Hz default control, 1200 + 1800 Hz selected, "
                  f"single native stream, no underruns, detached after pause. {result}")
        except Exception as exc:
            trace=(out/"worker.log")
            tail=trace.read_text(errors="replace")[-300:] if trace.exists() else ""
            print(f"::error title=Pinned output clock::{type(exc).__name__} {exc} {tail}".replace("\n"," / ")[:1050])
            raise

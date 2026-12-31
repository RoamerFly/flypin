"""F09-15. Private PipeWire/Pulse, two named devices and a live output loss.

Pass --probe for the disposable audio graph alone, or the isolated Save
build for the actual controller, encoder, editor and MP4 assertions.
"""
import array
import json
import math
import os
import shutil
import subprocess as sp
import sys
import time
from contextlib import ExitStack
from pathlib import Path

from wayland_audio_reconnect import bands, check_colors, decode_samples, isolated, levels, watch_sealed


def evidence(text):
    print("::notice title=Wayland PipeWire F09-15::"+text)


def verify(samples,first,second):
    cut=4000*first
    assert first>=24 and second>=14,(first,second)
    # Both channels initially audible. The last half second before the loss
    # and all of the resumed clip must exclude the muted, still-live mic.
    mic,out=levels(samples[:48000],12,(1200,1600))
    resumed,=levels(samples[cut:],second,(1600,))
    muted=max(bands(samples[cut-24000:],1200))
    fallback=max(bands(samples,800))
    # The failed output can be silent before auto-pause. Count this separately
    # from a new leading gap on the restored output and from AAC export drift.
    def gap(direction):
        for n in range(0,48000,240):
            at=cut+n if direction>0 else cut-n-240
            if max(map(abs,samples[at:at+240]))>=400:
                return n//48
        return 1000
    seam=(gap(-1),gap(1))
    report=(f"{len(samples)} samples, 1200/1600Hz initial {mic}/{out}, resumed 1600Hz {resumed}, "
            f"muted 1200Hz max {muted}, full 800Hz max {fallback}, silence before/after join {seam} ms")
    assert min(mic[0],out[0],resumed[0])>=1000 and max(muted,fallback)<300,report
    return seam,report


def run(stack,out,probe):
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-audio-") and Path.cwd()==home/"FlyPin"
    assert os.environ["PULSE_SERVER"]=="unix:"+str(home/"pulse/native")
    assert "DISPLAY" not in os.environ and os.environ["WAYLAND_DISPLAY"]=="flypin-audio"
    assert not any((home/p).exists() for p in ("pipewire-0","pulse/native","flypin-audio"))
    assert not list(Path("/dev/snd").glob("pcm*")),"a runner without physical audio devices is required"
    os.environ.update(PIPEWIRE_RUNTIME_DIR=str(home),LC_ALL="C.UTF-8")
    live={}
    def start(name,*cmd):
        log=stack.enter_context((out/(name+".log")).open("wb"))
        proc=sp.Popen(cmd,stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT)
        live[name]=proc
        def stop():
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait()
        stack.callback(stop)

    def finish(name):
        proc=live.pop(name)
        assert proc.poll() is None,name+" exited"
        proc.terminate()
        proc.wait(timeout=3)

    def wait(test,label,limit=10):
        end=time.monotonic()+limit
        while not test():
            for name,proc in live.items():
                assert proc.poll() is None,(label,name,proc.returncode)
            if time.monotonic()>end:
                raise TimeoutError(label)
            time.sleep(.05)

    def ctl(*args):
        return sp.check_output(["pactl",*args],text=True,timeout=4).strip()

    def listing(key):
        return json.loads(ctl("-f","json","list",key))

    def devices(key):
        return {d["name"]:d for d in listing(key)}

    def snapshot():
        assert ctl("get-default-sink")=="tone800" and ctl("get-default-source")=="flypin_default"
        return {d["name"]:d["index"] for d in listing("sources")}

    def routes():
        streams=listing("source-outputs")
        active=[s for s in streams if s["properties"].get("media.name","").startswith("flypin-")]
        return {s["index"]:s["source"] for s in active}

    def load(hz):
        index=ctl("load-module","module-null-sink",f"sink_name=tone{hz}","rate=48000",
                  f"sink_properties=device.description=FlyPin-S{hz}")
        assert index.isdecimal(),index
        wait(lambda:f"tone{hz}.monitor" in devices("sources"),f"load monitor {hz}")
        return index

    def play(hz):
        path=home/f"{hz}.raw"
        wave=array.array("h",(round(8400*math.sin(math.tau*hz*n/48000)) for n in range(48000//hz)))
        path.write_bytes(wave.tobytes()*hz*70)
        start(f"play{hz}","pacat","--playback","--raw","--format=s16le","--channels=1","--rate=48000",
              "--latency-msec=70",f"--device=tone{hz}",path)

    def witness(hz,name):
        # A separate monitor is stopped before the selected output is removed
        # so a redirected witness can never impersonate a recording stream.
        start(f"check{hz}","pacat","--record","--raw","--format=s16le","--channels=1","--rate=48000",
              "--latency-msec=50","--device="+name,home/f"witness{hz}.raw")

    def controls(stage,frequencies):
        control={}
        for hz in frequencies:
            path=home/f"witness{hz}.raw"
            wait(lambda:path.is_file() and path.stat().st_size>=48000,"control "+str(hz))
            block=array.array("h",path.read_bytes()[-48000:])
            peers=[h for h in (800,1200,1600) if h!=hz]
            target,*other=levels(block,6,[hz,*peers])
            assert target[0]>=1000 and max(t[1] for t in other)<300,(stage,hz,target,other)
            control[hz]=(target[0],path.stat().st_size)
        return control

    def playback():
        return sorted(s["sink"] for s in listing("sink-inputs") if s["properties"].get("application.process.binary")=="pacat")

    start("weston","weston","--backend=headless-backend.so","--socket=flypin-audio",
          "--width=1600","--height=1000","--idle-time=0")
    start("pipewire","pipewire")
    wait(lambda:(home/"pipewire-0").is_socket(),"private PipeWire")
    start("wireplumber","wireplumber")
    start("pipewire-pulse","pipewire-pulse")
    wait(lambda:(home/"pulse/native").is_socket() and (home/"flypin-audio").is_socket(),"Weston + Pulse socket")
    wait(lambda:sp.run(["pactl","info"],stdout=sp.DEVNULL,stderr=sp.DEVNULL,timeout=3).returncode==0,"Pulse ready")
    server=next(line for line in ctl("info").splitlines() if line.startswith("Server Name:"))
    assert "PipeWire" in server,server
    for hz in (800,1200):
        load(hz)
    module=load(1600)
    for hz,name in ((800,"flypin_default"),(1200,"flypin_selected")):
        ctl("load-module","module-remap-source",f"master=tone{hz}.monitor","source_name="+name,
            f"source_properties=device.description=FlyPin-M{hz}")
        wait(lambda:name in devices("sources"),"remap "+name)
    time.sleep(.6)
    ctl("set-default-sink","tone800")
    ctl("set-default-source","flypin_default")
    wait(lambda:ctl("get-default-sink")=="tone800" and ctl("get-default-source")=="flypin_default","private defaults")
    initial=snapshot()
    assert set(initial)=={"flypin_default","flypin_selected","tone800.monitor","tone1200.monitor","tone1600.monitor"},initial
    sinks=devices("sinks")
    assert set(sinks)=={"tone800","tone1200","tone1600"},list(sinks)
    for hz in (800,1200,1600):
        play(hz)
    witness(800,"flypin_default")
    witness(1200,"flypin_selected")
    witness(1600,"tone1600.monitor")
    wait(lambda:playback()==sorted(s["index"] for s in sinks.values()),"three private tone writers")
    if not probe:
        start("app","./FlyPin.Save","pipewire-mix-loss")
        wait(Path("selected").is_file,"start mixed recording",18)
    time.sleep(1.6)
    initial_routes=routes()
    expected=sorted([initial["flypin_selected"],initial["tone1600.monitor"]])
    assert sorted(initial_routes.values())==([] if probe else expected),(initial_routes,expected)
    before=controls("before",(800,1200,1600))
    evidence(f"{server}. Default, selected microphone and playback monitor {initial}, streams {initial_routes}, "
             f"control minima at 800/1200/1600Hz {[v[0] for v in before.values()]}.")
    if not probe:
        Path("mute").touch()
        wait(Path("muted").is_file,"mute by controller")
        time.sleep(1)
    finish("check1600")
    finish("play1600")
    wait(lambda:playback()==sorted(sinks[k]["index"] for k in ("tone800","tone1200")),"stop chosen writer")
    assert routes()==initial_routes,"mute changed recording route"
    unplug=time.monotonic()
    ctl("unload-module",module)
    Path("removed").touch()
    seen=[]
    def paused():
        now=routes()
        if not seen or now!=seen[-1]:
            seen.append(now)
        # A removed stream can briefly have no linked node. A move onto
        # another valid source, even for one poll, is not acceptable.
        assert all(k in initial_routes and v in (initial_routes[k],None,-1,4294967295) for k,v in now.items()),seen
        if probe:
            return "tone1600.monitor" not in snapshot()
        return Path("paused").is_file() and Path("paused").stat().st_size>0
    wait(paused,"automatic mixed pause, last routes "+str(initial_routes))
    elapsed=round((time.monotonic()-unplug)*1000)
    absent={k:v for k,v in initial.items() if k!="tone1600.monitor"}
    assert not routes() and snapshot()==absent,(routes(),snapshot())
    if not probe:
        clip,=Path("env/temp").glob(".FlyPin-*/clip-*.mkv")
        assert clip.name==Path("paused").read_text() and not list(clip.parent.glob("*.part.mkv"))
        unchanged=watch_sealed(stack,clip)
    time.sleep(.7)
    missing=controls("missing",(800,1200))
    assert all(missing[h][1]>before[h][1]+48000 for h in missing)
    evidence(f"Output offline after {elapsed} ms, stream snapshots {seen}, remaining controls {missing}.")
    load(1600)
    current=snapshot()
    old_sink,new_sink=sinks["tone1600"],devices("sinks")["tone1600"]
    old,new=initial["tone1600.monitor"],current["tone1600.monitor"]
    assert current==dict(absent,**{"tone1600.monitor":new})
    assert new!=old and old_sink["index"]!=new_sink["index"],(old,new,old_sink["index"],new_sink["index"])
    play(1600)
    (home/"witness1600.raw").unlink()
    witness(1600,"tone1600.monitor")
    wait(lambda:playback()==sorted(s["index"] for s in devices("sinks").values()),"recreated output active")
    if not probe:
        Path("restored").touch()
        wait(Path("retry-ready").is_file,"controller paused with retained mute")
        assert not routes(),"resumed without explicit Continue"
        unchanged()
        Path("retry-now").touch()
        wait(Path("recording").is_file,"explicit Continue with microphone muted",15)
    time.sleep(1.6)
    restored_routes=routes()
    assert sorted(restored_routes.values())==([] if probe else sorted([new,current["flypin_selected"]])),restored_routes
    after=controls("restored",(800,1200,1600))
    assert all(after[h][1]>missing[h][1]+48000 for h in missing)
    evidence(f"Same ID tone1600, sink {old_sink['index']} to {new_sink['index']}, monitor {old} to {new}, "
             f"streams {restored_routes}, restored independent control minima {[v[0] for v in after.values()]}.")
    if probe:
        return
    Path("verified").touch()
    wait(Path("editing").is_file,"two sealed clips in editor",15)
    assert not routes() and snapshot()==current
    clips=sorted(clip.parent.glob("clip-*.mkv"))
    assert len(clips)==2 and clips[0]==clip
    segments=tuple(map(int,Path("segments.txt").read_text().split()))
    left,right=map(decode_samples,clips)
    assert (left[0],right[0])==segments,(left[0],right[0],segments)
    raw_seam,report=verify(left[1]+right[1],*segments)
    evidence(f"Sealed {segments} frames. {report}.")
    Path("clips-checked").touch()
    assert live.pop("app").wait(timeout=20)==0 and Path("step.txt").read_text()=="done","MP4 export"
    assert snapshot()==current and not routes()
    movie=shutil.copy2("named.mp4",out/"named.mp4")
    frames,samples=decode_samples(movie)
    assert frames==sum(segments),(frames,segments)
    peak=check_colors(movie,frames,segments[0])
    seam,report=verify(samples,*segments)
    text=(f"Named mix, live mute, output loss, same controller and ID, manual Continue still muted. "
          f"{segments} blue/green frames RGB peak {peak}, {report}. Weston, routed UI, private PipeWire, synthetic frames.")
    assert seam[0]<=raw_seam[0]+10 and max(raw_seam[1],seam[1])<=10,text
    (out/"result.txt").write_text(text+"\n")
    evidence(text)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
            and os.getenv("GITHUB_ACTIONS")=="true"):
        sys.exit("Requires a disposable GitHub-hosted Linux runner")
    probe=sys.argv[-1]=="--probe"
    if len(sys.argv)==2:
        isolated(None if probe else Path(sys.argv[1]).resolve(strict=True),
                 "pipewire-mix-probe" if probe else "pipewire-mix-loss",__file__,["--probe"] if probe else [])
    else:
        assert len(sys.argv)==3+int(probe) and sys.argv[1]=="--seat"
        out=Path(sys.argv[2])
        try:
            with ExitStack() as stack:
                run(stack,out,probe)
        except Exception as exc:
            info=" / ".join(p.read_text(errors="replace")[:300] for p in (
                Path("step.txt"),Path("failure.txt"),out/"app.log",out/"pipewire-pulse.log",out/"wireplumber.log") if p.is_file())
            print(f"::error title=Wayland PipeWire F09-15::{type(exc).__name__} {exc} {info}".replace("\n"," / ")[:1150])
            raise

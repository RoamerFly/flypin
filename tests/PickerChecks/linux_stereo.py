"""Verify independent stereo capture in an isolated Xvfb / Pulse desktop."""
from contextlib import ExitStack
from pathlib import Path
import json
import os
import select
import shutil
import socket
import subprocess as sp
import tempfile
import threading
import time

import numpy as np


assert __debug__ and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and os.getenv("GITHUB_ACTIONS") == "true"
assert os.environ["DISPLAY"].startswith(":") and "xvfb-run." in os.environ["XAUTHORITY"]
assert not os.getenv("WAYLAND_DISPLAY")
root = Path("artifacts/parity/wayland-input/stereo").resolve()
root.mkdir(parents=True)
rate = 48000


def signal(left, right, opposed):
    # Each channel has its own signal and an equal, opposite-polarity witness
    # that would disappear on downmix, even if the output were upmixed again.
    phase = np.arange(rate // 100) * (2 * np.pi / rate)
    witness = 6000 * np.sin(phase * opposed)
    return np.column_stack([8000 * np.sin(phase * left) + witness,
                            8000 * np.sin(phase * right) - witness]).round().astype("<i2").tobytes() * 6000


def measure(samples, name, muted, mono):
    # Analyze 100 ms windows away from both codec boundaries. Track both
    # sides of each tone at the same offsets including after both resumes.
    assert len(samples) >= rate
    windows = samples[9600:-9600]
    windows = windows[:len(windows)//4800*4800].reshape(-1, 4800, 2)
    bins = np.fft.rfft(windows, axis=1) / 2400
    results = {}
    for hz, kind in ((800,"L"), (1200,"R"), (1400,"anti"), (1600,"L"), (2000,"R"), (2400,"anti"), (2600,"mono")):
        values = bins[:, hz//10]
        a, b = np.median(np.abs(values), axis=0)
        results[hz] = [round(a), round(b)]
        if (mono and hz != 2600) or (not mono and (hz == 2600 or muted and hz >= 1600)):
            assert max(a,b) < 180, (name, hz, results)
        elif kind == "anti":
            assert min(a,b) > 1800 and np.median(abs(values.sum(axis=1))) < 300, (name,hz,results)
        elif kind == "mono":
            assert min(a,b) > 3000 and np.median(abs(values[:,0]-values[:,1])) < 300, (name,hz,results)
        else:
            correct, leaked = (a,b) if kind == "L" else (b,a)
            assert correct > 2200 and leaked < 180, (name,hz,results)
    print(name, results, flush=True)
    return results


def inspect(movie, counts, mono):
    streams = json.loads(sp.check_output(["ffprobe","-v","error","-show_streams","-of","json",movie],timeout=10))
    audio, = [s for s in streams["streams"] if s["codec_type"] == "audio"]
    assert audio["channels"] == 2 and audio["sample_rate"] == "48000", audio
    raw = sp.check_output(["ffmpeg","-nostdin","-v","error","-i",movie,"-map","0:a:0","-f","s16le","pipe:1"],timeout=12)
    pcm = np.frombuffer(raw, "<i2").reshape(-1,2)
    assert abs(len(pcm)-sum(counts)*4000) < 1024, (len(pcm),counts)
    results = []
    offset = 0
    for i, n in enumerate(counts):
        end = offset + n * 4000
        muted = (i == 1 if len(counts)>1 else movie.name.startswith("clip-000001-"))
        results.append(measure(pcm[offset:end], movie.name + "/" + str(i), muted, mono))
        offset = end
    return results


def serve(server, count):
    with server:
        for _ in range(count):
            with server.accept()[0] as client:
                try:
                    while True:
                        client.sendall(bytes([50,150,50,255]) * (320*180))
                        time.sleep(1/12)
                except OSError:
                    pass


def record(label, portal, pinned, mono=False):
    out = root/label
    out.mkdir()
    take = home/label
    mode = "--mic" if mono else "--mix"
    env = base.copy()
    args = [exe,take,"False"]
    if pinned:
        args.append("--selected-audio")
        env["FLYPIN_RECORD_MIC_ID"] = "centre" if mono else "stereo"
        if not mono:
            env["FLYPIN_RECORD_OUTPUT_ID"] = "desktop"
    if portal:
        env.pop("DISPLAY")
        env.update(XDG_SESSION_TYPE="wayland",WAYLAND_DISPLAY="flypin-private")
        path = Path(tempfile.mkdtemp(prefix="flypin-window-",dir=home))/"v"
        server = socket.socket(socket.AF_UNIX)
        server.bind(str(path))
        server.listen()
        threading.Thread(target=serve,args=(server,1 if mono else 3),daemon=True).start()
        args.extend(["--portal-window",path])
    else:
        args.append("--x11")
    args.extend([mode,"--region","0","0","320","180"])
    with (out/"worker.log").open("wb") as log, sp.Popen(args, cwd=home,env=env,stdin=sp.PIPE,
            stdout=sp.PIPE,stderr=log,text=True) as worker:
        def expect(prefix,command=None):
            if command:
                print(command,file=worker.stdin,flush=True)
            assert select.select([worker.stdout],[],[],20)[0], (label,command)
            line = worker.stdout.readline().strip()
            assert line.startswith(prefix), (label,command,prefix,line)
            return line
        try:
            expect("READY 0 0 0")
            counts = []
            for i in range(1 if mono else 3):
                if i==1:
                    expect("MUTED","mute")
                if i==2:
                    expect("UNMUTED","unmute")
                if portal:
                    expect("AUDIO_READY","start-audio")
                expect("RECORDING","encode" if portal else "start")
                time.sleep(1.8)
                total = int(expect(f"PAUSED {i+1} ","pause").split()[2])
                counts.append(total-sum(counts))
            expect(f"EXPORTED {total}","export")
            print("quit",file=worker.stdin,flush=True)
            assert worker.wait(timeout=8)==0
        finally:
            if worker.poll() is None:
                worker.kill()
    assert (take/"format.txt").read_text()=="ffv1-12-pcm48-stereo"
    clips = sorted(take.glob("clip-*.mkv"))
    assert len(clips)==len(counts)
    report = {"frames":counts}
    for source, lengths in zip([*clips,take/"output.mp4"],[[n] for n in counts]+[counts]):
        movie = shutil.copy2(source,out/source.name)
        report[movie.name] = inspect(movie,lengths,mono)
    (out/"result.json").write_text(json.dumps(report,indent=2))
    print(f"::notice title=F09-25 Linux stereo::{label} 48 kHz, {counts} frames, stereo PCM and AAC verified",flush=True)


with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as temp, ExitStack() as stack:
    home = Path(temp)
    pulse = home/"pulse"
    pulse.mkdir(mode=0o700)
    base = {k:v for k,v in os.environ.items() if not k.startswith(("PULSE_","XDG_","PIPEWIRE_","FLYPIN_","DBUS_"))}
    base.update(HOME=temp,TMPDIR=temp,XDG_RUNTIME_DIR=temp,XDG_SESSION_TYPE="x11",PULSE_SERVER="unix:"+str(pulse/"native"),
                PULSE_RUNTIME_PATH=str(pulse),PULSE_STATE_PATH=str(pulse),PULSE_COOKIE=str(pulse/"cookie"))
    exe = home/"env/recorder/FlyPin.Recording"
    shutil.copytree("artifacts/focus/bin/FlyPin.Recording/release",exe.parent)
    (home/"env/bin").mkdir()
    shutil.copy2(shutil.which("ffmpeg"),home/"env/bin/ffmpeg")
    sp.run(["cc","-O2","prototypes/Recording/capture_guard.c","-o",home/"env/bin/flypin-capture-guard"],check=True)

    def launch(name,*cmd):
        log = stack.enter_context((root/(name+".log")).open("wb"))
        p = sp.Popen(cmd,env=base,cwd=home,stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT)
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

    def ctl(*args):
        return sp.check_output(["pactl",*args],env=base,text=True,timeout=5).strip()

    daemon = launch("server","pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",
                    "-L","module-null-sink sink_name=desktop rate=48000 channels=2",
                    "-L","module-null-sink sink_name=voice rate=48000 channels=2",
                    "-L","module-null-sink sink_name=single rate=48000 channels=1 channel_map=mono",
                    "-L","module-native-protocol-unix socket="+str(pulse/"native"))
    limit = time.monotonic()+8
    while not (pulse/"native").is_socket():
        assert time.monotonic()<limit and daemon.poll() is None
        time.sleep(.05)
    for sink,name in (("voice","stereo"),("single","centre")):
        assert ctl("load-module","module-remap-source","master="+sink+".monitor","source_name="+name).isdecimal()
    ctl("set-default-sink","desktop")
    ctl("set-default-source","stereo")
    players = []
    centred = (8000*np.sin(np.arange(480)*2*np.pi*2600/rate)).round().astype("<i2").tobytes()*6000
    for sink,data in (("desktop",signal(800,1200,1400)),("voice",signal(1600,2000,2400)),("single",centred)):
        raw = home/(sink+".raw")
        raw.write_bytes(data)
        players.append(launch(sink,"pacat","--playback","--raw","--format=s16le","--rate=48000",
                              "--channels=1" if sink=="single" else "--channels=2","--latency-msec=60","--device="+sink,raw))
    time.sleep(1)
    record("x11-default",False,False)
    record("portal-selected",True,True)
    record("mono-centred",True,True,True)
    assert all(p.poll() is None for p in players)

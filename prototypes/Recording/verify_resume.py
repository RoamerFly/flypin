"""Exercise a fresh private test display and kill the paused client."""
from pathlib import Path
import os
import math
from array import array
import select
import signal
import subprocess as sp
import sys
import tempfile
import time


def paint(color):
    sp.run(["xsetroot", "-solid", color], check=True)
    time.sleep(.15)


def command(app, expected, value=None):
    if value:
        print(value, file=app.stdin, flush=True)
    assert select.select([app.stdout], [], [], 20)[0], "fixture timeout"
    line = app.stdout.readline().strip()
    print(line, flush=True)
    assert line.startswith(expected), (line, expected)
    return line.split()


def test(exe, root):
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])
    folder = root / "暂停 片段"
    def launch():
        return sp.Popen([exe, folder, str(supported)], text=True, stdin=sp.PIPE, stdout=sp.PIPE)
    app = launch()
    try:
        command(app, "READY 0 0 0")
        paint("black")
        command(app, "RECORDING", "start")
        time.sleep(1.2)
        first = int(command(app, "PAUSED 1 ", "pause")[2])
        assert first >= 12
        paint("red")
        app.kill()
        assert app.wait(5) != 0
        original, = folder.glob("clip-*.mkv")
        before = original.read_bytes()
        unfinished = folder / "broken.part.mkv"
        unfinished.write_bytes(b"interrupted")
        # Recover from a stale export manifest without trusting its file list.
        (folder / "session.ffconcat").write_text("invalid")
        folder = folder.rename(root / "重启后 新位置")
        app = launch()
        command(app, f"READY 1 {first} 1")
        time.sleep(.6)
        paint("white")
        command(app, "RECORDING", "start")
        time.sleep(1.2)
        total = int(command(app, "PAUSED 2 ", "pause")[2])
        assert total - first >= 12
        command(app, f"EXPORTED {total}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        assert (folder / original.name).read_bytes() == before
        assert (folder / unfinished.name).read_bytes() == b"interrupted"
        frames = sp.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", folder/"output.mp4",
            "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-"])
        assert len(frames) == total, (len(frames), total)
        assert max(frames[:first]) < 25 and min(frames[first:]) > 225, list(frames)
        print(f"PASS pause, kill, relocate, resume and export {first}+{total-first} frames, no paused red")
    finally:
        if app.poll() is None:
            app.kill()
            app.wait(timeout=5)


def test_active_interrupt(exe, root):
    folder = root / "编码中断"
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])

    def launch():
        return sp.Popen([exe, folder, str(supported)], text=True, stdin=sp.PIPE, stdout=sp.PIPE,
                        start_new_session=True)

    app = launch()
    try:
        command(app, "READY 0 0 0")
        paint("black")
        command(app, "RECORDING", "start")
        time.sleep(1.6)
        # Only the new fixture session and its child encoder belong to this group.
        assert os.getpgid(app.pid) == app.pid
        os.killpg(app.pid, signal.SIGKILL)
        assert app.wait(timeout=5) != 0
        source, = folder.glob("pending-*.part.mkv")
        raw = source.read_bytes()
        assert raw
        expected = sp.check_output(["ffmpeg", "-v", "error", "-i", source, "-fps_mode", "passthrough",
                                    "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-"])
        # Ambiguous candidates must never be picked by filename order.
        duplicate = folder / ("pending-000000-" + "0"*32 + ".part.mkv")
        duplicate.write_bytes(raw)
        app = launch()
        command(app, "READY 0 0 2")
        command(app, "NO_UNIQUE_FRAGMENT", "recover")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        duplicate.rename(folder / "unselected.mkv")
        app = launch()
        command(app, "READY 0 0 1")
        resumed = int(command(app, "RECOVERED 1 ", "recover")[2])
        assert resumed == len(expected) and resumed >= 12, (resumed, len(expected))
        command(app, "NO_UNIQUE_FRAGMENT", "recover")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        app = launch()
        command(app, f"READY 1 {resumed} 0")
        command(app, "NO_UNIQUE_FRAGMENT", "recover")
        paint("white")
        command(app, "RECORDING", "start")
        time.sleep(1.1)
        count = int(command(app, "PAUSED 2 ", "pause")[2])
        command(app, f"EXPORTED {count}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        frames = sp.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", folder/"output.mp4",
            "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-"])
        assert len(frames) == count and count - resumed >= 12
        assert max(frames[:resumed]) < 25 and min(frames[resumed:]) > 225
        assert source.read_bytes() == raw
        print(f"PASS active encoder interrupted, recovered {resumed} frames once, appended {count-resumed}, source intact")
    finally:
        if app.poll() is None:
            app.kill()
            app.wait(timeout=5)


def clock_jump(exe, root):
    import shutil
    shim = root / "clock"
    shim.mkdir()
    wrapper = shim / "ffmpeg"
    wrapper.write_text("""#!/usr/bin/env python3
import os, sys
args = sys.argv[1:]
if "x11grab" in args:
    index = args.index("-vf") + 1
    args[index] = r"setpts=PTS+1.4/TB*gte(N\\,7)*lt(N\\,18)," + args[index]
    open("jump-injected", "w").close()
os.execv(os.environ["REAL_FFMPEG"], ["ffmpeg", *args])
""")
    wrapper.chmod(0o700)
    folder = root / "时钟跳变"
    env = dict(os.environ, REAL_FFMPEG=shutil.which("ffmpeg"), PATH=str(shim)+":"+os.environ["PATH"])
    paint("black")
    with sp.Popen([exe, folder, "False"], env=env, text=True, stdin=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 0")
        command(app, "RECORDING", "start")
        for color in ("white", "black", "white", "black"):
            time.sleep(.45)
            paint(color)
        time.sleep(.35)
        total = int(command(app, "PAUSED 1 ", "pause")[2])
        command(app, "EXPORTED ", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
    assert (root / "jump-injected").exists()
    movie = folder / "output.mp4"
    frames = decode(movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray")
    edges = [i for i in range(1, len(frames)) if (frames[i] > 128) != (frames[i-1] > 128)]
    duration = float(sp.check_output(["ffprobe", "-v", "error", "-show_entries", "stream=duration",
        "-select_streams", "v:0", "-of", "csv=p=0", movie]))
    print("jump result", total, edges, duration)
    assert len(frames) == total and len(edges) == 4 and abs(duration-total/12) < .01
    assert all(abs((b-a)/12 - .6) <= .15 for a, b in zip(edges, edges[1:]))
    print("PASS 1.4s forward and backward timestamp jumps")


def camera_end(exe, root):
    # Inject end-of-stream in the secondary input, without limiting X11.
    import shutil
    shim = root / "camera"
    shim.mkdir()
    wrapper = shim / "ffmpeg"
    wrapper.write_text("""#!/usr/bin/env python3
import os, sys
args = [s + ":duration=1" if s.startswith("testsrc2=") else s for s in sys.argv[1:]]
os.execv(os.environ["REAL_FFMPEG"], ["ffmpeg", *args])
""")
    wrapper.chmod(0o700)
    folder = root / "第二路画面中断"
    env = dict(os.environ, REAL_FFMPEG=shutil.which("ffmpeg"), PATH=str(shim)+":"+os.environ["PATH"],
               FLYPIN_XVFB_CAMERA="1")
    paint("black")
    with sp.Popen([exe, folder, "False", "--pip", "3"], env=env, text=True,
                  stdin=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 0")
        command(app, "RECORDING", "start")
        time.sleep(1.65)
        paint("white")
        time.sleep(.65)
        total = int(command(app, "PAUSED 1 ", "pause")[2])
        command(app, f"EXPORTED {total}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
    # Top-left crop is animated during the first second. It must return to
    # desktop black, then switch to white after losing the second video.
    pixels = decode(folder/"output.mp4", "-fps_mode", "passthrough", "-vf",
                    "crop=48:36:0:0,scale=1:1,format=gray")
    print("PiP EOS", total, list(pixels))
    assert len(pixels) == total >= 27
    assert min(pixels[2:10]) > 40 and max(pixels[14:18]) < 25 and min(pixels[-5:]) > 225
    print("PASS secondary video ended without freezing desktop capture")


def camera_failures(exe, root):
    import shutil
    shim = root / "camera-events"
    shim.mkdir()
    wrapper = shim / "ffmpeg"
    wrapper.write_text("""#!/usr/bin/env python3
import os, sys, time
args = sys.argv[1:]
if "pipe:1" == args[-1] and "rawvideo" in args:
    event = open(os.environ["CAMERA_EVENT"]).read()
    if event == "denied":
        sys.exit(13)
    if event == "stall":
        sys.stdout.buffer.write(bytes([255, 255, 255, 255]) * 320 * 240)
        sys.stdout.buffer.flush()
        time.sleep(30)
    if event == "unplug":
        args = [s + ":duration=1" if s.startswith("testsrc2=") else s for s in args]
os.execv(os.environ["REAL_FFMPEG"], ["ffmpeg", *args])
""")
    wrapper.chmod(0o700)
    event = root / "camera-event"
    env = dict(os.environ, REAL_FFMPEG=shutil.which("ffmpeg"), PATH=str(shim)+":"+os.environ["PATH"],
               FLYPIN_XVFB_CAMERA="1", CAMERA_EVENT=str(event))
    folder = root / "camera-retry"
    # An unlisted device or a fixture without its explicit flag must never open.
    for device in ("/dev/video0", "fixture"):
        rejected = sp.run([exe, folder, "False", "--pip", "3", "--camera", device],
                          env=dict(env, FLYPIN_XVFB_CAMERA="0"), input=b"", timeout=5)
        assert rejected.returncode == 2 and not folder.exists()
    # Simulate removal after selection but before the first start command.
    missing = "/dev/v4l/by-id/flypin-missing-" + os.urandom(16).hex() + "-video-index0"
    gone = root / "removed-before-start"
    with sp.Popen([exe, gone, "False", "--pip", "3", "--camera", missing],
                  env=dict(env, FLYPIN_V4L2="1"), text=True, stdin=sp.PIPE,
                  stderr=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 0")
        command(app, "RECORDING", "start")
        time.sleep(.7)
        n = int(command(app, "PAUSED 1 ", "pause")[2])
        command(app, f"EXPORTED {n}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        log = app.stderr.read()
        assert "CAMERA_LOST" in log and "CAMERA_CONNECTED" not in log
        assert len(decode(gone/"output.mp4", "-fps_mode", "passthrough", "-vf",
                          "scale=1:1,format=gray")) == n >= 7
        print("PASS removed camera before start", n)
    paint("black")
    with sp.Popen([exe, folder, "False", "--pip", "3", "--camera", "fixture"], env=env,
                  text=True, stdin=sp.PIPE, stderr=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 0")
        cuts = [0]
        for index, mode in enumerate(("denied", "unplug", "stall", "retry"), 1):
            event.write_text(mode)
            command(app, "RECORDING", "start")
            time.sleep(1.95 if mode in ("unplug", "stall") else .85)
            paint("white")
            time.sleep(.45)
            cuts.append(int(command(app, f"PAUSED {index} ", "pause")[2]))
            paint("black")
        command(app, f"EXPORTED {cuts[-1]}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        events = [s for s in app.stderr.read().splitlines() if s.startswith("CAMERA_")]
        assert events == ["CAMERA_LOST", "CAMERA_CONNECTED", "CAMERA_LOST",
                          "CAMERA_CONNECTED", "CAMERA_LOST", "CAMERA_CONNECTED"], events
    def crop(x):
        return decode(folder/"output.mp4", "-fps_mode", "passthrough", "-vf",
                      f"crop=48:36:{x}:0,scale=1:1,format=gray")
    pip, main = crop(0), crop(150)
    assert len(pip) == len(main) == cuts[-1]
    for index, (a, b) in enumerate(zip(cuts, cuts[1:])):
        print("camera segment", index, list(pip[a:b]), flush=True)
        assert b-a >= 13 and max(main[a+2:a+8]) < 25 and min(main[b-4:b]) > 225
        if index == 0:
            assert max(pip[a+2:a+8]) < 25
        else:
            assert max(pip[a+2:a+9]) > 40
        if index in (1, 2):
            assert max(pip[a+19:a+22]) < 25
        if index < 3:
            assert min(pip[b-4:b]) > 225
        else:
            assert max(pip[b-4:b]) < 220
    print("PASS camera denial, unplug, stall and retry without losing the desktop", cuts)


def early_exit(exe, root):
    # Even a zero exit code cannot make an unexpectedly short capture complete.
    import shutil
    shim = root / "limits"
    shim.mkdir()
    wrapper = shim / "ffmpeg"
    wrapper.write_text("#!/bin/bash\nexec \"$REAL_FFMPEG\" \"${@:1:$#-1}\" -frames:v 12 \"${!#}\"\n")
    wrapper.chmod(0o700)
    folder = root / "提前退出"
    env = dict(os.environ, REAL_FFMPEG=shutil.which("ffmpeg"), PATH=str(shim)+":"+os.environ["PATH"])
    with sp.Popen([exe, folder, "False"], env=env, text=True, stdin=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 0")
        command(app, "RECORDING", "start")
        # No pause command. A premature zero exit must end recording by itself.
        assert command(app, "INTERRUPTED") == ["INTERRUPTED"]
        assert app.wait(timeout=5) == 4
    assert not list(folder.glob("clip-*.mkv"))
    source, = folder.glob("*.part.mkv")
    raw = source.read_bytes()
    with sp.Popen([exe, folder, "False"], text=True, stdin=sp.PIPE, stdout=sp.PIPE) as app:
        command(app, "READY 0 0 1")
        command(app, "RECOVERED 1 12", "recover")
        command(app, "NO_UNIQUE_FRAGMENT", "recover")
        command(app, "EXPORTED 12", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
    assert source.read_bytes() == raw
    assert len(decode(folder/"output.mp4", "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray")) == 12
    print("PASS zero exit premature stop, fragment retained and 12 frames recovered once")


def marker(hz, color="white", sink="flypin_test"):
    # A single test tone and simultaneous color change identify each clip.
    samples = array("h", (int(10500 * math.sin(2 * math.pi * hz * i / 48000)) for i in range(24000)))
    sp.run(["xsetroot", "-solid", color], check=True)
    sp.run(["pacat", "--device=" + sink, "--playback", "--raw", "--channels=1",
            "--format=s16le", "--rate=48000", "--latency-msec=20"], input=samples.tobytes(),
           timeout=3, check=True)
    paint("black")


def decode(path, *args):
    return sp.check_output(["ffmpeg", "-nostdin", "-v", "error", "-xerror", "-i", path,
                            *args, "-f", "rawvideo", "-"], timeout=10)


def verify_track(folder, split, total, single=False):
    sizes = (total,) if single else (split, total - split)
    for path, count in zip(sorted(folder.glob("clip-*.mkv")), sizes, strict=True):
        pcm = sp.check_output(["ffmpeg", "-v", "error", "-i", path, "-vn", "-f", "s16le", "-"])
        assert len(pcm) == count * 4000 * 2, (count, len(pcm))
    movie = folder/"output.mp4"
    frames = decode(movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray")
    assert len(frames) == total and all(x < 30 or x > 225 for x in frames), list(frames)
    pcm = array("h", sp.check_output(["ffmpeg", "-v", "error", "-i", movie, "-vn", "-ac", "1",
                                      "-ar", "48000", "-f", "s16le", "-"]))
    assert abs(len(pcm) - total * 4000) <= 1024, (len(pcm), total * 4000)
    edges = []
    for start, end, hz in ((0, split, 800), (split, total, 1200)):
        video = [i for i in range(start, end) if frames[i] > 128]
        blocks = [pcm[i:i+480] for i in range(start*4000, end*4000-479, 480)]
        active = [i for i, b in enumerate(blocks) if sum(x*x for x in b)/480 > 500**2]
        assert video and active, (hz, video, active)
        assert video == list(range(video[0], video[-1]+1)) and 4 <= len(video) <= 9
        assert 46 <= len(active) <= 55 and active[-1] - active[0] <= 55, active
        for i in active[3:-3]:
            block = blocks[i]
            crossings = sum(x <= 0 < y for x,y in zip(block,block[1:]))
            assert abs(crossings - hz/100) <= 1, (hz, crossings)
        drift = [abs((video[0]-start)/12 - active[0]/100),
                 abs((video[-1]+1-start)/12 - (active[-1]+1)/100)]
        edges.extend(drift)
        print("marker Hz", hz, "video", video[0], video[-1], "audio blocks", active[0], active[-1],
              "drift ms", [round(t*1000) for t in drift])
    assert max(edges) <= .15, edges
    print("PASS aligned audio", split, total-split, "frames, max drift ms", round(max(edges)*1000))


def with_audio(exe, root, interrupt):
    assert os.environ["PULSE_SINK"] == "flypin_test"
    folder = root / ("写入中断" if interrupt else "暂停恢复")
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])
    def launch():
        return sp.Popen([exe, folder, str(supported), "--monitor"], text=True, stdin=sp.PIPE,
                        stdout=sp.PIPE, start_new_session=True)

    def capture(app, hz):
        paint("black")
        command(app, "RECORDING", "start")
        time.sleep(.5)
        marker(hz)
        time.sleep(.65)

    app = launch()
    try:
        command(app, "READY 0 0 0")
        capture(app, 800)
        if not interrupt:
            split = int(command(app, "PAUSED 1 ", "pause")[2])
        assert os.getpgid(app.pid) == app.pid
        os.killpg(app.pid, signal.SIGKILL)
        assert app.wait(timeout=5) != 0
        marker(1700, "red")
        folder = folder.rename(root / ("已移动 " + folder.name))
        source, = folder.glob("*.mkv")
        original = source.read_bytes()
        # Reopening in video-only mode must not consume the pending audio.
        mismatch = sp.run([exe, folder, str(supported)], stdin=sp.DEVNULL,
                          capture_output=True, timeout=5)
        assert mismatch.returncode == 3, mismatch
        assert source.read_bytes() == original
        print("PASS refused incompatible silent session")
        original_frames = sp.check_output(["ffmpeg", "-v", "error", "-i", source,
            "-map", "0:v:0", "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-"])
        app = launch()
        if interrupt:
            command(app, "READY 0 0 1")
            split = int(command(app, "RECOVERED 1 ", "recover")[2])
            command(app, "NO_UNIQUE_FRAGMENT", "recover")
        else:
            command(app, f"READY 1 {split} 0")
        assert split == len(original_frames), (split, len(original_frames))
        capture(app, 1200)
        total = int(command(app, "PAUSED 2 ", "pause")[2])
        command(app, f"EXPORTED {total}", "export")
        print("quit", file=app.stdin, flush=True)
        assert app.wait(timeout=5) == 0
        assert source.read_bytes() == original
        verify_track(folder, split, total)
    finally:
        if app.poll() is None:
            app.kill()
            app.wait(timeout=5)


def switch_monitor(exe, root):
    folder = root / "切换输出"
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])
    audio_env = dict(os.environ)
    audio_env.pop("PULSE_SINK", None)
    def select_output(sink):
        sp.run(["pactl", "set-default-sink", sink], check=True, env=audio_env)
        time.sleep(.25)

    select_output("flypin_test")
    with sp.Popen([exe, folder, str(supported), "--monitor"], text=True,
                  stdin=sp.PIPE, stdout=sp.PIPE) as app:
        try:
            command(app, "READY 0 0 0")
            paint("black")
            command(app, "RECORDING", "start")
            time.sleep(.4)
            marker(800)
            select_output("flypin_second")
            command(app, "MONITOR flypin_second")
            time.sleep(.35)
            marker(1700, "black", "flypin_test")
            marker(1200, "white", "flypin_second")
            time.sleep(.4)
            total = int(command(app, "PAUSED 1 ", "pause")[2])
            command(app, f"EXPORTED {total}", "export")
            print("quit", file=app.stdin, flush=True)
            assert app.wait(timeout=5) == 0
            assert len(list(folder.glob("clip-*.mkv"))) == 1
            verify_track(folder, total//2, total, single=True)
            print("PASS automatically switched live monitor, old output excluded, one continuous clip")
        finally:
            if app.poll() is None:
                app.kill()
                app.wait(timeout=5)
            select_output("flypin_test")


def mixed_input(exe, root, mic_only=False, interrupted=False, exchange=False):
    from concurrent.futures import ThreadPoolExecutor
    folder = root / ("仅麦克风" if mic_only else "双路混录")
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])

    def attach():
        module = sp.check_output(["pactl", "load-module", "module-null-sink",
            "sink_name=flypin_mic", "rate=48000"], text=True).strip()
        time.sleep(.9)
        return module

    def pair():
        with ThreadPoolExecutor(2) as pool:
            mic = pool.submit(marker, 1200, "white", "flypin_mic")
            marker(800)
            mic.result()
        time.sleep(.25)

    device = attach()
    if interrupted:
        folder = root / "混录恢复"
        launch = [exe, folder, str(supported), "--mix"]
        with sp.Popen(launch, text=True, stdin=sp.PIPE, stdout=sp.PIPE, start_new_session=True) as app:
            try:
                command(app, "READY 0 0 0")
                paint("black")
                command(app, "RECORDING", "start")
                begin = time.monotonic()
                markers = (.5, 30, 60, 90, 120) if exchange else (.5, 30, 60)
                if exchange and os.environ.get("FLYPIN_EXCHANGE") == "lecture":
                    markers = (.5, 30, *range(60, 2701, 60))
                for offset in markers:
                    time.sleep(max(0, begin + offset - time.monotonic()))
                    assert app.poll() is None
                    pair()
                    print("long mixed marker", offset, flush=True)
                time.sleep(.6)
                # Only the parent dies. Check its actual recorder children,
                # independent of app health, before reopening the recording.
                children = {}
                for file in Path(f"/proc/{app.pid}/task").glob("*/children"):
                    for pid in file.read_text().split():
                        name = Path("/proc", pid, "comm")
                        if name.exists():
                            kind = name.read_text().strip()
                            if kind in ("ffmpeg", "pacat"):
                                children[int(pid)] = kind
                assert sorted(children.values()) == ["ffmpeg", "ffmpeg", "pacat"], children
                app.kill()
                assert app.wait(timeout=4) != 0
                for _ in range(40):
                    alive = [pid for pid in children if Path("/proc", str(pid), "exe").exists()]
                    if not alive:
                        break
                    time.sleep(.05)
                assert not alive, alive
                print("PASS parent-only kill stopped encoder, system audio reader and pacat")
            finally:
                try:
                    os.killpg(app.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
        raw, = folder.glob("*.part.mkv")
        known = sp.check_output(["ffmpeg", "-v", "error", "-i", raw, "-map", "0:v:0",
            "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-"])
        if exchange:
            import hashlib
            import json
            def digest(file):
                sha = hashlib.sha256()
                with file.open("rb") as stream:
                    for chunk in iter(lambda: stream.read(1024*1024), b""):
                        sha.update(chunk)
                return sha.hexdigest()
            assert len(known)>=markers[-1]*12, len(known)
            assert len(list(folder.glob("*.mkv")))==1
            info = dict(markers=markers, frames=len(known),
                        hashes={f.name:digest(f) for f in folder.iterdir()})
            (root/"origin.json").write_text(json.dumps(info))
            print("PASS drift source", root, info)
            return
        original = raw.read_bytes()
        assert len(known) >= 720, len(known)
        with sp.Popen(launch, text=True, stdin=sp.PIPE, stdout=sp.PIPE) as app:
            command(app, "READY 0 0 1")
            split = int(command(app, "RECOVERED 1 ", "recover")[2])
            assert split == len(known), (split, len(known))
            command(app, "NO_UNIQUE_FRAGMENT", "recover")
            command(app, "RECORDING", "start")
            time.sleep(.5)
            pair()
            total = int(command(app, "PAUSED 2 ", "pause")[2])
            command(app, f"EXPORTED {total}", "export")
            print("quit", file=app.stdin, flush=True)
            assert app.wait(timeout=5) == 0
            assert raw.read_bytes() == original
    else:
        with sp.Popen([exe, folder, str(supported), "--mic" if mic_only else "--mix"], text=True,
                      stdin=sp.PIPE, stdout=sp.PIPE) as app:
            try:
                command(app, "READY 0 0 0")
                paint("black")
                command(app, "RECORDING", "start")
                time.sleep(.4)
                pair()
                command(app, "MUTED", "mute")
                pair()
                command(app, "UNMUTED", "unmute")
                sp.run(["pactl", "unload-module", device], check=True)
                time.sleep(.85)
                marker(800)
                time.sleep(.25)
                device = attach()
                pair()
                total = int(command(app, "PAUSED 1 ", "pause")[2])
                command(app, f"EXPORTED {total}", "export")
                print("quit", file=app.stdin, flush=True)
                assert app.wait(timeout=5) == 0
            finally:
                if app.poll() is None:
                    app.kill()
                    app.wait(timeout=5)

    sp.run(["pactl", "unload-module", device], check=True)
    movie = folder / "output.mp4"
    frames = decode(movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray")
    assert len(frames) == total
    pcm = array("h", sp.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", movie,
        "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"]))
    assert abs(len(pcm) - total * 4000) <= 1024
    starts = [n for n in range(1, total) if frames[n] > 225 and frames[n-1] < 30]
    ends = [n for n in range(1, total) if frames[n] < 30 and frames[n-1] > 225]
    print("mixed frames", starts, ends)
    assert len(ends) == 4, ends
    assert len(starts) == 4, starts

    def amplitude(samples, hz):
        angle = 2 * math.pi * hz / 48000
        return round(2 * math.hypot(*(sum(v * f(i * angle) for i, v in enumerate(samples))
                                     for f in (math.cos, math.sin))) / len(samples))

    for hz in (800, 1200):
        active = [i//960 for i in range(0, len(pcm)-959, 960) if amplitude(pcm[i:i+960], hz) > 2400]
        if mic_only and hz == 800:
            assert not active, active
            continue
        edges = [i for i in active if i-1 not in active]
        tails = [i+1 for i in active if i+1 not in active]
        expected = [0, 1, 2, 3] if hz == 800 or interrupted else [0, 3]
        print(hz, "edges", edges, tails)
        assert len(edges) == len(tails) == len(expected)
        drift = [abs(k*.02 - frameset[i]/12) for times, frameset in ((edges, starts), (tails, ends))
                 for k, i in zip(times, expected, strict=True)]
        print(hz, "drift ms", [round(t*1000) for t in drift])
        assert max(drift) <= .15, drift
    for n, present in zip(starts, [True, interrupted, interrupted, True], strict=True):
        center = n * 4000 + 12000
        window = pcm[center-4800:center+4800]
        system, mic = (amplitude(window, hz) for hz in (800, 1200))
        print("mixed marker", n, "system", system, "mic", mic, "expected mic", present)
        assert (system < 100 if mic_only else 3000 < system < 7000), system
        target = 10500 if mic_only else 5250
        assert (abs(mic - target) < 1700 if present else mic < 100), mic
    if interrupted:
        assert starts[2] >= 719 and starts[3] > split
        print("PASS mixed recovery", split, total-split, "frames")
        return
    print("PASS", "mic only" if mic_only else "mixed input", "mute, disconnect, reconnect and export", total, "frames")


if len(sys.argv) == 2 or (len(sys.argv) == 3 and sys.argv[2] == "--audio"):
    with tempfile.TemporaryDirectory() as tmp:
        env = dict(os.environ, FLYPIN_XVFB_TEST="1")
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 320x160x24 -noreset -nolisten tcp",
                sys.executable, "-u", str(Path(__file__).resolve()), "--child",
                str(Path(sys.argv[1]).resolve()), *sys.argv[2:]], env=env, cwd=tmp, timeout=180, check=True)
elif len(sys.argv)==4 and sys.argv[1]=="--child" and sys.argv[3]=="--drift":
    assert os.getenv("FLYPIN_XVFB_TEST")=="1" and os.getenv("PULSE_SINK")=="flypin_test"
    assert os.environ["XDG_RUNTIME_DIR"]==os.environ["FLYPIN_AUDIO_SESSION"]+"/run"
    Path("artifacts").mkdir(exist_ok=True)
    base = Path(tempfile.mkdtemp(prefix="drift-", dir="artifacts"))
    print("EXCHANGE",base,flush=True)
    mixed_input(str(Path(sys.argv[2]).resolve()),base,interrupted=True,exchange=True)
elif len(sys.argv) == 4 and sys.argv[1] == "--child" and sys.argv[3] == "--audio" and os.getenv("FLYPIN_XVFB_TEST") == "1":
    for interrupt in (False, True):
        with_audio(sys.argv[2], Path.cwd(), interrupt)
    switch_monitor(sys.argv[2], Path.cwd())
    # Recreating the input at different phases of the mixer clock exposed
    # intermittent 20 ms holes that a single successful export missed.
    for attempt in range(3):
        mixed_input(sys.argv[2], Path.cwd() / f"reconnect-{attempt}")
    mixed_input(sys.argv[2], Path.cwd(), mic_only=True)
    mixed_input(sys.argv[2], Path.cwd(), interrupted=True)
elif len(sys.argv) == 3 and sys.argv[1] == "--child" and os.getenv("FLYPIN_XVFB_TEST") == "1":
    test(sys.argv[2], Path.cwd())
    test_active_interrupt(sys.argv[2], Path.cwd())
    early_exit(sys.argv[2], Path.cwd())
    clock_jump(sys.argv[2], Path.cwd())
    camera_end(sys.argv[2], Path.cwd())
    camera_failures(sys.argv[2], Path.cwd())
else:
    sys.exit("Pass the Linux recording fixture executable")

"""F09-15. Stop a live private FFmpeg writer while SCK supplies static pixels and real system sound."""
from array import array
from contextlib import contextmanager
import ctypes
import hashlib
import json
import math
import operator
import os
from pathlib import Path
import platform
import select
import signal
import subprocess as sp
import sys
import tempfile
import time
import wave


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def line(process, expected, command=None, timeout=22):
    if command:
        process.stdin.write(command)
        process.stdin.flush()
    if not select.select([process.stdout], [], [], timeout)[0]:
        raise TimeoutError((command, expected))
    value = process.stdout.readline().strip()
    print(value, flush=True)
    assert value == expected or value.startswith(expected+" "), (command, expected, value)
    return value.split()


def writer(worker, ffmpeg, pending):
    # No name-wide signals. Only inspect this recorder's direct children,
    # in its own process group and session, with our exact output path.
    lib = ctypes.CDLL("/usr/lib/libproc.dylib")
    def executable(pid):
        text = ctypes.create_string_buffer(4096)
        if lib.proc_pidpath(pid, text, len(text)) <= 0:
            return None
        return Path(os.fsdecode(text.value)).resolve()
    children = sp.check_output(["/usr/bin/pgrep", "-P", str(worker.pid)], text=True, timeout=3)
    pid, = (p for p in map(int, children.split()) if executable(p) == ffmpeg)
    args = sp.check_output(["/bin/ps", "-ww", "-p", str(pid), "-o", "ppid=,command="], text=True, timeout=3)
    parent, command = args.strip().split(None, 1)
    assert int(parent) == worker.pid and command.endswith(" "+str(pending)), "Unexpected FFmpeg output"
    assert all(v in command for v in ("-progress pipe:1", "-i pipe:0", "-c:v ffv1", "-c:a pcm_s16le"))
    assert worker.poll() is None and executable(pid) == ffmpeg
    assert os.getpgid(pid) == os.getsid(pid) == worker.pid
    return pid


@contextmanager
def session(args, log):
    with log.open("xb") as trace:
        worker = sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE, stderr=trace, text=True, start_new_session=True)
        try:
            yield worker
        finally:
            if worker.poll() is None:
                # The group is new and belongs exclusively to the disposable worker.
                if os.getpgid(worker.pid) == os.getsid(worker.pid) == worker.pid:
                    os.killpg(worker.pid, signal.SIGKILL)
                worker.wait(5)
            tail = log.read_text(errors="replace").splitlines()
            print("::notice title=Mac SCK worker::"+" / ".join(tail[-8:])[:960], flush=True)


def record(app, out, peer, pause):
    folder = out/"take"
    ffmpeg = app/"env/bin/ffmpeg"
    _, width, height, first_time = line(peer, "blue", timeout=8)
    cmd = [app/"env/recorder/FlyPin.Recording", folder, "False", "--mac", "0", "0", width, height,
           width, height, "--monitor", "--region", "180", "180", "320", "160"]
    with session(cmd, out/"stall.log") as worker:
        line(worker, "READY 0 0 0")
        line(worker, "RECORDING", "start\n")
        time.sleep(3 if pause else 15.5)
        source, = folder.glob("pending-*.part.mkv")
        assert source.is_file() and not source.is_symlink() and source.stat().st_size > 0
        pid = writer(worker, ffmpeg, source)
        os.kill(pid, signal.SIGSTOP)
        started = time.monotonic()
        time.sleep(.12)
        state = sp.check_output(["/bin/ps", "-p", str(pid), "-o", "state="], text=True, timeout=3)
        assert state.strip().startswith("T"), state
        print(f"::notice title=Mac SCK stop::writer={pid} state={state.strip()} size={source.stat().st_size}")
        line(worker, "INTERRUPTED", "pause\n" if pause else None)
        elapsed = time.monotonic()-started
        assert worker.wait(6) == 4 and (5 if pause else 11) <= elapsed <= 20, elapsed
        assert sp.run(["/bin/ps", "-p", str(pid), "-o", "pid="], stdout=sp.PIPE).returncode == 1
    messages = (out/"stall.log").read_text(errors="replace")
    assert "ScreenCaptureKit system audio 48000 Hz stereo" in messages
    assert ("Mac pause transfer: TimeoutException" if pause else "Encoder stalled at frame ") in messages
    original = digest(source), source.stat().st_mtime_ns
    with session(cmd, out/"resume.log") as worker:
        line(worker, "READY 0 0 1")
        first = int(line(worker, "RECOVERED 1", "recover\n")[2])
        assert first >= (20 if pause else 168), first
        _, w, h, second_time = line(peer, "green", "g", timeout=4)
        assert (w,h) == (width,height) and float(second_time) > float(first_time)
        time.sleep(.4)
        line(worker, "RECORDING", "start\n")
        time.sleep(2.5)
        total = int(line(worker, "PAUSED 2", "pause\n")[2])
        assert total-first >= 20, (first,total)
        line(worker, f"EXPORTED {total}", "export\n")
        worker.stdin.write("quit\n")
        worker.stdin.flush()
        assert worker.wait(5) == 0
    assert "ScreenCaptureKit system audio 48000 Hz stereo" in (out/"resume.log").read_text(errors="replace")
    assert original == (digest(source), source.stat().st_mtime_ns)
    return dict(delay=round(elapsed, 3), first=first, total=total, original=original)


def inspect(tool, out, result):
    first, total = result["first"], result["total"]
    folder = out/"take"
    clips = sorted(folder.glob("clip-*.mkv"))
    assert len(clips) == 2
    levels = []
    cos = [math.cos(math.tau*800*i/48000) for i in range(960)]
    sin = [math.sin(math.tau*800*i/48000) for i in range(960)]
    for path, blue, green in [(clips[0],first,0), (clips[1],0,total-first), (folder/"output.mp4",first,total-first)]:
        def decode(*args):
            return sp.check_output([tool, "-v", "error", "-nostdin", "-xerror", "-protocol_whitelist", "file",
                                    "-i", path, *args, "pipe:1"], timeout=24)
        pixels = decode("-map","0:v:0","-vf","scale=2:2:flags=area","-fps_mode","passthrough",
                        "-pix_fmt","rgb24","-f","rawvideo")
        assert len(pixels) == 12*(blue+green), (path.name, len(pixels), blue, green)
        peak = 0
        for i in range(0,len(pixels),3):
            expected = (0,0,255) if i < 12*blue else (0,255,0)
            peak = max(peak, *(abs(a-b) for a,b in zip(pixels[i:i+3],expected)))
        assert peak <= 14, (path.name, peak)
        pcm = array("h",decode("-map","0:a:0","-f","s16le"))[::2]
        cut = 4000*blue
        ranges = [(0,cut),(cut,4000*(blue+green))]
        def tone(offset):
            block = pcm[offset:offset+960]
            return round(math.hypot(sum(map(operator.mul,block,cos)),sum(map(operator.mul,block,sin)))/480)
        # Never take a Fourier window across an independent player's phase discontinuity.
        for begin, end in ranges:
            if begin == end:
                continue
            windows = [tone(i) for i in range(begin+8*960,end-9*960+1,960)]
            levels.append(dict(file=path.name, start=begin, samples=len(pcm), maxRgbError=peak,
                               min800=min(windows), low20ms=sum(v<=1200 for v in windows)))
            print("::notice title=Mac SCK audio::"+json.dumps(levels[-1]))
        if path.suffix == ".mp4":
            assert abs(len(pcm)-4000*total) <= 1024, (len(pcm),total)
        else:
            # ClipStore aligns the repaired audio before sealing the MKV.
            assert len(pcm)==4000*(blue+green), (len(pcm),blue,green)
    result["audio"] = levels
    (out/"result.json").write_text(json.dumps(result,indent=2))
    assert all(item["low20ms"] == 0 for item in levels), levels


def main():
    rid = os.environ["RID"]
    if not (__debug__ and sys.platform=="darwin" and os.geteuid()!=0 and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and sys.argv[1:] in (["idle"],["pause"])
            and rid == {"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine())):
        raise SystemExit("Expected an isolated hosted native Mac and idle or pause")
    base = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    app = base/"artifacts/checks/bin/FlyPin.Save/release"
    tools = app/"env/recorder"
    ffmpeg = app/"env/bin/ffmpeg"
    assert all(p.resolve(strict=True)==p for p in (tools/"FlyPin.Recording", tools/"FlyPin.Capture", ffmpeg))
    assert (tools/"mac-pause-fixtures.txt").read_text().splitlines()==[
        digest(tools/"FlyPin.Capture"),digest(tools/"FlyPin.Microphone")]
    route = sys.argv[1]
    out = base/"artifacts/parity"/rid/("mac-stall-"+route)
    out.mkdir(parents=True)
    src = Path(__file__).parent
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as tmp:
        player = Path(tmp)/"stall-source"
        sp.run(["xcrun","clang","-fobjc-arc","-DFLYPIN_BUFFERED_CLOCK=1","-framework","Cocoa",
                "-framework","AVFoundation",src/"mac_stall_peer.m",src/"mac_clock.m","-o",player],
               check=True, timeout=75)
        tone = Path(tmp)/"tone.wav"
        with wave.open(str(tone),"wb") as handle:
            handle.setparams((1,2,48000,0,"NONE",""))
            handle.writeframes(array("h",(round(9000*math.sin(math.tau*i/60)) for i in range(60))).tobytes()*48000)
        with session([player,tone], out/"player.log") as peer:
            result = record(app,out,peer,route=="pause")
            peer.stdin.close()
            assert peer.wait(5)==0
    print("::notice title=Mac SCK recovery::"+json.dumps(result))
    inspect(ffmpeg,out,result)
    print(f"::notice title=Mac SCK stall::PASS {rid} {route} {result['delay']}s "
          f"{result['first']}+{result['total']-result['first']} original unchanged")


if __name__ == "__main__":
    main()

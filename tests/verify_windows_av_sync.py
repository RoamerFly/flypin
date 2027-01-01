"""Compare gdigrab video changes and synthetic microphone edges in the exported file."""
import argparse
from array import array
from concurrent.futures import ThreadPoolExecutor
import ctypes
import math
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
import tkinter as tk
import uuid

from verify_recording_matrix import env, hashes, install_encoder
from verify_windows_encoder_loss import stop_test_encoder


def measure(tool, path, frames, start, end, expected, dispatch, partial=False):
    def decode(*options):
        strict = [] if partial else ["-xerror"]
        return sp.check_output([tool, "-nostdin", "-v", "error", *strict, "-i", path, *options], timeout=45)

    raw = decode("-vf", "scale=1:1,format=rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
    video = [g > b for g,b in zip(raw[1::3], raw[2::3])]
    assert len(video) == frames and all(abs(g-b)>90 for g,b in zip(raw[1::3],raw[2::3]))
    pcm = array("h",decode("-vn", "-ar", "48000", "-ac", "1", "-f", "s16le", "-"))
    if not partial:
        assert abs(len(pcm)-frames*4000) <= 1024, (len(pcm), frames)
    # Restrict analysis to this segment, excluding encoder padding at the endpoints.
    phase = math.tau * 1200 / 48000
    tables = [[f(i*phase) for i in range(960)] for f in (math.sin,math.cos)]
    active = []
    for index in range(start*4000,min(len(pcm),end*4000)-959,960):
        block = pcm[index:index+960]
        active.append(math.hypot(*(sum(x*y for x,y in zip(block,t)) for t in tables)) > 3000*480)

    def edges(flags, rate):
        return [(i/rate, flags[i]) for i in range(1,len(flags))
                if flags[i] != flags[i-1] and .4 < i/rate < (end-start)/12-.4]

    picture = edges(video[start:end],12)
    sound = edges(active,50)
    print(path.name, "frames", start, end, "video", picture, "mic", sound)
    assert [state for _,state in picture] == [state for _,state in sound] == expected
    delta = [round(1000*(a-v),1) for (a,_),(v,_) in zip(sound,picture)]
    print("audio minus video ms", delta)
    print("video / mic minus dispatch ms",
          [(round(1000*(v-t)),round(1000*(a-t))) for (v,_),(a,_),t in zip(picture,sound,dispatch)])
    return delta, video[start:end], sound


def verify(recorder, spacing, pip, interrupt):
    ctypes.windll.user32.SetProcessDPIAware()
    marker = uuid.uuid4().hex
    scene = tk.Tk()
    scene.title("FlyPin-Sync-"+marker)
    scene.geometry("400x220+60+60")
    scene.overrideredirect(True)
    scene.configure(bg="green")
    scene.update()
    with tempfile.TemporaryDirectory(prefix="FlyPin-Sync-") as tmp:
        app = Path(tmp) / "同步 测试"
        if interrupt:
            shutil.copytree(interrupt, app, ignore=shutil.ignore_patterns("env"))
        shutil.copytree(recorder, app / "env/recorder")
        tool = install_encoder(app)
        root = Path(tmp) / "恢复 目录"
        folder = root / (".FlyPin-"+"a"*32)
        folder.mkdir(parents=True)
        camera = ["--pip", "0", "--camera", "fixture"] if pip else []
        args = [app/"env/recorder/FlyPin.Recording.exe", folder, "False", "--windows-pattern",
                "--mix", *camera, "--region", "0", "0", "320", "160"]
        parts = []
        with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                text=True, env=dict(env, FLYPIN_TEST_SYNC_WINDOW=marker, FLYPIN_XVFB_CAMERA=str(int(pip)),
                                    FLYPIN_CAMERA_DROP="0")) as proc:
            def expect(reply, command=None):
                if command:
                    print(command, file=proc.stdin, flush=True)
                line = reader.submit(proc.stdout.readline).result(20).split()
                assert line and line[0] == reply, (reply,line)
                return line
            try:
                expect("READY")
                on = True
                for count in (5, 7):
                    before = time.monotonic()
                    expect("RECORDING", "start")
                    started = time.monotonic()
                    print("start acknowledgement ms", round(1000*(started-before)))
                    expected = []
                    dispatch = []
                    for n in range(count):
                        # Vary phase relative to both the 12 fps and the 50 Hz clocks.
                        deadline = started+1+n*(spacing+.031)
                        while (left := deadline-time.monotonic()) > 0:
                            scene.update()
                            time.sleep(min(left,.1))
                        on = not on
                        when = time.monotonic()
                        scene.configure(bg="green" if on else "blue")
                        scene.update()
                        expect("UNMUTED" if on else "MUTED", "unmute" if on else "mute")
                        assert time.monotonic()-when < .05, "marker dispatch stalled"
                        dispatch.append(when-started)
                        expected.append(on)
                    time.sleep(1.2)
                    elapsed = time.monotonic()-started
                    if interrupt and count == 7:
                        partial = stop_test_encoder(proc, tool, folder)
                        expect("INTERRUPTED")
                        assert proc.wait(timeout=5) == 4
                        frames = sp.check_output([tool, "-v", "error", "-nostdin", "-i", partial,
                            "-vf", "scale=1:1,format=gray", "-fps_mode", "passthrough",
                            "-f", "rawvideo", "-"], timeout=30)
                        parts.append((parts[-1][0]+len(frames),expected,dispatch))
                        break
                    reply = expect("PAUSED","pause")
                    print("elapsed since start acknowledgement",round(elapsed,3),"backend",*reply)
                    parts.append((int(reply[2]),expected,dispatch))
                    time.sleep(.4)
                if not interrupt:
                    expect("EXPORTED","export")
                    proc.communicate("quit\n",timeout=10)
                    assert proc.returncode == 0
            finally:
                scene.destroy()
                if proc.poll() is None:
                    proc.kill()
        if interrupt:
            original = hashes(folder)
            sp.run([app/"FlyPin.Save.exe","--recovery-smoke",root],env=env,timeout=60,check=True)
            movie, = root.glob("*.mp4")
            assert hashes(folder) == original and set(root.iterdir()) == {folder,movie}
        else:
            movie = folder/"output.mp4"
        first = 0
        errors = []
        for index,(last,expected,dispatch) in enumerate(parts):
            interrupted = interrupt is not None and index == 1
            if interrupted:
                clip = partial
            else:
                clip, = folder.glob(f"clip-{index:06}-*.mkv")
            if pip:
                # A moving lower-right overlay must still be present in both clips.
                corner = sp.check_output([tool, "-v", "error", "-nostdin", "-i", clip, "-vf",
                    "crop=40:32:272:124,scale=1:1,format=rgb24", "-f", "rawvideo", "-"], timeout=30)
                assert sum(red > 30 for red in corner[::3]) > (last-first)//2
            sealed, states, edges = measure(tool,clip,last-first,0,last-first,expected,dispatch,interrupted)
            exported, images, sound = measure(tool,movie,parts[-1][0],first,last,expected,dispatch)
            assert states == images
            assert all(abs(a-b)<=.0201 for (a,_),(b,_) in zip(edges,sound,strict=True))
            assert all(abs(a-b)<=20.1 for a,b in zip(sealed,exported))
            errors.extend(exported)
            first = last
        print("maximum absolute offset ms",max(map(abs,errors)),"spread ms",max(errors)-min(errors))
        assert max(map(abs,errors)) <= 1000/12+20
        print("PASS 12 matched microphone and video edges, pause/resume, source clips and MP4")


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        sys.exit("Use Windows Python with assertions enabled")
    parser = argparse.ArgumentParser()
    parser.add_argument("recorder", type=Path)
    parser.add_argument("--spacing", type=float, default=1.0)
    parser.add_argument("--pip", action="store_true")
    parser.add_argument("--interrupt",type=Path,metavar="EDITOR")
    options = parser.parse_args()
    if not .6 <= options.spacing <= 60:
        parser.error("--spacing must be between 0.6 and 60 seconds")
    verify(options.recorder, options.spacing, options.pip, options.interrupt)

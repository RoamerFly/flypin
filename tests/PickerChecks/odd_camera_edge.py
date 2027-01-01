"""Check the visible and padded right/bottom camera edges without opening a device."""
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import shutil
import socket
import subprocess as sp
import sys
import tempfile
import threading
import time

repo = Path(__file__).resolve().parents[2]
win = sys.platform == "win32"
mac = sys.platform == "darwin"
x11 = sys.argv[1:] == ["--x11-pattern"]
assert __debug__ and (win or mac or sys.platform == "linux")
if x11:
    assert sys.platform == "linux" and "xvfb-run." in os.environ["XAUTHORITY"]
if win:
    home = repo / "artifacts/verification/restore101/odd-camera-fixed-win"
    proof = home / "results"
else:
    assert os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
    if mac:
        home = repo / "artifacts/checks/bin/FlyPin.Save/release"
        proof = repo / "artifacts/parity" / os.environ["RID"] / "capture-retake"
        assert b"FLYPIN_TEST_CAMERA_SHAPE" in (home/"env/recorder/FlyPin.Camera").read_bytes()
    else:
        home = Path(tempfile.mkdtemp(dir=os.environ["RUNNER_TEMP"]))
        proof = repo / "artifacts/parity/wayland-input/odd-camera"
        shutil.copytree(repo / "artifacts/focus/bin/FlyPin.Recording/release", home / "env/recorder")
        (home / "env/bin").mkdir()
        shutil.copy2(shutil.which("ffmpeg"), home / "env/bin/ffmpeg")
proof.mkdir(parents=True, exist_ok=False)
worker = home / "env/recorder" / ("FlyPin.Recording.exe" if win else "FlyPin.Recording")
ff = home / "env/bin" / ("ffmpeg.exe" if win else "ffmpeg")
env = dict(os.environ, FLYPIN_XVFB_TEST="1", FLYPIN_XVFB_CAMERA="1", FLYPIN_TEST_CAMERA_SHAPE="wide")
for k in ("FLYPIN_TEST_SYNC_WINDOW", "CLOCK_CAMERA_DROP", "FLYPIN_CAMERA_DROP"):
    env.pop(k, None)
if mac:
    (proof/"frame-id").write_text("42")
    env.update(FLYPIN_CHECK_INCREMENT="capture-retake", FLYPIN_ODD_CAMERA="1")
elif not win:
    env.update(HOME=str(home), TMPDIR=str(home), XDG_RUNTIME_DIR=str(home))


def feed(server, width, height):
    try:
        with server, server.accept()[0] as conn:
            frame = bytes([0, 128, 0, 255]) * width * height
            while True:
                conn.sendall(frame)
                time.sleep(1/12)
    except (BrokenPipeError, ConnectionResetError):
        pass


def verify(movie, count, width, height):
    data = sp.check_output([ff, "-nostdin", "-v", "error", "-xerror", "-i", movie,
                            "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"], timeout=15)
    w, h = width + width % 2, height + height % 2
    assert len(data) == count*w*h*3 and count >= 6, (movie, count, len(data))
    for i in range(count):
        # Probe the original corner and the encoded padding, plus each edge
        # independently. Stay away from the inside chroma transition.
        for x, y in ((width-1, height-1), (width-1, height-20), (width-35, height-1),
                     (w-1, h-1), (w-1, height-20), (width-35, h-1), (width-85, height-20), (width-35, height-50)):
            p = ((i*h+y)*w+x)*3
            r, g, b = data[p:p+3]
            red = x >= width-78 and y >= height-44
            is_camera = r > 180 and max(g,b) < 70
            assert is_camera == red, (movie, i, x, y, r, g, b)
            if not red and not (mac or x11):
                assert g > 85 and max(r,b) < 70, (movie, i, x, y, r, g, b)


def record(width, height):
    name = f"odd-{width}x{height}"
    session = home / name
    assert not session.exists()
    args = ["--windows-pattern"]
    portal = not (win or mac or x11)
    if mac:
        args = ["--mac","0","0","960","540","960","540"]
    elif x11:
        args = []
    elif portal:
        path = Path(tempfile.mkdtemp(prefix="flypin-window-", dir=home)) / "v"
        server = socket.socket(socket.AF_UNIX)
        server.bind(str(path))
        server.listen()
        threading.Thread(target=feed, args=(server,width,height), daemon=True).start()
        args = ["--portal-window", str(path)]
    start = "40" if mac else "0"
    cmd = [worker, session, "False", *args, "--pip", "0", "--camera", "av:b25l" if mac else "fixture",
           "--region", start, start, str(width), str(height)]
    with ThreadPoolExecutor(1) as pool, (proof/(name+".log")).open("wb") as log, sp.Popen(
            cmd, cwd=home, env=env, text=True, stdin=sp.PIPE, stdout=sp.PIPE, stderr=log) as proc:
        def expect(prefix, command=None):
            if command:
                print(command, file=proc.stdin, flush=True)
            value = pool.submit(proc.stdout.readline).result(timeout=20).strip()
            assert value.startswith(prefix), (name, command, value, prefix)
            return value
        try:
            expect("READY 0 0 0")
            if portal:
                expect("CAMERA_READY", "start-camera")
            expect("RECORDING", "commit" if portal else "start")
            time.sleep(1.1)
            n = int(expect("PAUSED 1 ", "pause").split()[2])
            expect("EXPORTED "+str(n), "export")
            print("quit", file=proc.stdin, flush=True)
            assert proc.wait(timeout=8) == 0
        finally:
            if proc.poll() is None:
                proc.kill()
    clip, = session.glob("clip-*.mkv")
    for movie in (clip, session/"output.mp4"):
        verify(shutil.copy2(movie, proof/(name+movie.suffix)), n, width, height)
    return f"{name} {n} frames: bottom right camera and padded edges, clip and MP4"


with (proof/"checks.txt").open("w") as log:
    for width, height in ((321,181), (321,180), (320,181)):
        result = record(width,height)
        print("::notice::"+result, flush=True)
        print(result, file=log, flush=True)
    print("PASS", file=log)

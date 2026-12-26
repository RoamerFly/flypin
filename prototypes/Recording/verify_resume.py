"""Exercise a fresh private test display and kill the paused client."""
from pathlib import Path
import os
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


if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory() as tmp:
        env = dict(os.environ, FLYPIN_XVFB_TEST="1")
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 320x160x24 -noreset -nolisten tcp",
                sys.executable, "-u", str(Path(__file__).resolve()), "--child",
                str(Path(sys.argv[1]).resolve())], env=env, cwd=tmp, timeout=45, check=True)
elif len(sys.argv) == 3 and sys.argv[1] == "--child" and os.getenv("FLYPIN_XVFB_TEST") == "1":
    test(sys.argv[2], Path.cwd())
    test_active_interrupt(sys.argv[2], Path.cwd())
else:
    sys.exit("Pass the Linux recording fixture executable")

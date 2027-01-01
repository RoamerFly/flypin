"""F09-15. Suspend only a private Xvfb fixture's own active FFmpeg writer."""
from pathlib import Path
import os
import select
import signal
import subprocess as sp
import sys
import tempfile
import time


def reply(worker, expected, command=None):
    if command:
        print(command, file=worker.stdin, flush=True)
    assert select.select([worker.stdout], [], [], 21)[0], (command, "timeout")
    line = worker.stdout.readline().strip()
    print(line, flush=True)
    assert line.startswith(expected), (line, expected)
    return line.split()


def encoder(worker, pending):
    # .NET may start the writer from a background thread. Pin its identity
    # with a pidfd, then check parent, executable, output file and session.
    children = set()
    for path in Path(f"/proc/{worker.pid}/task").glob("*/children"):
        try:
            children.update(path.read_text().split())
        except FileNotFoundError:
            pass
    pid, = map(int, children)
    fd = os.pidfd_open(pid)
    proc = Path(f"/proc/{pid}")
    args = (proc / "cmdline").read_bytes().split(b"\0")
    assert os.getsid(pid) == worker.pid and (proc / "exe").resolve().name == "ffmpeg"
    assert f"PPid:\t{worker.pid}" in (proc / "status").read_text().splitlines()
    assert b"-progress" in args and b"x11grab" in args and os.fsencode(pending) == args[-2]
    return fd


def decode(path):
    return sp.check_output(["ffmpeg", "-v", "error", "-i", path, "-fps_mode", "passthrough",
                            "-vf", "scale=1:1", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"])


def test(exe, pause):
    folder = Path.cwd() / ("pause" if pause else "idle")
    supported = b"strip_fps" in sp.check_output(["ffmpeg", "-hide_banner", "-h", "filter=setpts"])

    def launch():
        return sp.Popen([exe, folder, str(supported)], stdin=sp.PIPE, stdout=sp.PIPE,
                        text=True, start_new_session=True)

    def paint(color):
        sp.run(["xsetroot", "-solid", color], check=True)
        time.sleep(.15)

    paint("#0000ff")
    worker = launch()
    fd = None
    try:
        reply(worker, "READY 0 0 0")
        reply(worker, "RECORDING", "start")
        time.sleep(2 if pause else 15)  # Static content exceeds the stall deadline.
        source, = folder.glob("pending-*.part.mkv")
        fd = encoder(worker, source)
        if not pause:
            signal.pidfd_send_signal(fd, signal.SIGSTOP)
            time.sleep(1)
            before = source.stat().st_size
            signal.pidfd_send_signal(fd, signal.SIGCONT)
            time.sleep(2)
            assert source.stat().st_size > before and worker.poll() is None
        signal.pidfd_send_signal(fd, signal.SIGSTOP)
        start = time.monotonic()
        reply(worker, "INTERRUPTED", "pause" if pause else None)
        elapsed = time.monotonic() - start
        assert (7 if pause else 11) <= elapsed <= 20, elapsed
        assert worker.wait(5) == 4 and select.select([fd], [], [], 1)[0]
        original = source.read_bytes(), source.stat().st_mtime_ns
        expected = decode(source)
        assert len(expected) >= 3 * (12 if pause else 150)
        worker = launch()
        reply(worker, "READY 0 0 1")
        first = int(reply(worker, "RECOVERED 1 ", "recover")[2])
        assert first * 3 == len(expected)
        paint("#00ff00")
        reply(worker, "RECORDING", "start")
        time.sleep(1.6)
        total = int(reply(worker, "PAUSED 2 ", "pause")[2])
        assert total >= first + 12
        reply(worker, f"EXPORTED {total}", "export")
        print("quit", file=worker.stdin, flush=True)
        assert worker.wait(5) == 0
        assert original == (source.read_bytes(), source.stat().st_mtime_ns)
        frames = decode(folder / "output.mp4")
        assert len(frames) == 3 * total
        for i in range(total):
            color = (0, 0, 255) if i < first else (0, 255, 0)
            assert max(abs(a-b) for a, b in zip(frames[3*i:3*i+3], color)) <= 12, i
        print(f"PASS stall pause={pause} delay={elapsed:.2f}s recovered={first} appended={total-first} original intact")
    finally:
        if fd is not None:
            if not select.select([fd], [], [], 0)[0]:
                try:
                    signal.pidfd_send_signal(fd, signal.SIGKILL)
                except ProcessLookupError:
                    pass
            os.close(fd)
        if worker.poll() is None:
            worker.kill()
            worker.wait(5)


if __name__ == "__main__":
    if len(sys.argv) == 2:
        with tempfile.TemporaryDirectory() as tmp:
            env = dict(os.environ, FLYPIN_XVFB_TEST="1")
            env.pop("WAYLAND_DISPLAY", None)
            sp.run(["xvfb-run", "-a", "-s", "-screen 0 320x160x24 -noreset -nolisten tcp",
                    sys.executable, "-u", Path(__file__).resolve(), "--child", Path(sys.argv[1]).resolve()],
                   env=env, cwd=tmp, timeout=115, check=True)
    else:
        assert sys.argv[1] == "--child" and os.getenv("FLYPIN_XVFB_TEST") == "1"
        assert Path(os.environ["XAUTHORITY"]).parent.name.startswith("xvfb-run.")
        for pause in (False, True):
            test(sys.argv[2], pause)

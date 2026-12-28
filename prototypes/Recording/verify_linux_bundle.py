"""Exercise installed, portable or extracted AppImage files in a disposable Xvfb container."""
import ctypes as c
from array import array
from concurrent.futures import ThreadPoolExecutor
import math
import os
from contextlib import contextmanager
from pathlib import Path
import platform
import select
import shutil
import subprocess as sp
import sys
import tempfile
import time


@contextmanager
def color_window():
    x = c.CDLL("libX11.so.6")
    x.XOpenDisplay.restype = c.c_void_p
    display = c.c_void_p(x.XOpenDisplay(None))
    if not display:
        raise RuntimeError("Expected a private X display")
    try:
        window = x.XCreateSimpleWindow(display, x.XDefaultRootWindow(display),
                                       0, 0, 320, 160, 0, 0, 0)
        x.XMapRaised(display, window)

        def paint(rgb):
            x.XSetWindowBackground(display, window, rgb)
            x.XClearWindow(display, window)
            x.XSync(display, 0)
            time.sleep(.15)

        yield paint
    finally:
        x.XCloseDisplay(display)


def verify_sound(encoder, movie, first, total):
    pcm = array("h", sp.check_output([encoder, "-nostdin", "-v", "error", "-xerror",
                "-i", movie, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"], timeout=15))
    if abs(len(pcm) - total * 4000) > 1024:
        raise RuntimeError("AAC duration mismatch")
    for start, stop in ((0, first), (first, total)):
        levels = [0., 0., 0.]
        for offset in range(start * 4000, min(stop * 4000, len(pcm)) - 4800 + 1, 4800):
            chunk = pcm[offset:offset+4800]
            for i, hz in enumerate((800, 1200, 1600)):
                power = math.hypot(*(sum(x * f(2*math.pi*hz*j/48000) for j, x in enumerate(chunk))
                                     for f in (math.sin, math.cos))) / 2400
                levels[i] = max(levels[i], round(power))
        if min(levels[:2]) < 2500 or levels[2] > 250:
            raise RuntimeError(f"Unexpected system/mic/paused amplitudes {levels}")
        print("PASS system/mic/paused amplitudes", levels, flush=True)


def verify_movie(encoder, folder, first, total, mix, env):
    raw = sp.check_output([encoder, "-nostdin", "-v", "error", "-xerror", "-i", folder/"output.mp4",
                           "-fps_mode", "passthrough", "-vf", "scale=1:1,format=rgb24",
                           "-f", "rawvideo", "-"], env=env, timeout=12)
    if len(raw) != total * 3:
        raise RuntimeError("Frame count mismatch")
    for index, (r, g, b) in enumerate(zip(raw[::3], raw[1::3], raw[2::3])):
        active, other = (g, b) if index < first else (b, g)
        if active < 235 or max(r, other) > 20:
            raise RuntimeError(f"Unexpected frame {index}: {r}, {g}, {b}")
    if mix:
        verify_sound(encoder, folder / "output.mp4", first, total)
    print("PASS MP4 green/blue, no paused red",
          first, total - first, flush=True)


def restore(root, binary, saved, mix):
    first, total = map(int, (saved / "frames").read_text().split())
    folder = root / "跨版本 恢复"
    shutil.copytree(saved, folder)
    env = dict(HOME=str(root), PATH="/nonexistent", LANG="C.UTF-8", LD_BIND_NOW="1")
    run = sp.run([binary / "env/recorder/FlyPin.Recording", folder, "False", "--restore"],
                 input="export\nquit\n", text=True, stdout=sp.PIPE, check=True, env=env, timeout=30)
    if run.stdout.splitlines() != [f"READY 2 {total} 0", f"EXPORTED {total}"]:
        raise RuntimeError(run.stdout)
    for original in saved.iterdir():
        if original.read_bytes() != (folder / original.name).read_bytes():
            raise RuntimeError("Restore changed " + original.name)
    verify_movie(binary / "env/bin/ffmpeg", folder, first, total, mix, env)


def check(root, binary, mix):
    if mix:
        session = os.environ.get("FLYPIN_AUDIO_SESSION", "")
        if (not session.startswith("/tmp/flypin-audio-") or
                os.getenv("PULSE_SERVER") != f"unix:{session}/run/pulse/native"):
            raise RuntimeError("Expected isolated PipeWire fixture")
        sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Save"))
        from verify_toolbar_audio import tone

    def record():
        if mix:
            time.sleep(.35)
            with ThreadPoolExecutor(2) as pool:
                mic = pool.submit(tone, 1200, "flypin_mic")
                tone(800, "flypin_test")
                mic.result()
            time.sleep(.45)
        else:
            time.sleep(1.3)

    encoder = binary / "env/bin/ffmpeg"
    recorder = binary / "env/recorder/FlyPin.Recording"
    env = dict(os.environ, HOME=str(root), XDG_DATA_HOME=str(root / "data"),
               XDG_SESSION_TYPE="x11", LD_BIND_NOW="1")
    print(platform.libc_ver(), flush=True)
    sp.run([sys.executable, Path(__file__).with_name("verify_guard.py"),
            binary / "env/bin/flypin-capture-guard"], check=True, env=env, timeout=15)
    editor = sp.Popen([binary / "FlyPin.Save"], env=env, cwd=root)
    try:
        sp.run(["xdotool", "search", "--sync", "--onlyvisible", "--pid", str(editor.pid),
                "--name", "保存图片"], check=True, timeout=20, env=env)
        folder = root / "测试 录屏"
        args = [recorder, folder, "False", "--x11"]
        if mix:
            args.append("--mix")
        with color_window() as paint, sp.Popen(
                args, env=env if mix else dict(env, PATH="/nonexistent"),
                text=True, stdin=sp.PIPE, stdout=sp.PIPE, cwd=root) as app:
            def command(value, expected):
                if value:
                    print(value, file=app.stdin, flush=True)
                if not select.select([app.stdout], [], [], 12)[0]:
                    raise TimeoutError(expected)
                line = app.stdout.readline().strip()
                if not line.startswith(expected):
                    raise RuntimeError((expected, line))
                return line

            try:
                command(None, "READY 0 0 0")
                paint(0x00FF00)
                command("start", "RECORDING")
                record()
                first = int(command("pause", "PAUSED 1 ").split()[2])
                paint(0xFF0000)
                if mix:
                    tone(1600, "flypin_test")
                time.sleep(.5)
                paint(0x0000FF)
                command("start", "RECORDING")
                record()
                total = int(command("pause", "PAUSED 2 ").split()[2])
                if command("export", "EXPORTED ") != f"EXPORTED {total}":
                    raise RuntimeError("Exported frame count mismatch")
                print("quit", file=app.stdin, flush=True)
                if app.wait(5) or first < 12 or total - first < 12:
                    raise RuntimeError("Incomplete recording")
            finally:
                if app.poll() is None:
                    app.kill()
        if editor.poll() is not None:
            raise RuntimeError("Editor exited while recording")
        verify_movie(encoder, folder, first, total, mix, env)
        if session := os.getenv("FLYPIN_TEST_SESSION_OUT"):
            saved = Path(session)
            saved.mkdir()
            for name in ("format.txt", "size.txt"):
                shutil.copyfile(folder / name, saved / name)
            for clip in folder.glob("clip-*.mkv"):
                shutil.copyfile(clip, saved / clip.name)
            (saved / "frames").write_text(f"{first} {total}")
        print("PASS visible editor, offline X11 recording", flush=True)
    finally:
        if editor.poll() is None:
            editor.terminate()
            editor.wait(8)


if __name__ == "__main__":
    if len(sys.argv) < 2 or sys.argv[2:] not in ([], ["--mix"]):
        raise SystemExit("usage: verify_linux_bundle.py APPIMAGE_OR_BINARY_DIRECTORY [--mix]")
    if os.geteuid() == 0 or not os.getenv("DISPLAY") or os.getenv("FLYPIN_CONTAINER_TEST") != "1":
        raise RuntimeError("Use an unprivileged disposable Xvfb container")
    with tempfile.TemporaryDirectory() as tmp:
        binary = Path(sys.argv[1]).resolve(strict=True)
        if not binary.is_dir():
            sp.run([binary, "--appimage-extract"], cwd=tmp, stdout=sp.DEVNULL, check=True, timeout=60)
            binary = Path(tmp) / "squashfs-root/usr/bin"
        mix = sys.argv[2:] == ["--mix"]
        if saved := os.getenv("FLYPIN_TEST_SESSION_IN"):
            restore(Path(tmp), binary, Path(saved), mix)
        else:
            check(Path(tmp), binary, mix)

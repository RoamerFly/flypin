"""Run a dedicated FlyPin.Save depth probe on two private Xvfb servers."""
import ctypes as c
import json
import os
from pathlib import Path
import pwd
import re
import secrets
import shutil
import signal
import struct
import subprocess as sp
import sys
import tempfile

X, Y, W, H = 20, 20, 101, 77  # Odd width exercises padding in the 16-bit XImage.
RGB = [(255, 0, 0), (0, 255, 0), (0, 0, 255)]


class XColor(c.Structure):
    _fields_ = [("pixel", c.c_ulong), ("red", c.c_ushort), ("green", c.c_ushort),
                ("blue", c.c_ushort), ("flags", c.c_ubyte), ("pad", c.c_ubyte)]


def draw(x, display, depth, title):
    ptr, xid, num, size = c.c_void_p, c.c_ulong, c.c_int, c.c_uint

    def bind(name, result, *args):
        func = getattr(x, name)
        func.restype, func.argtypes = result, (ptr, *args)
        return func

    screen = bind("XDefaultScreen", num)(display)
    if bind("XDefaultDepth", num, num)(display, screen) != depth:
        raise RuntimeError("Unexpected Xvfb depth")
    root = bind("XDefaultRootWindow", xid)(display)
    cmap = bind("XDefaultColormap", xid, num)(display, screen)
    window = bind("XCreateSimpleWindow", xid, xid, num, num, size, size, size, xid, xid)(
        display, root, X, Y, W, H, 0, 0, 0)
    bind("XStoreName", num, xid, c.c_char_p)(display, window, title.encode())
    # Keep the stripes as the window's backing background across XComposite redirection.
    pixmap = bind("XCreatePixmap", xid, xid, size, size, size)(display, window, W, H, depth)
    gc = bind("XCreateGC", ptr, xid, xid, ptr)(display, pixmap, 0, None)
    allocate = bind("XAllocColor", num, xid, c.POINTER(XColor))
    foreground = bind("XSetForeground", num, ptr, xid)
    fill = bind("XFillRectangle", num, xid, ptr, num, num, size, size)
    for i, (r, g, b) in enumerate(RGB):
        color = XColor(0, r * 257, g * 257, b * 257, 7, 0)
        if not allocate(display, cmap, c.byref(color)):
            raise RuntimeError("XAllocColor failed")
        foreground(display, gc, color.pixel)
        start = W * i // 3
        fill(display, pixmap, gc, start, 0, W * (i + 1) // 3 - start, H)
    bind("XFreeGC", num, ptr)(display, gc)
    bind("XSetWindowBackgroundPixmap", num, xid, xid)(display, window, pixmap)
    bind("XMapRaised", num, xid)(display, window)
    bind("XClearWindow", num, xid)(display, window)
    bind("XSync", num, num)(display, 0)


def worker(exe, title):
    def expire(*_):
        raise TimeoutError("Worker window list timed out")

    with sp.Popen([exe, "--test-worker"], stdin=sp.PIPE, stdout=sp.PIPE) as proc:
        try:
            signal.signal(signal.SIGALRM, expire)
            signal.alarm(8)
            length, = struct.unpack("<i", proc.stdout.read(4))
            if not 2 <= length <= 4194304:
                raise RuntimeError(f"Invalid window list length {length}")
            labels = json.loads(proc.stdout.read(length))
            signal.alarm(0)
            index, = (i for i, label in enumerate(labels) if label.startswith(title + " "))
            payload, _ = proc.communicate(f"{index}\nframe\n".encode(), timeout=8)
            if proc.returncode or len(payload) != 8 + W * H * 4 or struct.unpack_from("<ii", payload) != (W, H):
                raise RuntimeError(f"Bad XComposite frame, exit={proc.returncode} bytes={len(payload)}")
            samples = []
            for sixth in (1, 3, 5):
                offset = 8 + 4 * ((H // 2) * W + W * sixth // 6)
                samples.append(tuple(payload[offset:offset+3][::-1]))  # BGRX to RGB
            if samples != RGB:
                raise RuntimeError(f"XComposite RGB mismatch {samples}")
            print("PASS XComposite", W, H, samples)
        finally:
            signal.alarm(0)
            if proc.poll() is None:
                proc.kill()


def private(depth):
    home = Path.cwd()
    if not (home.parent == Path("/tmp") and home.name.startswith("fp-depth-") and home == Path.home()
            and os.environ.get("XAUTHORITY") == str(home / f"auth-{depth}")
            and re.fullmatch(r":[1-9]\d+", os.environ.get("DISPLAY", ""))
            and "WAYLAND_DISPLAY" not in os.environ):
        raise RuntimeError("Refusing to use a non-fixture display")
    exe = home / "editor/FlyPin.Save"
    x = c.CDLL("libX11.so.6")
    x.XOpenDisplay.argtypes, x.XOpenDisplay.restype = [c.c_char_p], c.c_void_p
    x.XCloseDisplay.argtypes = [c.c_void_p]
    display = x.XOpenDisplay(None)
    if not display:
        raise RuntimeError("Cannot open private Xvfb")
    try:
        title = "FlyPin-depth-" + secrets.token_hex(8)
        draw(x, display, depth, title)
        print("Xvfb", os.environ["DISPLAY"], "depth", depth)
        result = sp.run([exe, "--test-depth", *map(str, (X, Y, W, H))], stdout=sp.PIPE,
                        stdin=sp.DEVNULL, text=True, timeout=12)
        print(result.stdout.strip())
        worker(exe, title)
        if result.returncode or "PASS root" not in result.stdout:
            raise RuntimeError(f"Root probe failed with exit {result.returncode}")
    finally:
        x.XCloseDisplay(display)


def run(exe):
    if not exe.is_absolute() or exe.name != "FlyPin.Save" or not exe.is_file():
        raise ValueError("Pass the absolute path of the published Linux test FlyPin.Save")
    with tempfile.TemporaryDirectory(prefix="fp-depth-", dir="/tmp") as directory:
        home = Path(directory)
        shutil.copytree(exe.parent, home / "editor")
        (home / "editor/FlyPin.Save").chmod(0o755)
        user = pwd.getpwuid(os.getuid()).pw_name
        env = dict(HOME=directory, PATH="/usr/bin:/bin", LANG="C.UTF-8", USER=user, LOGNAME=user,
                   XDG_SESSION_TYPE="x11", DOTNET_EnableDiagnostics="0", FLYPIN_DEPTH_FIXTURE="1")
        for key in ("TMPDIR", "XDG_RUNTIME_DIR", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME"):
            folder = home / key.lower()
            folder.mkdir(mode=0o700)
            env[key] = str(folder)
        failed = []
        for depth in (16, 30):
            auth = home / f"auth-{depth}"
            auth.touch(mode=0o600)
            cmd = ["xvfb-run", "-a", "-n", str(500 + secrets.randbelow(2000)), "-f", auth,
                   "-s", f"-screen 0 640x480x{depth} -cc 4 +extension Composite -nolisten tcp",
                   sys.executable, "-Bu", Path(__file__).resolve(), "--private", str(depth)]
            if sp.run(cmd, cwd=home, env=env, timeout=40).returncode:
                failed.append(depth)
        if failed:
            raise SystemExit(f"Failed X11 depths: {failed}")


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--private" and sys.argv[2] in ("16", "30"):
        private(int(sys.argv[2]))
    elif len(sys.argv) == 2:
        run(Path(sys.argv[1]))
    else:
        raise SystemExit("Usage: python3 -Bu x11_depth.py /absolute/path/to/FlyPin.Save")

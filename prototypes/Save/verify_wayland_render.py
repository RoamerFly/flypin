"""Observe the native Wayland editor from the outer, isolated Xvfb display."""
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import time

from PIL import Image, ImageGrab


def verify(exe, root):
    display = os.environ["DISPLAY"]
    env = dict(os.environ, HOME=str(root), XDG_RUNTIME_DIR=str(root), XDG_DATA_HOME=str(root),
               XDG_CACHE_HOME=str(root), XDG_SESSION_TYPE="wayland")
    socket = "flypin-render"
    weston = sp.Popen(["weston", "--backend=x11-backend.so", "--renderer=pixman",
                       "--width=1280", "--height=800", "--no-config", "--socket=" + socket,
                       "--idle-time=0"], env=env)
    try:
        for _ in range(100):
            if (root / socket).is_socket():
                break
            time.sleep(.05)
        else:
            raise RuntimeError("Weston did not start")
        del env["DISPLAY"]
        env["WAYLAND_DISPLAY"] = socket
        sample = root / "双色.png"
        pattern = Image.new("RGB", (400, 240), (217, 41, 135))
        pattern.paste((21, 137, 219), (200, 0, 400, 240))
        pattern.save(sample)
        with sp.Popen([exe, sample], cwd=root, env=env) as editor:
            try:
                for _ in range(50):
                    if editor.poll() is not None:
                        raise RuntimeError(f"Editor exited {editor.returncode}")
                    time.sleep(.2)
                    frame = ImageGrab.grab(xdisplay=display).convert("RGB")
                    pixels = frame.load()
                    # Locate two adjacent solid patches in the visible preview, far
                    # enough apart that an icon or thumbnail cannot pass.
                    for y in range(50, frame.height - 60, 20):
                        for x in range(40, frame.width - 200, 20):
                            if all(pixels[x+dx, y+dy] == color
                                   for dx, color in ((0, (217, 41, 135)), (160, (21, 137, 219)))
                                   for dy in (0, 30, 60)):
                                print("PASS visible Wayland preview colors", x, y, flush=True)
                                return
                raise RuntimeError("Expected two adjacent color patches")
            finally:
                if editor.poll() is None:
                    editor.terminate()
                editor.wait(5)
    finally:
        weston.terminate()
        weston.wait(5)


if __name__ == "__main__":
    if os.geteuid() == 0 or os.getenv("FLYPIN_CONTAINER_TEST") != "1" or os.getenv("WAYLAND_DISPLAY"):
        raise RuntimeError("Run in a disposable non-root Xvfb test container")
    with tempfile.TemporaryDirectory() as tmp:
        verify(Path(sys.argv[1]).resolve(strict=True), Path(tmp))

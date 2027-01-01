"""F11-04. Direct screenshot on a fresh, offline Xvfb seat without bundled FFmpeg."""
import hashlib
import io
import os
from pathlib import Path
import re
import subprocess as sp
import time

from PIL import Image, ImageGrab


def visible_window(title):
    # Avalonia can publish only UTF-8 _NET_WM_NAME, absent from xdotool search.
    tree=sp.check_output(["xwininfo","-root","-tree"],text=True,timeout=3)
    windows=[]
    for row in tree.splitlines():
        if f'"{title}"' in row and '"FlyPin.Save"' in row:
            state=sp.run(["xwininfo","-id",row.split()[0]],capture_output=True,timeout=3)
            if not state.returncode and b"IsViewable" in state.stdout:
                windows.append(row.split()[0])
    return windows


def check(app, env, running):
    if not __debug__:
        raise RuntimeError("Assertions required")
    root = Path.cwd()
    assert os.geteuid() != 0 and os.getenv("GITHUB_ACTIONS") == "true"
    assert os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and root.parent.name.startswith("flypin-offline-")
    assert app.resolve(strict=True) == root/"中文 空格便携版/flypin"
    assert env["HOME"] == str(root/"home") and env["XDG_RUNTIME_DIR"] == str(root/"runtime")
    assert env["PATH"] == "" and not env.get("WAYLAND_DISPLAY") and not (app/"env/data").exists()
    assert re.fullmatch(r":\d+", env["DISPLAY"]) and env["DISPLAY"] == os.environ["DISPLAY"]
    assert not Path("/proc/net/route").read_text().splitlines()[1:]
    encoder = app/"env/bin/ffmpeg"
    held = root/"ffmpeg-held.bin"
    assert encoder.resolve(strict=True) == encoder and encoder.is_file() and not os.path.lexists(held)

    def digest(path):
        with path.open("rb") as f:
            return hashlib.file_digest(f, "sha256").hexdigest()

    def clipboard():
        return sp.run(["xclip","-selection","clipboard","-o","-t","image/png"],
                      capture_output=True,timeout=3)

    def picker():
        return visible_window("选择截图区域")

    # A tiled root bitmap remains visible when FlyPin hides its own workbench.
    # Use the same two colors as linux_portable_offline.preview.
    left, right = (217,41,135), (21,137,219)
    mask = Image.new("1",(400,240),1)
    mask.paste(0,(200,0,400,240))
    mask.save("source.xbm",format="XBM")
    sp.run(["xsetroot","-bitmap","source.xbm","-fg","#d92987","-bg","#1589db"],check=True,timeout=4)
    box = (40,40,360,200)
    expected = Image.new("RGB",(320,160),left)
    expected.paste(right,(160,0,320,160))
    source = ImageGrab.grab(xdisplay=env["DISPLAY"]).crop(box).convert("RGB")
    assert source.tobytes() == expected.tobytes(), ("root colors",source.getcolors(6))
    assert not picker() and clipboard().returncode != 0, "Expected an empty private desktop"
    original = digest(encoder)
    encoder.rename(held)
    try:
        assert not os.path.lexists(encoder) and digest(held) == original
        exe = app/"FlyPin.Save"
        with running([exe,"--capture-copy"],env=env) as child:
            def wait(read, label, timeout):
                deadline = time.monotonic()+timeout
                while time.monotonic()<deadline:
                    assert child.poll() is None, (label,child.returncode)
                    value = read()
                    if value:
                        return value
                    time.sleep(.08)
                raise TimeoutError(label)

            window, = wait(picker,"direct screenshot picker",22)
            assert Path(f"/proc/{child.pid}/exe").resolve(strict=True) == exe
            time.sleep(.9)
            assert picker()==[window]
            sp.run(["xdotool","windowfocus",window,"mousemove","30","30","sleep",".15",
                    "mousemove","40","40","sleep",".2","mousedown","1","sleep",".15",
                    "mousemove","200","120","sleep",".12","mousemove","360","200",
                    "sleep",".15","mouseup","1"],check=True,timeout=6)
            wait(lambda:not picker(),"mouse release did not close picker",10)

            def png():
                data = clipboard()
                return data.stdout if data.returncode==0 else None

            payload = wait(png,"no new image/png while FlyPin owns the clipboard",8)
            with Image.open(io.BytesIO(payload),formats=["PNG"]) as image:
                assert image.size==source.size, ("unexpected crop",image.size)
                actual = image.convert("RGB").tobytes()
            assert actual==source.tobytes(), "Clipboard RGB differs from the Xvfb source"
            assert child.poll() is None and not os.path.lexists(encoder)
    finally:
        if os.path.lexists(encoder):
            raise RuntimeError("FFmpeg reappeared during capture; refusing to overwrite it")
        held.rename(encoder)
        restored = digest(encoder)
        assert restored==original and os.access(encoder,os.X_OK)
    rgb = hashlib.sha256(actual).hexdigest()
    print(f"::notice title=Linux F11-04::X11 direct copy without FFmpeg, 320x160 exact RGB {rgb}, restored encoder {restored}")
    return dict(command="--capture-copy",missingBeforeAndAfter=True,crop=box,exactRgbPixels=320*160,
                sourceSha256=hashlib.sha256(source.tobytes()).hexdigest(),clipboardSha256=rgb,
                encoderBefore=original,encoderRestored=restored)

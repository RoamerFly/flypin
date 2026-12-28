"""Check packaged offline recovery on an isolated copy of the desktop app."""
from array import array
import hashlib
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image, ImageChops


def digest(folder):
    return {p.name: hashlib.sha256(p.read_bytes()).digest() for p in folder.iterdir()}


def capture_error(window):
    """Only invoked on an isolated Xvfb display. Compare against the actual root pixels."""
    import ctypes as c
    from PIL import ImageGrab

    x, xt = c.CDLL("libX11.so.6"), c.CDLL("libXtst.so.6")
    x.XOpenDisplay.restype = c.c_void_p
    display = c.c_void_p(x.XOpenDisplay(None))
    assert display.value

    def focus(title):
        for _ in range(100):
            tree = sp.check_output(["xwininfo", "-root", "-tree"], timeout=3).decode()
            for line in tree.splitlines():
                if title not in line:
                    continue
                xid = int(line.split()[0], 16)
                if b"IsViewable" in sp.check_output(["xwininfo", "-id", str(xid)], timeout=3):
                    x.XSetInputFocus(display, c.c_ulong(xid), 2, 0)
                    x.XSync(display, 0)
                    time.sleep(.4)
                    return xid
            assert window.poll() is None
            time.sleep(.08)
        raise TimeoutError(title)

    def key(symbol):
        code = x.XKeysymToKeycode(display, symbol)
        for state in (1, 0):
            xt.XTestFakeKeyEvent(display, code, state, 0)
        x.XSync(display, 0)

    try:
        dialog = focus("恢复录屏 · 未完成")
        visible = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).convert("RGB")
        key(0xffbe)  # F1
        focus("选择截图区域")
        key(0xff1b)  # Escape
        for _ in range(60):
            if "选择截图区域" not in sp.check_output(["xwininfo", "-root", "-tree"], timeout=3).decode():
                break
            time.sleep(.05)
        else:
            raise TimeoutError("Picker remained open")
        assert focus("恢复录屏 · 未完成") == dialog
        key(0xffbe)
        focus("选择截图区域")
        key(0xff0d)  # Enter
        assert focus("已复制截图") == dialog
        data = sp.check_output(["/usr/bin/python3", "-c", """
import gi, sys
gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gtk, Gdk
png = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).wait_for_image()
assert png
sys.stdout.buffer.write(png.save_to_bufferv("png", [], [])[1])
"""], env=dict(os.environ, GDK_BACKEND="x11"), timeout=8)
        import io
        with Image.open(io.BytesIO(data)) as png:
            assert png.size == visible.size
            assert not ImageChops.difference(png.convert("RGB"), visible).getbbox()
        print("PASS F1 Escape F1 recovery error clipboard matches visible desktop, same dialog", dialog)
    finally:
        x.XCloseDisplay(display)


def run(publish, encoder):
    with tempfile.TemporaryDirectory(prefix="FlyPin-recovery-") as tmp:
        root = Path(tmp)
        app = root / "测试 app"
        shutil.copytree(publish, app)
        ext = ".exe" if os.name == "nt" else ""
        exe = app / ("FlyPin.Save"+ext)
        recorder = app / "env/recorder" / ("FlyPin.Recording"+ext)
        assert recorder.is_file()
        bundled = app / "env/bin" / ("ffmpeg"+ext)
        bundled.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(encoder, bundled)

        def ff(*args):
            return sp.check_output([bundled, "-nostdin", "-v", "error", "-xerror", *args], timeout=30)

        folder = root / "迁移 录屏"
        session = folder / (".FlyPin-"+"a"*32)
        session.mkdir(parents=True)
        (session/"session.lock").touch()
        (session/"format.txt").write_text("ffv1-12-pcm48-mono")
        (session/"size.txt").write_text("320x160")
        (session/"session.ffconcat").write_text("stale manifest must not be used")
        for filename, color, hz in [("clip-000000-0000000012.mkv","black",800),
                                    ("pending-000001-"+"b"*32+".part.mkv","white",1200)]:
            # Simulate a session moved from a different FFV1 encoder.
            profile = ["-level","3","-slices","4"] if color=="black" else ["-level","1"]
            ff("-f","lavfi","-i",f"color={color}:s=320x160:r=12:d=1",
               "-f","lavfi","-i",f"sine=frequency={hz}:sample_rate=48000:duration=1",
               "-c:v","ffv1",*profile,"-c:a","pcm_s16le",session/filename)
        original = digest(session)
        env = dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1", DOTNET_MULTILEVEL_LOOKUP="0")
        for key in ("FLYPIN_XVFB_TEST","PULSE_SERVER","PULSE_SINK","DISPLAY","WAYLAND_DISPLAY"):
            env.pop(key, None)
        # The helper may export an existing session, never initiate capture.
        copy = root/"guard"
        shutil.copytree(session, copy)
        rejected = sp.run([recorder, copy, "False", "--restore"], input=b"start\n",
                          env=env, cwd=root, timeout=15)
        assert rejected.returncode == 2 and digest(copy) == original
        # A shorter but decodable sealed file must never be reported as complete.
        short = root/"short"
        shutil.copytree(session, short)
        next(short.glob("pending-*.mkv")).unlink()
        next(short.glob("clip-*.mkv")).rename(short/"clip-000000-0000000013.mkv")
        before = digest(short)
        incomplete = sp.run([recorder, short, "False", "--restore"], input=b"export\nquit\n",
                            env=env, cwd=root, timeout=30, capture_output=True)
        assert incomplete.returncode == 5 and digest(short) == before, incomplete
        print("PASS short sealed clip rejected without output")
        def refused(parent):
            src, = parent.glob(".FlyPin-*")
            before = digest(src)
            result = sp.run([exe, "--recovery-smoke", parent], cwd=root, env=env,
                            timeout=45, capture_output=True)
            assert result.returncode == 5, result
            assert digest(src) == before and list(parent.iterdir()) == [src]
            return result.stderr

        broken = root/"截断"
        damaged = broken/session.name
        shutil.copytree(session, damaged)
        next(damaged.glob("pending-*.mkv")).unlink()
        sealed = next(damaged.glob("clip-*.mkv"))
        sealed.write_bytes(sealed.read_bytes()[:sealed.stat().st_size//2])
        assert "录屏片段未通过校验".encode() in refused(broken)
        print("PASS half-truncated single recording rejected, source retained and no partial output")

        # Operate the same modal twice. Only the fixture replaces the damaged
        # file, and only after proving that the failed attempt left it intact.
        picture = root/"original.png"
        reference = Image.new("RGB",(123,87),"#1b567c")
        reference.paste("#ffc236",(17,9,82,70))
        reference.save(picture)
        def retry_window(parent, src, fix, full=False):
            ui = root/("space-ui" if full else "ui")
            before = digest(src)
            desktop = dict(env, FLYPIN_DAMAGED_FOLDER=str(parent))
            desktop["FLYPIN_FULL_VOLUME_TEST"] = "1" if full else "0"
            if sys.platform=="linux":
                desktop["DISPLAY"] = os.environ["DISPLAY"]
            with sp.Popen([exe,"--recovery-window-smoke",picture,ui],cwd=root,env=desktop) as window:
                try:
                    until = time.monotonic()+40
                    while not (ui/"failed-as-expected").exists():
                        if window.poll() is not None or time.monotonic()>until:
                            failure = ui/"failure.txt"
                            raise RuntimeError(failure.read_text() if failure.exists() else "No validation error shown")
                        time.sleep(.08)
                    assert digest(src)==before and list(parent.iterdir())==[src]
                    if sys.platform == "linux" and os.getenv("FLYPIN_PRIVATE_XVFB") == "1":
                        assert not os.getenv("WAYLAND_DISPLAY")
                        capture_error(window)
                    fix()
                    replacement = digest(src)
                    (ui/"retry").touch()
                    code = window.wait(timeout=45)
                    assert code==0, (ui/"failure.txt").read_text()
                finally:
                    if window.poll() is None:
                        window.kill()
            with Image.open(ui/"unchanged.png") as image:
                assert image.size==reference.size and not ImageChops.difference(image.convert("RGB"),reference).getbbox()
            return replacement

        replacement = retry_window(broken, damaged, lambda: shutil.copyfile(session/sealed.name, sealed))
        movie, = broken.glob("FlyPin_*.mp4")
        assert digest(damaged)==replacement and set(broken.iterdir())=={damaged,movie}
        decoded = ff("-i",movie,"-fps_mode","passthrough","-vf","scale=1:1,format=gray","-f","rawvideo","-")
        assert len(decoded)==12 and max(decoded)<25, list(decoded)
        samples = array("h",ff("-i",movie,"-vn","-ac","1","-ar","48000","-f","s16le","-"))
        assert abs(len(samples)-48000)<=1024
        segment = samples[12000:36000]
        assert abs(sum(a<0<=b for a,b in zip(segment,segment[1:]))-400)<=3
        print("PASS desktop truncated clip, same-dialog backup retry, 12 frames 800 Hz, editor pixels intact")

        def verify_movie(output):
            frames = ff("-i",output,"-fps_mode","passthrough","-vf","scale=1:1,format=gray",
                        "-f","rawvideo","-")
            assert len(frames)==24 and max(frames[:12])<25 and min(frames[12:])>225, list(frames)
            pcm = array("h",ff("-i",output,"-vn","-ac","1","-ar","48000","-f","s16le","-"))
            assert abs(len(pcm)-96000)<=1024, len(pcm)
            for start,hz in ((0,800),(48000,1200)):
                middle = pcm[start+12000:start+36000]
                cycles = sum(a<0<=b for a,b in zip(middle,middle[1:]))
                assert abs(cycles-hz/2)<=3, (cycles,hz)

        # Optional small private tmpfs supplied by the isolated Linux runner.
        limit = os.getenv("FLYPIN_LIMITED_TMPFS")
        if limit:
            size = shutil.disk_usage(limit)
            assert sys.platform=="linux" and os.path.ismount(limit) and size.total==4*1024*1024
            with tempfile.TemporaryDirectory(dir=limit) as tmpdir:
                parent = Path(tmpdir)
                src = parent/session.name
                shutil.copytree(session, src)
                reserve = parent/"reserve"
                reserve.write_bytes(bytes(shutil.disk_usage(parent).free - 32768))
                # Keep the reserve outside the folder scanned for recovered files.
                work = parent/"test"
                work.mkdir()
                src = src.rename(work/src.name)
                message = refused(work)
                assert "空间不足".encode() in message, message
                assert retry_window(work, src, reserve.unlink, full=True) == original
                recovered, = work.glob("FlyPin_*.mp4")
                assert digest(src)==original and not list(work.glob(".recover-*"))
                verify_movie(recovered)
                print("PASS limited volume, no incomplete output, same-dialog retry recovered 24 frames, 800/1200 Hz, editor pixels intact")
        sp.run([exe, "--recovery-smoke", folder], cwd=root, env=env, timeout=60, check=True)
        output, = folder.glob("FlyPin_*.mp4")
        verify_movie(output)
        assert digest(session)==original and not list(folder.glob(".recover-*"))
        print("PASS offline app recovery 24 frames, 800/1200 Hz, source intact, capture refused")


if __name__=="__main__":
    if len(sys.argv)==3:
        tool = sys.argv[2]
    else:
        from imageio_ffmpeg import get_ffmpeg_exe
        tool = get_ffmpeg_exe()
    run(Path(sys.argv[1]).resolve(), Path(tool).resolve())

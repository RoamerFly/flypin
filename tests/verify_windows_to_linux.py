"""Generate a Windows FFV1 session and recover it using the Linux desktop helper."""
from array import array
import hashlib
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import uuid

base = Path("artifacts/verification/recovery").resolve()


def recover(root):
    # Use only the self-contained build and a bundled copy of the Linux encoder.
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp) / "恢复 程序"
        shutil.copytree(base / "linux-x64", app)
        (app / "env/bin").mkdir(exist_ok=True)
        shutil.copy2(shutil.which("ffmpeg"), app / "env/bin/ffmpeg")
        env = dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1")
        for key in ("DISPLAY", "WAYLAND_DISPLAY", "PULSE_SERVER", "FLYPIN_XVFB_TEST"):
            env.pop(key, None)
        sp.run([app / "FlyPin.Save", "--recovery-smoke", root],
               cwd=tmp, env=env, check=True, timeout=55)


def verify(distro):
    ff = shutil.which("ffmpeg")

    def encode(*args):
        return sp.check_output([ff, "-nostdin", "-v", "error", "-xerror", *args], timeout=25)

    with tempfile.TemporaryDirectory(dir=base) as tmp:
        root = Path(tmp) / "反向 迁移"
        session = root / (".FlyPin-" + uuid.uuid4().hex)
        session.mkdir(parents=True)
        (session / "size.txt").write_text("426x240")
        (session / "format.txt").write_text("ffv1-12-pcm48-mono")
        (session / "session.lock").touch()
        (session / "session.ffconcat").write_text("stale manifest from Windows")
        for name, color, hz, seconds in [
            ("clip-000000-0000000012.mkv", "black", 620, 1),
            ("pending-000001-" + uuid.uuid4().hex + ".part.mkv", "white", 1460, 2),
        ]:
            encode("-f", "lavfi", "-i", f"color={color}:s=426x240:r=12:d={seconds}",
                   "-f", "lavfi", "-i", f"sine=f={hz}:r=48000:d={seconds}",
                   "-c:v", "ffv1", "-level", "3", "-c:a", "pcm_s16le", session / name)

        def digest():
            return {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in session.iterdir()}

        before = digest()
        sp.run(["wsl.exe", "-d", distro, "--exec", "python3", "-B",
                "tests/verify_windows_to_linux.py", root.parent.name], check=True, timeout=85)
        movie, = root.glob("FlyPin_*.mp4")
        assert set(root.iterdir()) == {session, movie} and digest() == before
        pixels = encode("-i", movie, "-fps_mode", "passthrough", "-vf", "format=gray", "-f", "rawvideo", "-")
        split = 426 * 240 * 12
        assert len(pixels) == split * 3 and max(pixels[:split]) < 25 and min(pixels[split:]) > 225
        pcm = array("h", encode("-i", movie, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
        assert abs(len(pcm) - 144000) <= 1024
        for sec, hz in enumerate((620, 1460, 1460)):
            section = pcm[48000*sec + 12000:48000*sec + 36000]
            cycles = sum(a < 0 <= b for a, b in zip(section, section[1:]))
            assert abs(cycles - hz/2) <= 3, (sec, cycles)
        print("PASS Windows FFV1 to Linux recovery, 12+24 frames, 620/1460 Hz, source intact",
              len(pcm), hashlib.sha256(movie.read_bytes()).hexdigest())


if __name__ == "__main__":
    if os.name == "nt":
        verify(sys.argv[1])
    else:
        root = (base / sys.argv[1]).resolve()
        assert root.parent == base and root.name.startswith("tmp")
        recover(root / "反向 迁移")

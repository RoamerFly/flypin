"""Time a five-minute recovery with sixty sealed segments on a disposable copy."""
from array import array
import hashlib
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def run(build):
    suffix = ".exe" if os.name == "nt" else ""
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        app = root / "app"
        shutil.copytree(build, app)
        ff = app / "env/bin" / ("ffmpeg"+suffix)
        ff.parent.mkdir(exist_ok=True, parents=True)
        shutil.copy2(shutil.which("ffmpeg"), ff)
        folder = root / "五分钟 恢复"
        session = folder / (".FlyPin-"+"c"*32)
        session.mkdir(parents=True)
        (session/"session.lock").touch()
        (session/"size.txt").write_text("426x240")
        # No audio flag. Both kinds of source must retain their audio.
        def encode(*args):
            return sp.check_output([ff, "-nostdin", "-v", "error", "-xerror", *args], timeout=60)

        for i, color in enumerate(("black", "white")):
            part = root / (color+".mkv")
            encode("-f", "lavfi", "-i", f"color={color}:s=426x240:r=12:d=5",
                   "-f", "lavfi", "-i", f"sine=frequency={800+400*i}:sample_rate=48000:duration=5",
                   "-c:v", "ffv1", "-level", str(1+2*i), "-c:a", "pcm_s16le", part)
            for index in range(i, 60, 2):
                shutil.copyfile(part, session/f"clip-{index:06d}-0000000060.mkv")

        def digest():
            return {p.name: hashlib.sha256(p.read_bytes()).digest() for p in session.iterdir()}

        before = digest()
        size = sum(p.stat().st_size for p in session.iterdir())
        env = dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1")
        for key in ("DISPLAY", "PULSE_SERVER", "WAYLAND_DISPLAY", "FLYPIN_XVFB_TEST"):
            env.pop(key, None)
        peak = 0
        start = time.monotonic()
        with sp.Popen([app/("FlyPin.Save"+suffix), "--recovery-smoke", folder], env=env) as child:
            while child.poll() is None:
                if time.monotonic()-start > 240:
                    child.kill()
                    raise TimeoutError("Recovery exceeded 240 seconds")
                try:
                    peak = max(peak, sum(p.stat().st_size for p in folder.glob(".recover-*/*")))
                except FileNotFoundError:
                    pass  # Staging files are removed after the movie is committed.
                time.sleep(.05)
            assert child.returncode == 0, child.returncode
        elapsed = time.monotonic()-start
        movie, = folder.glob("*.mp4")
        print(f"seconds={elapsed:.2f} input={size} peak_sampled={peak} mp4={movie.stat().st_size}", flush=True)
        assert set(folder.iterdir()) == {session, movie} and digest() == before
        gray = encode("-i", movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-")
        pcm = array("h", encode("-i", movie, "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
        assert len(gray) == 3600 and abs(len(pcm)-14400000) <= 1024, (len(gray), len(pcm))
        for i in range(60):
            block = gray[i*60:(i+1)*60]
            assert min(block) > 225 if i%2 else max(block) < 25, i
            for offset in (2400, 213600):
                start = i*240000+offset
                section = pcm[start:start+24000]
                cycles = sum(a < 0 <= b for a,b in zip(section,section[1:]))
                assert abs(cycles-(400+200*(i%2))) <= 3, (i, offset, cycles)
        print("PASS 60 clips 3600 frames 120 audio windows, source intact, samples", len(pcm))


if __name__ == "__main__":
    run(Path(sys.argv[1]).resolve())

"""Exchange synthetic sessions only. Run on each target with its own bundled recorder."""
from array import array
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import subprocess as sp
import sys
import tempfile

targets = ("win-x64", "linux-x64", "osx-arm64", "osx-x64")
suffix = ".exe" if os.name == "nt" else ""
host = {"win32": "win", "linux": "linux", "darwin": "osx"}[sys.platform]
machine = {"amd64": "x64", "x86_64": "x64", "arm64": "arm64"}[platform.machine().lower()]
rid = host + "-" + machine
env = dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1")
for key in ("DISPLAY", "WAYLAND_DISPLAY", "PULSE_SERVER", "FLYPIN_XVFB_TEST"):
    env.pop(key, None)


def install_encoder(app):
    if sys.platform == "linux" or shutil.which("ffmpeg") and not os.getenv("GITHUB_ACTIONS"):
        encoder = shutil.which("ffmpeg")
    else:
        from imageio_ffmpeg import get_ffmpeg_exe
        encoder = get_ffmpeg_exe()
    path = app / "env/bin" / ("ffmpeg" + suffix)
    path.parent.mkdir(exist_ok=True, parents=True)
    shutil.copy2(encoder, path)
    return path


def ff(tool, *args):
    return sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", *args], timeout=30)


def digest(path):
    sha = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024*1024), b""):
            sha.update(chunk)
    return sha.hexdigest()


def hashes(folder):
    return {f.name: digest(f) for f in folder.iterdir()}


def generate(root, app):
    tool = install_encoder(app)
    index = targets.index(rid)
    width = 426 + 2 * index
    hz = 520 + index * 100
    dest = root / ("sample-" + rid)
    dest.mkdir(parents=True)
    # A sealed segment from this target's actual recorder and a pending tail.
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        (work / "format.txt").write_text("ffv1-12-pcm48-mono")
        (work / "size.txt").write_text(f"{width-1}x239")
        for n, color in enumerate(("black", "white")):
            pending = work / (f"pending-{n:06d}-" + "a"*32 + ".part.mkv")
            ff(tool, "-f", "lavfi", "-i", f"color={color}:s={width}x240:r=12:d=1",
               "-f", "lavfi", "-i", f"sine=frequency={hz+600*n}:sample_rate=48000:duration=1",
               "-c:v", "ffv1", "-level", "1" if n else "3", "-c:a", "pcm_s16le", pending)
            if n == 0:
                cmd = [app/"env/recorder"/("FlyPin.Recording"+suffix), work, "False", "--restore",
                       "--region", "0", "0", str(width-1), "239"]
                response = sp.check_output(cmd, input=b"recover\nquit\n", env=env, timeout=40)
                assert b"RECOVERED 1 12" in response, response
                pending.unlink()
        for name in ("clip-000000-0000000012.mkv", pending.name, "format.txt", "size.txt"):
            shutil.copyfile(work/name, dest/name)
    (dest/"origin.json").write_text(json.dumps(dict(rid=rid, hashes=hashes(dest))))
    print("PASS sealed synthetic session", rid, width, hz, hashes(dest))


def verify(root, app, sources):
    tool = install_encoder(app)
    for source in sources:
        sample = root / ("sample-" + source)
        manifest = json.loads((sample/"origin.json").read_text())
        index = targets.index(source)
        width, hz = 426 + 2*index, 520 + index*100
        with tempfile.TemporaryDirectory() as tmp:
            folder = Path(tmp) / "转移 录屏"
            session = folder / (".FlyPin-" + "f"*32)
            shutil.copytree(sample, session, ignore=shutil.ignore_patterns("origin.json"))
            assert manifest == dict(rid=source, hashes=hashes(session))
            (session/"session.lock").touch()
            (session/"session.ffconcat").write_text("stale path from " + source)
            profile, size = session/"format.txt", session/"size.txt"
            cmd = [app/("FlyPin.Save"+suffix), "--recovery-smoke", folder]
            for case in ("normal", "wrong-size", "wrong-audio", "missing"):
                if case == "wrong-size":
                    size.write_text("320x160")
                elif case == "wrong-audio":
                    shutil.copyfile(sample/"size.txt", size)
                    profile.write_text("ffv1-12-silent")
                elif case == "missing":
                    profile.unlink()
                    size.unlink()
                original = hashes(session)
                result = sp.run(cmd, env=env, capture_output=True, timeout=45)
                assert hashes(session) == original
                if case.startswith("wrong"):
                    assert result.returncode == 5 and "尺寸或音轨".encode() in result.stderr, result
                    assert list(folder.iterdir()) == [session]
                    continue
                assert result.returncode == 0, result
                movie, = folder.glob("FlyPin_*.mp4")
                assert set(folder.iterdir()) == {session, movie}
                gray = ff(tool, "-i", movie, "-fps_mode", "passthrough", "-vf", "format=gray",
                          "-f", "rawvideo", "-")
                split = width*240*12
                assert len(gray) == split*2 and max(gray[:split]) < 25 and min(gray[split:]) > 225
                pcm = array("h", ff(tool, "-i", movie, "-vn", "-ac", "1", "-ar", "48000",
                                    "-f", "s16le", "-"))
                assert abs(len(pcm)-96000) <= 1024
                for n in range(2):
                    section = pcm[48000*n+12000:48000*n+36000]
                    cycles = sum(a < 0 <= b for a,b in zip(section, section[1:]))
                    assert abs(cycles-(hz+n*600)/2) <= 3, (source, rid, n, cycles)
                movie.unlink()
        print("PASS transfer", source, "to", rid, "normal missing wrong-size wrong-audio 24 frames", hz, hz+600)


if __name__ == "__main__":
    mode, samples, package, *selected = sys.argv[1:]
    with tempfile.TemporaryDirectory() as home:
        app = Path(home) / "测试 软件"
        shutil.copytree(package, app)
        if mode == "seed":
            generate(Path(samples), app)
        elif mode == "verify":
            verify(Path(samples), app, selected or targets)
        else:
            raise ValueError(mode)

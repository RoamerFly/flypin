"""Bound only the isolated Linux encoder's output, then retry the same source."""

import hashlib
import os
import shutil
import subprocess as sp
import sys
import tempfile
from pathlib import Path

# Limit either the lossless intermediate or final MP4. The encoder writes a
# partial real file before the kernel denies further growth. Do not use host disk pressure.
wrapper = """#!/usr/bin/python3
import os, resource, signal, sys
if sys.argv[-1].endswith(os.environ["LIMIT_SUFFIX"]):
    if "TEST_RESERVE" in os.environ:
        import shutil
        path = os.environ["TEST_RESERVE"]
        usage = shutil.disk_usage(os.path.dirname(path))
        assert usage.total == 4*1024*1024 and usage.free > 8192
        with open(path, "xb") as f:
            f.write(bytes(usage.free-4096))
    else:
        resource.setrlimit(resource.RLIMIT_FSIZE, (4096, 4096))
        signal.signal(signal.SIGXFSZ, signal.SIG_IGN)
    print("WRITE_LIMIT_ARMED",file=sys.stderr)
os.execv(os.environ["ENCODER"], ["ffmpeg",*sys.argv[1:]])
"""


def verify(publish):
    volume = os.getenv("FLYPIN_LIMITED_TMPFS")
    if volume:
        assert sys.platform == "linux" and os.path.ismount(volume)
        assert shutil.disk_usage(volume).total == 4*1024*1024
    with tempfile.TemporaryDirectory() as tmp, tempfile.TemporaryDirectory(dir=volume) as media:
        root = Path(tmp)
        app = root / "测试 程序"
        shutil.copytree(publish, app)
        ff = shutil.which("ffmpeg")
        encoder = app / "env/bin/ffmpeg"
        encoder.parent.mkdir(parents=True, exist_ok=True)
        encoder.write_text(wrapper)
        encoder.chmod(0o700)
        folder = Path(media) / "录像"
        session = folder / (".FlyPin-" + "c" * 32)
        session.mkdir(parents=True)
        (session / "session.lock").touch()
        (session / "size.txt").write_text("320x160")
        (session / "format.txt").write_text("ffv1-12-silent")
        clip = session / "clip-000000-0000000024.mkv"
        sp.run(
            [
                ff,
                "-v",
                "error",
                "-nostdin",
                "-f",
                "lavfi",
                "-i",
                "testsrc2=s=320x160:d=2:r=12",
                "-c:v",
                "ffv1",
                clip,
            ],
            check=True,
        )

        def digest():
            return {
                x.name: hashlib.sha256(x.read_bytes()).digest()
                for x in session.iterdir()
            }

        original = digest()
        cmd = [app / "FlyPin.Save", "--recovery-smoke", folder]
        env = dict(
            os.environ,
            PATH="",
            FLYPIN_RESTORE_TEST="1",
            ENCODER=ff,
            DOTNET_EnableCrashReport="0",
        )
        for var in (
            "DISPLAY",
            "WAYLAND_DISPLAY",
            "FLYPIN_XVFB_TEST",
            "PULSE_SERVER",
            "PULSE_SINK",
        ):
            env.pop(var, None)
        for suffix in (".normalized.mkv", ".mp4"):
            result = sp.run(
                cmd,
                env=dict(env, LIMIT_SUFFIX=suffix),
                cwd=root,
                capture_output=True,
                timeout=30,
                check=False,
            )
            assert result.returncode and b"WRITE_LIMIT_ARMED" in result.stderr, result
            assert "导出失败" in result.stderr.decode(), result.stderr
            assert list(folder.iterdir()) == [session] and digest() == original
            print("PASS write failure left no output or temporary data", suffix)
            if volume:
                reserve = Path(media) / "reserve"
                full = sp.run(cmd, env=dict(env, LIMIT_SUFFIX=suffix, TEST_RESERVE=str(reserve)),
                              cwd=root, capture_output=True, timeout=30)
                assert full.returncode == 5 and b"WRITE_LIMIT_ARMED" in full.stderr, full
                assert b"No space left on device" in full.stderr, full.stderr
                assert "空间不足" in full.stderr.decode(), full.stderr.decode()
                assert list(folder.iterdir()) == [session] and digest() == original
                reserve.unlink()
                print("PASS volume filled during encoding, source retained, staging removed", suffix)
        sp.run(
            cmd, env=dict(env, LIMIT_SUFFIX=".never"), cwd=root, check=True, timeout=30
        )
        (output,) = folder.glob("*.mp4")
        frames = sp.check_output(
            [
                ff,
                "-v",
                "error",
                "-xerror",
                "-i",
                output,
                "-vf",
                "scale=1:1,format=gray",
                "-fps_mode",
                "passthrough",
                "-f",
                "rawvideo",
                "-",
            ]
        )
        assert (
            len(frames) == 24
            and digest() == original
            and set(folder.iterdir()) == {session, output}
        )
        print("PASS retry decoded all 24 frames and preserved the source")


if __name__ == "__main__":
    import resource

    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    verify(Path(sys.argv[1]).resolve())

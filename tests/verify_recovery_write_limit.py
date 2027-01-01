"""Bound only the isolated Linux encoder's output, then retry the same source."""

import hashlib
import os
import shutil
import subprocess as sp
import sys
import tempfile
from pathlib import Path

from verify_drift_recovery import decode_levels, verify_timestamps

# Limit one encoding stage at a time. The encoder writes a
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


def verify(publish, audio):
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
        profile = "ffv1-12-pcm48-mono" if audio else "ffv1-12-silent"
        (session / "format.txt").write_text(profile)
        clip = session / ("pending-000000-" + "1"*32 + ".part.mkv" if audio
                          else "clip-000000-0000000024.mkv")
        tone = ["-f", "lavfi", "-i", "sine=f=800:r=48000:d=2", "-c:a", "pcm_s16le"]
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
                *(tone if audio else []),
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
        recovery = (".repair.mkv", ".sync.mkv") if audio else ()
        for suffix in (*recovery, ".normalized.mkv", ".mp4"):
            result = sp.run(
                cmd,
                env=dict(env, LIMIT_SUFFIX=suffix),
                cwd=root,
                capture_output=True,
                timeout=30,
                check=False,
            )
            assert result.returncode == 5 and b"WRITE_LIMIT_ARMED" in result.stderr, result
            assert b"File too large" in result.stderr, result.stderr
            message = "中断片段恢复失败" if suffix in recovery else "导出失败"
            assert message in result.stderr.decode(), result.stderr.decode()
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
        if audio:
            # EOF between rebuild and seal must not commit a clip or remove
            # the input, even for direct callers with no editor-owned copy.
            isolated = root / "worker"
            shutil.copytree(session, isolated)
            worker = app / "env/recorder/FlyPin.Recording"
            stopped = sp.run([worker, isolated, "False", "--restore"],
                             env=dict(env, LIMIT_SUFFIX=".never"), input=b"recover-copy\n",
                             capture_output=True, timeout=30)
            assert stopped.returncode == 2 and b"REBUILT" in stopped.stdout, stopped
            assert not list(isolated.glob("clip-*.mkv"))
            assert (isolated / clip.name).read_bytes() == clip.read_bytes()
            print("PASS EOF before seal preserved pending input")
        if audio and volume:
            # A third full-size copy cannot fit. Recovery has to release the
            # pending working copy before audio synchronization starts.
            budget = clip.stat().st_size * 5 // 2
            reserve.write_bytes(bytes(shutil.disk_usage(volume).free - budget))
        sp.run(
            cmd, env=dict(env, LIMIT_SUFFIX=".never"), cwd=root, check=True, timeout=30
        )
        if audio and volume:
            reserve.unlink()
            print("PASS recovered under limited free space", budget, "input", clip.stat().st_size)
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
        if audio:
            samples, levels = decode_levels(ff, output)
            assert 96000 <= samples < 97024, samples
            assert sum(level > 2000 for level in levels[800]) >= 99
            verify_timestamps(ff, output, 24, samples)
        print("PASS retry decoded all 24 frames and preserved the source")


if __name__ == "__main__":
    import resource

    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))
    for audio in (False, True):
        verify(Path(sys.argv[1]).resolve(), audio)

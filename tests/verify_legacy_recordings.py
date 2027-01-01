"""Check genuinely silent legacy recordings and inconsistent source streams off-line."""
from pathlib import Path
from array import array
import hashlib
import math
import os
import shutil
import subprocess as sp
import sys
import tempfile


def verify(publish):
    ext = ".exe" if os.name == "nt" else ""
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        app = root / "应用"
        shutil.copytree(publish, app)
        encoder = app / "env/bin" / ("ffmpeg" + ext)
        encoder.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(shutil.which("ffmpeg"), encoder)
        env = dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1")
        for key in ("PULSE_SERVER", "WAYLAND_DISPLAY", "DISPLAY", "FLYPIN_XVFB_TEST"):
            env.pop(key, None)
        folder = root / "未完成 录屏"
        session = folder / (".FlyPin-" + "a" * 32)
        session.mkdir(parents=True)
        (session/"session.lock").touch()
        first = session/"clip-000000-0000000012.mkv"
        tail = session/("pending-000001-" + "b"*32 + ".part.mkv")
        cmd = [app/("FlyPin.Save"+ext), "--recovery-smoke", folder]

        def ff(*args):
            return sp.check_output([encoder, "-nostdin", "-v", "error", "-xerror", *args], timeout=20)

        stereo = {}

        def make(path, color, size="320x160", audio=False, rate=48000, channels=1):
            hz = 730 if path == first else 1230
            stereo[path] = channels == 2
            signal = f"0.125*sin(2*PI*{hz}*t)"
            if stereo[path]:
                signal += "|0.125*sin(2*PI*1630*t)"
            options = ["-f", "lavfi", "-i", f"aevalsrc={signal}:s={rate}:d=1",
                       "-c:a", "pcm_s16le"] if audio else []
            ff("-y", "-f", "lavfi", "-i", f"color={color}:s={size}:r=12:d=1", *options, "-c:v", "ffv1", path)

        def digest():
            return {p.name: hashlib.sha256(p.read_bytes()).digest() for p in session.iterdir()}

        def check_audio(movie, headers):
            assert b"#sample_rate 1: 48000" in headers and b"#channel_layout_name 1: mono" in headers
            pcm = array("h", ff("-i", movie, "-vn", "-f", "s16le", "-"))
            assert abs(len(pcm) - 96000) <= 1024, len(pcm)
            for index, (clip, hz, other_hz) in enumerate(((first, 730, 1230), (tail, 1230, 730))):
                # Measure both ends of each second, including the repaired tail.
                for start in (4800, 33600):
                    pos = index * 48000 + start
                    window = pcm[pos:pos+9600]
                    def level(freq):
                        angle = math.tau * freq / 48000
                        return math.hypot(*(sum(v*fn(i*angle) for i,v in enumerate(window))
                                            for fn in (math.sin,math.cos))) / 4800
                    wanted, other, right = level(hz), level(other_hz), level(1630)
                    assert other < 200, (hz, pos, other)
                    if stereo[clip]:
                        assert 1500 < wanted < 2600 and 1500 < right < 2600, (hz, pos, wanted, right)
                    else:
                        assert 3200 < wanted < 4800 and right < 200, (hz, pos, wanted, right)

        def recover(expect, audio=False):
            before = digest()
            result = sp.run(cmd, env=env, capture_output=True, timeout=30)
            assert digest() == before and result.returncode == expect, result
            if expect:
                assert "尺寸或音轨".encode() in result.stderr and list(folder.iterdir()) == [session]
            else:
                movie, = folder.glob("*.mp4")
                assert set(folder.iterdir()) == {session, movie}
                data = ff("-i", movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo", "-")
                assert len(data) == 24 and max(data[:12]) < 25 and min(data[12:]) > 225
                headers = ff("-i", movie, "-map", "0", "-c", "copy", "-frames:v", "1", "-f", "framecrc", "-")
                assert b": video" in headers
                if audio:
                    check_audio(movie, headers)
                else:
                    assert b": audio" not in headers
                movie.unlink()

        make(first, "black")
        make(tail, "white")
        recover(0)
        print("PASS legacy silent session, 24 frames, no invented track")
        make(tail, "white", "426x240")
        recover(5)
        make(tail, "white", audio=True)
        recover(5)
        make(first, "black", audio=True)
        make(tail, "white")
        recover(5)
        print("PASS mixed dimensions and mixed audio in either order rejected with originals intact")

        # Same codec and dimensions, but mismatched PCM clocks or channels.
        # Test the sealed clip and pending tail independently.
        for rate, channels in ((44100, 1), (48000, 2), (44100, 2)):
            for variant in (first, tail):
                for clip, color in ((first, "black"), (tail, "white")):
                    make(clip, color, audio=True, rate=rate if clip == variant else 48000,
                         channels=channels if clip == variant else 1)
                recover(0, audio=True)
                print("PASS normalized legacy PCM", rate, channels, variant.name)
        (session/"format.txt").write_text("ffv1-12-pcm48-mono")
        for variant, rate, channels in ((first, 44100, 1), (tail, 48000, 2)):
            for clip, color in ((first, "black"), (tail, "white")):
                make(clip, color, audio=True, rate=rate if clip == variant else 48000,
                     channels=channels if clip == variant else 1)
            recover(5)
            print("PASS declared PCM conflict retained", rate, channels, variant.name)
        make(tail, "white", audio=True)
        recover(0, audio=True)
        print("PASS matching declared PCM recovered after correcting the tail")


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run with assertions enabled")
    verify(Path(sys.argv[1]).resolve())

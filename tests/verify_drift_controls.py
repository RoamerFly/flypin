"""Negative controls for mixed recording recovery. No desktop or device access."""
from pathlib import Path
import shutil
import tempfile

from verify_drift_recovery import ff, verify


def check(tool, folder):
    # Lossless audio allows a byte-for-byte comparison even across edit gaps.
    # The video shows one white half-second at frame 6.
    reference = None
    for name, pts, mic, failure in [
        ("aligned", "PTS", 1, None),
        ("delayed", "PTS+0.3/TB", 1, ("presentation timestamp", 1, 14400, 0)),
        ("gap", "PTS+0.3/TB*gte(T,1)", 1, ("presentation timestamp", 1)),
        ("missing-mic", "PTS", 0, ("audio marker count", 1200, 0, 1)),
    ]:
        movie = folder / (name + ".nut")
        video = "color=black:s=64x64:r=12:d=2,drawbox=color=white:t=fill:enable='between(n,6,11)'"
        signal = f"0.16*(sin(2*PI*800*t)+{mic}*sin(2*PI*1200*t))*between(n,24000,47999)"
        ff(tool, "-f", "lavfi", "-i", video, "-f", "lavfi", "-i",
           f"aevalsrc='{signal}':s=48000:d=2", "-af", f"asetpts='{pts}'",
           "-c:v", "ffv1", "-c:a", "pcm_s16le", movie)
        pcm = ff(tool, "-i", movie, "-vn", "-f", "s16le", "-")
        assert len(pcm) == 192000
        if reference is None:
            reference = pcm
        if mic:
            assert pcm == reference
        try:
            verify(tool, movie, {"frames": 24}, [.5])
        except AssertionError as error:
            if not failure or not error.args or not isinstance(error.args[0], tuple):
                raise
            detail = error.args[0]
            assert detail[:len(failure)] == failure, detail
            if name == "gap":
                assert detail[3] > 0 and detail[2] - detail[3] == 14400, detail
            print("PASS rejected", name, detail)
        else:
            assert failure is None, name


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run with assertions enabled")
    with tempfile.TemporaryDirectory() as temp:
        check(shutil.which("ffmpeg"), Path(temp))

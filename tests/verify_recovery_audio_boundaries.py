"""Check the video cut and both audio boundaries after offline recovery."""
from pathlib import Path
import argparse
import shutil
import subprocess as sp
import sys
import tempfile

from verify_drift_recovery import decode_levels, intervals
from verify_recording_matrix import env, ff, hashes, install_encoder, rid, suffix


def verify(publish, recorder=None):
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"应用"
        # Mix only in the disposable staging area, never in an installed copy.
        if recorder is None:
            shutil.copytree(publish, app)
        else:
            shutil.copytree(publish, app, ignore=shutil.ignore_patterns("recorder"))
            shutil.copytree(recorder / "env/recorder", app / "env/recorder")
        print("editor", publish, "recorder", recorder or publish, flush=True)
        tool = install_encoder(app)
        failures = []
        for duration, pending in ((1.4, False), (2.6, False), (1.4, True), (2.6, True)):
            root = Path(tmp)/f"恢复 {duration} {pending}"
            session = root/(".FlyPin-"+"a"*32)
            session.mkdir(parents=True)
            (session/"session.lock").touch()
            (session/"size.txt").write_text("320x160")
            (session/"format.txt").write_text("ffv1-12-pcm48-mono")
            tail = "pending-000001-"+"b"*32+".part.mkv" if pending else "clip-000001-0000000024.mkv"
            for name, color, hz, length in (("clip-000000-0000000024.mkv", "black", 800, duration),
                                            (tail, "white", 1200, 2)):
                ff(tool, "-f", "lavfi", "-i", f"color={color}:s=320x160:r=12:d=2",
                   "-f", "lavfi", "-i", f"sine=f={hz}:r=48000:d={length}",
                   "-c:v", "ffv1", "-c:a", "pcm_s16le", session/name)
            original = hashes(session)
            sp.run([app/("FlyPin.Save"+suffix), "--recovery-smoke", root], env=env,
                   check=True, timeout=45)
            movie, = root.glob("*.mp4")
            assert hashes(session) == original and set(root.iterdir()) == {session, movie}
            video = ff(tool, "-i", movie, "-vf", "scale=1:1,format=gray",
                       "-fps_mode", "passthrough", "-f", "rawvideo", "-")
            assert len(video) == 48 and max(video[:24]) < 30 and min(video[24:]) > 225
            samples, levels = decode_levels(tool, movie)
            spans = {hz: intervals([v > 2000 for v in values]) for hz,values in levels.items()}
            print(rid, duration, pending, samples, spans)
            if abs(samples-192000) > 1024 or any(
                len(spans[hz]) != 1 or abs(spans[hz][0][0]-start) > 1 or abs(spans[hz][0][1]-end) > 1
                for hz,start,end in [(800,0,min(100,round(duration*50))), (1200,100,200)]
            ):
                failures.append((duration,pending))
        assert not failures, failures


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Enable Python assertions")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("--previous", type=Path, help="Prior self-contained build for this platform")
    args = parser.parse_args()
    verify(args.publish)
    if args.previous:
        verify(args.publish, args.previous)
        verify(args.previous, args.publish)
        verify(args.previous)

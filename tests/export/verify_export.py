"""Feed two lossless clips through the shared export graph, then decode the output."""
import argparse
from array import array
from pathlib import Path
import subprocess
import tempfile

from PIL import Image


def run(*args):
    return subprocess.check_output([str(x) for x in args], stderr=None, timeout=45)


def verify_video(ffmpeg, path, speed):
    # 48 distinct luma levels reveal duplication even when the frame count is correct.
    raw = run(ffmpeg, "-nostdin", "-v", "error", "-xerror", "-i", path, "-an",
              "-vf", "scale=1:1,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
    expected = [round(4 * n * 255 / 219) for n in range(6, 42)]
    assert len(raw) == 36 and all(abs(a-b) <= 2 for a, b in zip(raw, expected)), list(raw)
    audio = array("h", run(ffmpeg, "-nostdin", "-v", "error", "-xerror", "-i", path,
                           "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
    duration = len(audio) / 48000
    assert abs(duration - 3 / speed) < .05, duration
    # First clip is silent, second carries the marker tone.
    onset = next(i for i, sample in enumerate(audio) if abs(sample) > 500) / 48000
    # At original speed, catch the ~21 ms shift caused by passing PCM through
    # atempo=1. Edited speeds still use time stretching with a wider tolerance.
    tolerance = .005 if speed == 1 else .1
    assert abs(onset - 1.5 / speed) <= tolerance, (speed, onset)
    print("MP4 speed", speed, "frames", len(raw), "audio length", duration, "audio onset", onset)


def verify_animation(path):
    with Image.open(path) as image:
        assert image.size == (160, 90)
        colors = []
        milliseconds = 0
        for frame in range(image.n_frames):
            image.seek(frame)
            colors.append(image.convert("RGB").getpixel((0, 0))[0])
            milliseconds += image.info["duration"]
        assert colors[0] < 40 and colors[-1] > 180, colors
        assert abs(milliseconds - 3000) <= 100, milliseconds
        print(path.suffix, image.n_frames, "frames", milliseconds, "ms")


def test(ffmpeg, runner, folder):
    supported = b"strip_fps" in run(ffmpeg, "-hide_banner", "-h", "filter=setpts")
    print(run(ffmpeg, "-version").splitlines()[0], "strip_fps", supported, flush=True)
    manifest = folder / "clips.ffconcat"
    lines = ["ffconcat version 1.0"]
    for index, level in enumerate((0, 1)):
        clip = folder / f"sample{index}.mkv"
        run(ffmpeg, "-v", "error", "-nostdin", "-f", "lavfi", "-i",
            f"color=s=160x90:r=12:d=2,geq=lum=16+4*(N+{index*24}):cb=128:cr=128", "-f", "lavfi", "-i",
            f"sine=frequency=800:sample_rate=48000:duration=2,volume={level}",
            "-c:v", "ffv1", "-c:a", "pcm_s16le", clip)
        lines.extend(["file " + clip.name, "duration 2"])
    manifest.write_bytes(("\n".join(lines) + "\n").encode())
    for ext, speed in (("mp4", .25), ("mp4", 1), ("mp4", 4), ("gif", 1), ("webp", 1)):
        path = folder / f"render-{speed}.{ext}"
        run(*runner, ffmpeg, manifest, path, speed, supported)
        if ext == "mp4":
            verify_video(ffmpeg, path, speed)
        else:
            verify_animation(path)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--runner", nargs="+", required=True)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="FlyPin 媒体 ") as directory:
        test(args.ffmpeg, args.runner, Path(directory))

"""Independent positive and negative MP4 controls for the tail-frame check."""
from pathlib import Path
import subprocess
import tempfile

from check_record import verify


def run(path, count, tail, failure):
    levels = [85 if tail and i >= count - 3 else 235 if 12 <= i < 22 or 36 <= i < 46 else 15
              for i in range(count)]
    subprocess.run(["ffmpeg", "-v", "error", "-n", "-f", "rawvideo", "-pix_fmt", "gray",
                    "-s", "320x160", "-r", "20", "-i", "-", "-c:v", "libx264",
                    "-pix_fmt", "yuv420p", path],
                   input=b"".join(bytes([v]) * (320 * 160) for v in levels),
                   timeout=15, check=True)
    try:
        verify("ffmpeg", path, False, True)
    except AssertionError as error:
        if not failure or str(error) != failure:
            raise
        print("PASS expected rejection", count, tail, failure)
    else:
        if failure:
            raise AssertionError(f"Expected rejection for {count} frames, tail={tail}")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as folder:
        for count, tail, failure in [(60, True, None), (60, False, "tail marker lost"),
                                     (52, False, "tail marker lost"), (55, True, "unexpected duration")]:
            run(Path(folder) / f"{count}-{tail}.mp4", count, tail, failure)

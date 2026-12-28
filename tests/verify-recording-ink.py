"""Exercise two paused FFV1 clips and timed RGBA ink through offline recorder export."""
import argparse
from array import array
import math
import os
from pathlib import Path
import re
import struct
import subprocess as sp
import tempfile
import zlib


def ink(visible):
    # The capture is 319 x 159. Only the recorded video has codec padding.
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data))

    blank = bytes(319 * 4)
    red = bytes(80 * 4) + b"\xff\x00\x00\xff" * 160 + bytes(79 * 4)
    pixels = b"".join(b"\0" + (red if visible and 40 <= row < 120 else blank) for row in range(159))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", 319, 159, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b""))


def check_video(rgb, report):
    stride = 320 * 160 * 3
    times = [float(value) for value in re.findall(rb"\bn:\s*\d+\s+pts:\s*-?\d+\s+pts_time:\s*(\S+)", report)]
    if len(rgb) != 12 * stride or len(times) != 12 or any(abs(t - i / 12) > .001 for i, t in enumerate(times)):
        raise RuntimeError(f"Expected 12 video frames at 12 fps, found {len(rgb)} bytes and timestamps {times}")
    for frame in range(12):
        background = 1 if frame < 6 else 2
        for x, y, channel in [(16, 16, background), (160, 80, 0 if 4 <= frame < 8 else background)]:
            start = frame * stride + (y * 320 + x) * 3
            pixel = tuple(rgb[start:start + 3])
            if pixel[channel] < 160 or any(v > 45 for i, v in enumerate(pixel) if i != channel):
                raise RuntimeError(f"Frame {frame} at {x},{y}: expected {'RGB'[channel]}, got {pixel}")
    print("PASS 12 frames at 12 fps, ink visible only on 4..7 across clip boundary 6, background preserved")


def check_audio(pcm):
    samples = array("h", pcm)
    if abs(len(samples) - 48000) > 2048:
        raise RuntimeError(f"Expected one second of 48 kHz audio, got {len(samples)} samples")
    # Stay clear of AAC priming and the clip boundary. Each half has its own test signal.
    for start, frequency in [(4800, 640), (28800, 960)]:
        window = samples[start:start + 14400]
        step = 2 * math.pi * frequency / 48000
        level = math.hypot(*(sum(v * fn(i * step) for i, v in enumerate(window))
                             for fn in (math.cos, math.sin))) / len(window)
        if level < 500:
            raise RuntimeError(f"Missing {frequency} Hz in exported audio")
    print("PASS one-second audio and distinct 640/960 Hz signals before and after pause")


def verify(recorder):
    tool = recorder.parent.parent / "bin" / ("ffmpeg.exe" if os.name == "nt" else "ffmpeg")
    env = os.environ.copy()
    for name in ("FFREPORT", "FLYPIN_RESTORE_CAPABILITY"):
        env.pop(name, None)
    with tempfile.TemporaryDirectory(prefix="FlyPin 录屏标注 ") as folder:
        root = Path(folder)

        def ffmpeg(*args, level="error"):
            return sp.run([tool, "-nostdin", "-hide_banner", "-v", level, "-xerror", *args],
                          cwd=root, env=env, capture_output=True, timeout=25, check=True)

        (root / "size.txt").write_bytes(b"319x159")
        (root / "format.txt").write_bytes(b"ffv1-12-pcm48-mono")
        for index, (colour, frequency) in enumerate([("00cc00", 640), ("0000cc", 960)]):
            ffmpeg("-f", "lavfi", "-i", f"color=c=0x{colour}:s=320x160:r=12:d=0.5",
                   "-f", "lavfi", "-i", f"sine=frequency={frequency}:sample_rate=48000:duration=0.5",
                   "-map", "0:v:0", "-map", "1:a:0", "-c:v", "ffv1", "-pix_fmt", "yuv420p",
                   "-c:a", "pcm_s16le", "-ac", "1", "-ar", "48000", f"clip-{index:06d}-0000000006.mkv")
        for frame in (0, 4, 8):
            (root / f"ink-{frame:010d}.png").write_bytes(ink(frame == 4))
        original = {p: p.read_bytes() for p in root.iterdir()}
        job = sp.run([recorder, root, "False", "--restore", "--region", "0", "0", "319", "159"],
                     cwd=root, env=env, input=b"export\nquit\n", capture_output=True, timeout=50)
        if job.returncode or job.stdout.splitlines() != [b"READY 2 12 0", b"EXPORTED 12"]:
            raise RuntimeError((job.returncode, job.stdout, job.stderr[-1200:]))
        if (root / "ink.ffconcat").exists() or any(p.read_bytes() != data for p, data in original.items()):
            raise RuntimeError("Export changed source files or left a temporary ink manifest")
        video = ffmpeg("-i", "output.mp4", "-map", "0:v:0", "-an", "-vf", "showinfo",
                       "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1", level="info")
        check_video(video.stdout, video.stderr)
        audio = ffmpeg("-i", "output.mp4", "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "48000",
                       "-f", "s16le", "pipe:1")
        check_audio(audio.stdout)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("recorder", type=Path, help="Path to env/recorder/FlyPin.Recording.exe")
    verify(parser.parse_args().recorder.resolve(strict=True))

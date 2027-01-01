"""Capture a disposable Xvfb screen. Audio requires the CI-only isolated sink."""
import argparse
import math
import os
from pathlib import Path
import subprocess
import time
from array import array

from check_record import verify


def wait_until(deadline):
    time.sleep(max(0, deadline - time.monotonic()))


def record(path, audio):
    if os.getenv("FLYPIN_XVFB_TEST") != "1":
        raise SystemExit("Start with run-record.sh")
    display = os.environ["DISPLAY"]
    if audio and os.getenv("PULSE_SINK") != "flypin_test":
        raise SystemExit("Missing isolated sink")
    def paint(color):
        subprocess.run(["xsetroot", "-solid", color], check=True)
    paint("black")
    args = ["ffmpeg", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            "-stats_period", "0.1", "-probesize", "32", "-thread_queue_size", "512", "-f", "x11grab",
            "-framerate", "20", "-video_size", "320x160", "-draw_mouse", "0", "-i", display]
    if audio:
        args += ["-thread_queue_size", "512", "-probesize", "32", "-f", "pulse", "-fragment_size", "3840",
                 "-i", "flypin_test.monitor", "-c:a", "aac"]
    args += ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-preset", "ultrafast",
             "-tune", "zerolatency", "-t", "5", str(path)]
    with subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as capture:
        try:
            for line in capture.stdout:
                if line.startswith(b"frame="):
                    break
            else:
                raise RuntimeError("No screen frames")
            start = time.monotonic()
            for offset, color in ((.60, "white"), (1.10, "black"), (1.80, "white"), (2.30, "black")):
                wait_until(start + offset)
                paint(color)
                if color == "white" and audio:
                    pulse = array("h", (int(6000*math.sin(2*math.pi*800*i/48000)) for i in range(24000)))
                    with subprocess.Popen(["pacat", "--playback", "--raw", "--rate=48000",
                                           "--channels=1", "--latency-msec=20"], stdin=subprocess.PIPE) as emitter:
                        emitter.communicate(pulse.tobytes(), timeout=2)
                        if emitter.returncode:
                            raise RuntimeError("Test playback failed")
            wait_until(start + 3.6)
            capture.communicate(b"q", timeout=10)
            subprocess.run(["ffprobe", "-v", "error", "-show_entries",
                            "stream=codec_name,start_time,duration", str(path)], check=True)
            if capture.returncode:
                raise RuntimeError("Capture failed")
        finally:
            if capture.poll() is None:
                capture.kill()
    verify("ffmpeg", str(path), audio)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("path", type=Path)
    parser.add_argument("--audio", action="store_true")
    args = parser.parse_args()
    record(args.path, args.audio)

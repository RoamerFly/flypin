"""Run on a logged-in Mac with screen recording access, passing the FlyPin.Save executable."""
import json
import os
from pathlib import Path
import signal
import struct
import subprocess
import sys
import tempfile
import time
import uuid
from contextlib import contextmanager


@contextmanager
def start(*args):
    proc = subprocess.Popen(args, stdin=subprocess.PIPE, stdout=subprocess.PIPE)
    try:
        yield proc
    finally:
        proc.stdin.close()
        try:
            proc.wait(timeout=2)
        except subprocess.TimeoutExpired:
            proc.kill()
            proc.wait()
        proc.stdout.close()


def send(proc, command):
    proc.stdin.write((command + "\n").encode())
    proc.stdin.flush()


def frame(worker, command, color):
    send(worker, command)
    w, h = struct.unpack("<ii", worker.stdout.read(8))
    if command == "frame":
        if (w, h) not in ((320, 200), (640, 400)):
            raise ValueError((w, h))
        scale = w // 320
        x, y = 60 * scale, 35 * scale
    else:
        if (w, h) != (31, 19):
            raise ValueError((w, h))
        x, y = 0, 0
    pixels = worker.stdout.read(w * h * 4)
    if len(pixels) != w * h * 4:
        raise EOFError("short frame")
    for row in range(y, y + 19):
        for col in range(x, x + 31):
            b, g, r, a = struct.unpack_from("4B", pixels, (row * w + col) * 4)
            if a != 255 or max(abs(p - q) for p, q in zip((r, g, b), color)) > 35:
                raise ValueError((command, col, row, r, g, b, a))
    return w


def verify(target, exe, action):
    token = "FlyPin-test-" + uuid.uuid4().hex
    with start(target, token) as source:
        if source.stdout.readline() != b"READY\n":
            raise RuntimeError("AppKit window unavailable")
        time.sleep(.4)
        with start(exe, "--live-window-worker") as worker:
            header = worker.stdout.read(4)
            if not header:
                raise RuntimeError(f"Worker exited {worker.wait(timeout=2)}. Check macOS version and screen recording permission.")
            size, = struct.unpack("<i", header)
            if not 2 <= size <= 4194304:
                raise ValueError("bad list size")
            titles = json.loads(worker.stdout.read(size))
            matches = [i for i, title in enumerate(titles) if title.startswith(token + " ")]
            if len(matches) != 1:
                raise RuntimeError("Unique test window unavailable")
            send(worker, str(matches[0]))
            scale = frame(worker, "frame", (0, 255, 0)) // 320
            crop = f"area {60*scale} {35*scale} 31 19"
            for step in ("move", "cover", action):
                send(source, step)
                if source.stdout.readline() != b"OK\n":
                    raise RuntimeError(step)
                time.sleep(.4)
                if step == "move":
                    frame(worker, crop, (0, 255, 0))
                elif step == "cover":
                    frame(worker, crop, (0, 0, 255))
                    frame(worker, f"area {60*scale} {145*scale} 31 19", (255, 0, 0))
                else:
                    send(worker, crop)
                    if worker.stdout.read(1) or worker.wait(timeout=8) != 3:
                        raise RuntimeError("Unexpected frame or status after " + action)
            print("PASS Mac live window", scale, "x move, cover, asymmetric crop,", action)


def timeout(*_):
    raise TimeoutError("Mac live window timeout")


if __name__ == "__main__":
    if sys.platform != "darwin" or len(sys.argv) != 2:
        sys.exit("Usage on macOS: python3 verify_live_mac.py /path/to/FlyPin.Save")
    signal.signal(signal.SIGALRM, timeout)
    with tempfile.TemporaryDirectory() as directory:
        binary = os.path.join(directory, "target")
        swift = Path(__file__).resolve().parents[2] / "tests/platform/LiveTarget.swift"
        subprocess.run(["xcrun", "swiftc", swift, "-o", binary], check=True, timeout=120)
        for end in ("resize", "hide", "close"):
            signal.alarm(35)
            try:
                verify(binary, sys.argv[1], end)
            finally:
                signal.alarm(0)

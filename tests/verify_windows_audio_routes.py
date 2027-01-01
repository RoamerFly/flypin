"""Route changes use generated devices only. Decode the actual single-segment MP4."""
from array import array
from concurrent.futures import ThreadPoolExecutor
import math
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

from verify_recording_matrix import env, install_encoder


def verify(recording):
    with tempfile.TemporaryDirectory(prefix="FlyPin-route-") as tmp:
        app = Path(tmp) / "音源 切换"
        shutil.copytree(recording, app / "env/recorder")
        tool = install_encoder(app)
        exe = app / "env/recorder/FlyPin.Recording.exe"
        folder = app / "session"
        args = [exe, folder, "False", "--windows-pattern", "--mix", "--region", "0", "0", "320", "160"]
        marks = []
        with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                stderr=sp.PIPE, env=env, text=True) as proc:
            def expect(state, command=None):
                if command:
                    print(command, file=proc.stdin, flush=True)
                line = reader.submit(proc.stdout.readline).result(18).strip()
                assert line.split()[0] == state, (line, state)
                return line.split()

            try:
                expect("READY")
                expect("RECORDING", "start")
                start = time.monotonic()
                # The two outputs generate 800 / 1600 Hz, the microphone 1200 Hz.
                for command, expected in [
                    (None, (1, 0, 1)),
                    ("test-output-B", (0, 1, 1)),
                    ("test-output-off", (0, 0, 1)),
                    ("test-output-A", (1, 0, 1)),
                    ("test-mic-off", (1, 0, 0)),
                    ("test-mic-B", (1, 0, 0)),
                    ("mute", (1, 0, 0)),
                    ("test-output-off", (0, 0, 0)),
                    ("test-mic-A", (0, 0, 0)),
                    ("test-output-B", (0, 1, 0)),
                    ("unmute", (0, 1, 1)),
                ]:
                    if command:
                        expect({"mute": "MUTED", "unmute": "UNMUTED"}.get(command, "ROUTE"), command)
                    marks.append((time.monotonic()-start+1.3, command, expected))
                    time.sleep(1.8)
                elapsed = time.monotonic()-start
                paused = expect("PAUSED", "pause")
                assert paused[1] == "1" and abs(int(paused[2])/12-elapsed) < 1, paused
                expect("EXPORTED", "export")
                _, errors = proc.communicate("quit\n", timeout=10)
                assert proc.returncode == 0, errors
            finally:
                if proc.poll() is None:
                    proc.kill()

        events = [line for line in errors.splitlines() if line.startswith(("MONITOR_", "MIC_"))]
        print("route notifications", events)
        assert events == ["MONITOR_CHANGED", "MONITOR_DISCONNECTED", "MONITOR_CONNECTED",
                          "MIC_DISCONNECTED", "MONITOR_DISCONNECTED", "MIC_CONNECTED", "MONITOR_CONNECTED"], events
        def decode(*options):
            return sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", "-i", folder/"output.mp4",
                                    *options], timeout=30)
        frames = decode("-vf", "scale=1:1,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
        pcm = array("h", decode("-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
        assert len(frames) == int(paused[2]) and abs(len(pcm)-4000*len(frames)) <= 1024
        for seconds, command, expected in marks:
            offset = round(seconds*48000)
            window = pcm[offset:offset+4800]
            assert len(window) == 4800
            def amplitude(hz):
                phase = math.tau*hz/48000
                return round(math.hypot(*(sum(x*f(i*phase) for i,x in enumerate(window))
                                          for f in (math.sin, math.cos)))/2400)
            values = tuple(amplitude(hz) for hz in (800, 1600, 1200))
            print(command, values)
            assert all(level > 3000 if present else level < 150 for level,present in zip(values,expected))
        print("PASS output switch, separate outages, pinned microphone, muted reconnect", len(frames), len(pcm))


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        sys.exit("Use Windows Python with assertions enabled")
    verify(Path(sys.argv[1]))

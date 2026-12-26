"""Check drift of repeated mute boundaries in a one-minute synthetic Windows session."""
from array import array
from concurrent.futures import ThreadPoolExecutor
import math
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def verify(build, encoder):
    assert sys.platform == "win32"
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"混录 时序"
        shutil.copytree(build/"env/recorder", app/"env/recorder")
        exe = app/"env/recorder/FlyPin.Recording.exe"
        tool = app/"env/bin/ffmpeg.exe"
        tool.parent.mkdir()
        shutil.copy2(encoder, tool)
        folder = app/"session"
        args = [exe, folder, "False", "--windows-pattern", "--mix", "--region", "0", "0", "320", "160"]
        changes = []
        with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                env=dict(os.environ, PATH=""), text=True) as proc:
            def expect(state, command=None):
                if command:
                    proc.stdin.write(command+"\n")
                    proc.stdin.flush()
                line = reader.submit(proc.stdout.readline).result(25)
                assert line.startswith(state), (state, line)
                return line.split()
            try:
                expect("READY")
                requested = time.monotonic()
                expect("RECORDING", "start")
                start = time.monotonic()
                for i in range(1, 13):
                    time.sleep(max(0, start+5*i-time.monotonic()))
                    expect("MUTED","mute") if i%2 else expect("UNMUTED","unmute")
                    changes.append(time.monotonic()-start)
                    print("change", i, round(changes[-1], 3), flush=True)
                time.sleep(2)
                total = int(expect("PAUSED", "pause")[2])
                expect("EXPORTED", "export")
                proc.communicate("quit\n", timeout=10)
                assert proc.returncode == 0
            finally:
                if proc.poll() is None:
                    proc.kill()

        def decode(*options):
            return sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", "-i", folder/"output.mp4",
                                    *options], timeout=45)
        video = decode("-vf", "scale=1:1,format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
        pcm = array("h", decode("-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"))
        assert len(video) == total and total >= 60*12 and abs(len(pcm)-4000*total) <= 1024
        # Both tones complete an integral number of cycles in each 20 ms block.
        def amplitude(hz):
            phase = math.tau*hz/48000
            filters = [[f(i*phase) for i in range(960)] for f in (math.sin, math.cos)]
            for n in range(0, len(pcm)-959, 960):
                block = pcm[n:n+960]
                yield math.hypot(*(sum(x*y for x,y in zip(block, filt)) for filt in filters))/480
        system = list(amplitude(800))
        mic = list(amplitude(1200))
        end = int((changes[-1]+1)*50)
        assert min(system[25:end]) > 2500, min(system[25:end])
        edges = [i/50 for i in range(25, end) if (mic[i] > 3000) != (mic[i-1] > 3000)]
        assert len(edges)==len(changes), edges
        offsets = [round((edge-change)*1000) for edge, change in zip(edges, changes)]
        startup = round((start - requested)*1000)
        print("start acknowledgement ms", startup, "offsets from start request ms", [x-startup for x in offsets])
        print("frames", total, "samples", len(pcm), "mute offsets ms", offsets)
        # Measure cumulative drift separately from encoder startup and device latency.
        assert max(offsets)-min(offsets) <= 84, offsets
        print("PASS Windows synthetic mix: 12 transitions, spread ms", max(offsets)-min(offsets))


if __name__ == "__main__":
    verify(Path(sys.argv[1]), sys.argv[2])

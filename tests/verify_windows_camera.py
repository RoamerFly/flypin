"""Exercise the Windows recorder with generated inputs only. No camera or desktop access."""
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import os
import shutil
import subprocess as sp
import sys
import tempfile
import time


def verify(publish, encoder):
    assert sys.platform == "win32"
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp) / "测试 视频"
        shutil.copytree(publish/"env/recorder", app/"env/recorder")
        exe = app/"env/recorder/FlyPin.Recording.exe"
        tool = app/"env/bin/ffmpeg.exe"
        tool.parent.mkdir()
        shutil.copy2(encoder, tool)
        for corner in range(4):
            folder = app/str(corner)
            drop = corner == 3
            audio = ["--mix"] if corner % 2 else []
            args = [exe, folder, "False", "--windows-pattern", *audio, "--pip", str(corner),
                    "--camera", "fixture", "--region", "0", "0", "320", "160"]
            env = dict(os.environ, PATH="", FLYPIN_XVFB_CAMERA="1", FLYPIN_CAMERA_DROP=str(int(drop)))
            with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                    stderr=sp.PIPE, env=env, text=True, errors="replace") as proc:
                def expect(state, command=None):
                    if command:
                        proc.stdin.write(command+"\n")
                        proc.stdin.flush()
                    line = reader.submit(proc.stdout.readline).result(18)
                    assert line.startswith(state), (state, line, proc.poll())
                    return line.split()
                ends = [0]
                try:
                    expect("READY")
                    for segment in range(2 if drop else 1):
                        expect("RECORDING", "start")
                        time.sleep(2.8 if drop else 1.3)
                        ends.append(int(expect("PAUSED", "pause")[2]))
                    expect("EXPORTED", "export")
                    _, report = proc.communicate("quit\n", timeout=10)
                    assert proc.returncode == 0
                finally:
                    if proc.poll() is None:
                        proc.kill()
                        proc.wait()
                        print(proc.stderr.read())
            assert report.count("CAMERA_CONNECTED") == len(ends)-1, report
            if drop:
                assert report.count("CAMERA_LOST") == 2, report
            def decode(*options):
                return sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", "-i",
                                        folder/"output.mp4", *options], timeout=20)
            raw = decode("-vf", "format=gray", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
            assert len(raw) == 320*160*ends[-1]
            if audio:
                pcm = decode("-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-")
                assert abs(len(pcm)//2 - ends[-1]*4000) <= 1024
            def visible(frame):
                result = []
                for index in range(4):
                    x = 6 if index % 2 else 275
                    y = 126 if index < 2 else 6
                    pixels = b"".join(raw[offset:offset+38] for offset in
                                      ((frame*160+row)*320+x for row in range(y, y+28)))
                    if max(pixels)-min(pixels) > 80:
                        result.append(index)
                    else:
                        assert 65 < min(pixels) <= max(pixels) < 90
                return result
            for start, end in zip(ends, ends[1:]):
                assert visible(start+8) == [corner], (corner, start, visible(start+8))
                assert visible(end-1) == ([] if drop else [corner]), (corner, end, visible(end-1))
            print("PASS corner", corner, "audio", bool(audio), "device loss", drop, "frames", ends, flush=True)


if __name__ == "__main__":
    verify(Path(sys.argv[1]), Path(sys.argv[2]))

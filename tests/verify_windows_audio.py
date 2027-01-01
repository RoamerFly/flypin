"""Windows-only encoder smoke using a generated video and synthetic WASAPI substitutes."""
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


def levels(samples, seconds):
    start = round(seconds * 48000)
    window = samples[start:start+9600]
    assert len(window) == 9600, (len(samples), seconds)
    def level(hz):
        phase = math.tau * hz / 48000
        return round(2 * math.hypot(*(sum(v * f(i*phase) for i, v in enumerate(window))
                                     for f in (math.sin, math.cos))) / len(window))
    return level(800), level(1200)


def verify(publish, encoder, marked=False):
    assert sys.platform == "win32"
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp) / "音频 测试"
        shutil.copytree(publish/"env/recorder", app/"env/recorder")
        exe = app/"env/recorder/FlyPin.Recording.exe"
        tool = app/"env/bin/ffmpeg.exe"
        tool.parent.mkdir()
        shutil.copy2(encoder, tool)
        for name in ["NAudio.Core.dll","NAudio.Wasapi.dll"]:
            assert (exe.parent/name).stat().st_size > 10000
        def check_markers():
            assert all(stream.read_bytes() == marker for stream in streams)
            assert all(path.stat().st_size > 0 for path in files)
        if marked:
            # Emulate a downloaded ZIP extracted to an NTFS directory. Leave the
            # markers in place until this temporary copy is discarded.
            files = [p for p in app.rglob("*") if p.is_file()]
            streams = [Path(str(p)+":Zone.Identifier") for p in files]
            marker = b"[ZoneTransfer]\r\nZoneId=3\r\n"
            for stream in streams:
                stream.write_bytes(marker)
            check_markers()
        for mode in ("--monitor","--mic","--mix"):
            folder = app/mode
            args = [exe,folder,"False","--windows-pattern",mode,"--region","0","0","320","160"]
            with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                    env=dict(os.environ,PATH=""), text=True) as proc:
                def expect(state, command=None):
                    if command:
                        proc.stdin.write(command+"\n")
                        proc.stdin.flush()
                    line = reader.submit(proc.stdout.readline).result(18)
                    print(mode, line.strip(), flush=True)
                    assert line.startswith(state), (state, line)
                    return line.split()
                try:
                    expect("READY")
                    expect("RECORDING", "start")
                    time.sleep(1.35)
                    if mode != "--monitor":
                        expect("MUTED", "mute")
                        time.sleep(1.25)
                    split = int(expect("PAUSED", "pause")[2])
                    time.sleep(.4)
                    expect("RECORDING", "start")
                    time.sleep(1.15)
                    if mode != "--monitor":
                        expect("UNMUTED","unmute")
                        time.sleep(1.45)
                    total = int(expect("PAUSED", "pause")[2])
                    expect("EXPORTED", "export")
                    proc.communicate("quit\n", timeout=10)
                    assert proc.returncode == 0
                finally:
                    if proc.poll() is None:
                        proc.kill()
            def decode(*options):
                return sp.check_output([tool,"-nostdin","-v","error","-xerror","-i",folder/"output.mp4",*options],timeout=20)
            frames = decode("-vf","scale=1:1,format=gray","-fps_mode","passthrough","-f","rawvideo","-")
            pcm = array("h", decode("-vn","-ac","1","-ar","48000","-f","s16le","-"))
            assert len(frames)==total and abs(len(pcm)-total*4000)<=1024, (len(frames),total,len(pcm))
            markers = [.55, split/12-.65, split/12+.5, total/12-.65]
            values = [levels(pcm,t) for t in markers]
            print(mode, "levels", values, "samples", len(pcm),flush=True)
            for i,(system,mic) in enumerate(values):
                assert (system > 3000 if mode!="--mic" else system < 100)
                assert (mic > 3000 if mode!="--monitor" and i in (0,3) else mic < 100)
            print("PASS Windows generated audio",mode,"frames",total,flush=True)
        if marked:
            check_markers()
            print("PASS Internet zone markers retained on",len(files),"files")


if __name__ == "__main__":
    marked = "--marked" in sys.argv[2:]
    if marked:
        sys.argv.remove("--marked")
    if len(sys.argv)==3:
        tool = sys.argv[2]
    else:
        from imageio_ffmpeg import get_ffmpeg_exe
        tool = get_ffmpeg_exe()
    verify(Path(sys.argv[1]), tool, marked)

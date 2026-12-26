"""Verify the Mac toolbar on a disposable native desktop."""
import os
import signal
import time
import ctypes
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
from imageio_ffmpeg import get_ffmpeg_exe
from PIL import Image

assert sys.platform == "darwin" and os.environ.get("GITHUB_ACTIONS") == "true"
app = Path(sys.argv[1]).resolve()
tool = app/"env/bin/ffmpeg"
tool.parent.mkdir(exist_ok=True)
shutil.copy2(get_ffmpeg_exe(), tool)
tool.chmod(0o755)
with tempfile.TemporaryDirectory() as tmp:
    original = Path(tmp)/"input.png"
    Image.new("RGB", (80, 80), "purple").save(original)
    target = Path(tmp)/"录制 测试"
    result = sp.run([app/"FlyPin.Save", "--mac-record-smoke", original, target], timeout=95)
    if (target/"failure.txt").exists():
        print((target/"failure.txt").read_text())
    result.check_returncode()
    movie, = target.glob("*.mp4")
    raw = sp.check_output([tool, "-v", "error", "-xerror", "-i", movie, "-fps_mode",
                           "passthrough", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], timeout=25)
    width, height = map(int, (target/'crop.txt').read_text().split())
    length = width*height*3
    assert len(raw)%length == 0
    colors = []
    unexpected = []
    for pos in range(0, len(raw), length):
        image = Image.frombytes("RGB", (width, height), raw[pos:pos+length]).resize((320, 160))
        box = image.convert("L").point(lambda x: 255 if x > 18 else 0).getbbox()
        if not box or not all(abs(a-b)<=3 for a,b in zip(box,(32,24,288,136))):
            unexpected.append((pos//length,box))
            if len(unexpected)==1 or unexpected[-1][1]!=unexpected[-2][1]:
                print("Unexpected crop",unexpected[-1])
                for y in range(0,160,16):
                    print(y,[image.getpixel((x,y)) for x in range(0,320,32)])
        rgb = image.crop((40,32,280,128)).resize((1, 1)).getpixel((0, 0))
        if max(rgb)<=200 or sorted(rgb)[1]>=55: unexpected.append((pos//length,rgb))
        colors.append(rgb.index(max(rgb)))
    print("Mac capture frames", colors)
    assert not unexpected, unexpected
    assert colors == sorted(colors) and 0 not in colors
    assert colors.count(1)>=18 and colors.count(2)>=18
    assert not list(target.glob(".FlyPin-*"))
    print("PASS ScreenCaptureKit crop, static frames, pause, resume and MP4 export")

    # On a disposable Mac, interrupt the helper with the parent still waiting
    # for input. It must stop reporting a live recording without a pause click.
    class Bounds(ctypes.Structure):
        _fields_ = [(key, ctypes.c_double) for key in ("x", "y", "w", "h")]
    cg = ctypes.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
    cg.CGDisplayBounds.restype = Bounds
    b = cg.CGDisplayBounds(cg.CGMainDisplayID())
    width, height = str(int(b.w)), str(int(b.h))
    worker = app/"env/recorder/FlyPin.Recording"
    session = Path(tmp)/"interrupted"
    args = [worker, session, "False", "--mac", "0", "0", width, height, width, height,
            "--region", "80", "80", "320", "160"]
    with sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE, text=True) as proc:
        try:
            assert proc.stdout.readline().startswith("READY")
            print("start", file=proc.stdin, flush=True)
            assert proc.stdout.readline().strip()=="RECORDING"
            time.sleep(2)
            entries = sp.check_output(["ps", "-axo", "ppid=,pid=,comm="], text=True).splitlines()
            helper, = [int(parts[1]) for line in entries if len(parts:=line.split(None,2))==3
                       and parts[0]==str(proc.pid) and Path(parts[2]).name=="FlyPin.Capture"]
            os.kill(helper, signal.SIGKILL)
            assert proc.wait(timeout=8)==4
            assert "INTERRUPTED" in proc.stdout.read()
        finally:
            if proc.poll() is None:
                proc.kill()
    restored = sp.run([worker,session,"False","--restore","--region","0","0","320","160"],
                      input="recover\nexport\nquit\n", text=True, capture_output=True, timeout=20)
    print(restored.stdout, restored.stderr)
    restored.check_returncode()
    count = int(restored.stdout.split("EXPORTED ")[1].split()[0])
    decoded = sp.check_output([tool,"-v","error","-xerror","-i",session/"output.mp4",
                               "-vf","scale=1:1,format=gray","-fps_mode","passthrough","-f","rawvideo","-"])
    assert len(decoded)==count and count>=18, (count,len(decoded))
    print("PASS capture process loss and offline export")

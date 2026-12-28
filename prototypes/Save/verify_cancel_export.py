"""Cancel two active offline exports through an isolated X11 recovery dialog."""
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import time

from PIL import Image
from ime_x11 import focus, keys
import office_x11 as ui
from verify_recovery import digest

if len(sys.argv) == 2:
    os.environ["FLYPIN_CANCEL_PACKAGE"] = str(Path(sys.argv[1]).resolve())
home = ui.launch(timeout=210)
app = Path.cwd()
shutil.copytree(Path(os.environ["FLYPIN_CANCEL_PACKAGE"])/"env/recorder", app/"env/recorder")
(app/"env/bin").mkdir()
tool = app/"env/bin/ffmpeg"
shutil.copy2(shutil.which("ffmpeg"), tool)
Image.new("RGB", (80, 60), "teal").save(home/"sample.png")
session = app/(".FlyPin-" + "e"*32)
session.mkdir()
(session/"session.lock").touch()
(session/"format.txt").write_text("ffv1-12-pcm48-mono")
(session/"size.txt").write_text("640x360")
source = session/("pending-000000-"+"d"*32+".part.mkv")
sp.run([tool, "-v", "error", "-f", "lavfi", "-i", "testsrc2=s=640x360:r=12:d=90",
        "-f", "lavfi", "-i", "sine=frequency=800:sample_rate=48000:duration=90",
        "-c:v", "ffv1", "-c:a", "pcm_s16le", source], timeout=60, check=True)
original = digest(session)


def wait_for(probe):
    deadline = time.monotonic()+45
    while time.monotonic()<deadline:
        if probe():
            return
        time.sleep(.02)
    raise TimeoutError(list(app.glob(".recover-*/*")))


def children(pid):
    result = set()
    for file in Path(f"/proc/{pid}/task").glob("*/children"):
        try:
            result.update(int(s) for s in file.read_text().split())
        except FileNotFoundError:
            pass
    return result


with sp.Popen(["./FlyPin.Save", home/"sample.png"]) as process:
    try:
        focus("保存图片")
        keys("ctrl+shift+e")
        w,h,x,y = focus("恢复录屏")
        for method in ("Esc", "button"):
            ui.click(x+w-72,y+h-39)
            wait_for(lambda: any(app.glob(".recover-*/*.mp4")))
            workers = [pid for pid in children(process.pid)
                       if Path(f"/proc/{pid}/exe").resolve().name=="FlyPin.Recording"]
            worker, = workers
            encoders = [pid for pid in children(worker)
                        if Path(f"/proc/{pid}/exe").resolve().name=="ffmpeg"]
            assert encoders
            if method == "Esc":
                keys("Escape")
            else:
                ui.click(x+w-172,y+h-39)
            w,h,x,y = focus("恢复录屏 · 已取消")
            wait_for(lambda: all(not Path(f"/proc/{pid}/exe").exists() for pid in workers+encoders))
            assert digest(session)==original and not list(app.glob(".recover-*"))
            assert not list(app.glob("*.mp4"))
            print("PASS", method, "stopped active encoder and recorder, source intact, no partial output")
        ui.click(x+w-72,y+h-39)
        wait_for(lambda: any(app.glob("FlyPin_恢复_*.mp4")) and not list(app.glob(".recover-*")))
        movie, = app.glob("*.mp4")
        frames = sp.check_output([tool, "-v", "error", "-xerror", "-i", movie, "-vf",
            "scale=1:1,format=gray", "-f", "rawvideo", "-"],timeout=30)
        assert len(frames)==1080 and digest(session)==original
        print("PASS same-dialog retry, 1080 frames")
    finally:
        process.terminate()

"""Verify the Mac toolbar on a disposable native desktop."""
import os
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
    length = 320*160*3
    assert len(raw)%length == 0
    colors = []
    for pos in range(0, len(raw), length):
        image = Image.frombytes("RGB", (320, 160), raw[pos:pos+length])
        rgb = image.resize((1, 1)).getpixel((0, 0))
        assert max(rgb)>200 and sorted(rgb)[1]<55, rgb
        colors.append(rgb.index(max(rgb)))
    print("Mac capture frames", colors)
    assert colors == sorted(colors) and 0 not in colors
    assert colors.count(1)>=18 and colors.count(2)>=18
    assert not list(target.glob(".FlyPin-*"))
    print("PASS ScreenCaptureKit crop, static frames, pause, resume and MP4 export")

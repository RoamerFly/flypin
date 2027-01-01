"""Exercise delayed capture and physical-pixel selection under private Xvfb."""
import io
import os
from pathlib import Path
import subprocess as sp
import time
from xml.etree import ElementTree as ET
from zipfile import ZipFile

import office_x11 as ui

ui.launch()
assert os.geteuid() != 0
data = Path("env/data")
settings = data/"settings.xml"
settings.write_text("<Preferences><Delay>3</Delay></Preferences>")
old = settings.read_bytes()
ranges = data/"capture-regions-v2.txt"
folder = data/"history"
# A normal boot is tray-only. Open an explicit, unrelated document so the
# test also checks that an active workbench survives the capture.
draft = ui.Image.new("RGB",(187,93),(255,139,95))
draft.save("source.png")
process = sp.Popen(["./FlyPin.Save","source.png"])


def focus(name):
    win = ui.window(name)[0]
    ui.flush(.35)
    ui.x.XSetInputFocus(ui.d,win,2,0)
    ui.flush()


def key(*keys):
    sp.run(["xdotool","key",*keys],check=True)
    ui.flush(.15)


def paint(color):
    target = ui.x.XCreateSimpleWindow(ui.d,ui.x.XDefaultRootWindow(ui.d),78,78,330,170,0,0,color)
    ui.x.XMapWindow(ui.d,target)
    ui.flush(.25)


try:
    paint(0x114422)
    focus("截图与复拍")
    key("alt+1")
    focus("自定义截图")
    key("Escape")
    focus("截图与复拍")
    key("alt+1")
    focus("自定义截图")
    key("Return")
    focus("延时截图")
    key("Escape")
    focus("截图与复拍")
    ui.flush(3.5)
    assert not ranges.exists() and not list(folder.glob("*.flypin"))
    print("PASS cancel dialog and countdown")
    key("alt+1")
    focus("自定义截图")
    start = time.monotonic()
    key("Return")
    focus("延时截图")
    ui.flush(.6)
    paint(0x224488)
    focus("选择截图区域")
    assert 3 <= time.monotonic()-start < 8
    ui.move(80,80)
    ui.button(1,1)
    ui.move(400,240)
    ui.button(1,0)
    ui.flush(.2)
    focus("选择截图区域")
    key("Right","Down","ctrl+Left","ctrl+Down","shift+Right","shift+Up","Return")
    focus("截图与复拍")
    assert ranges.read_text().splitlines() == ["80,82,320,160"], ranges.read_text()
    path, = folder.glob("*.flypin")
    with ZipFile(path) as archive:
        box = ET.fromstring(archive.read("review.xml")).find("Anchor/Selection")
        assert tuple(int(box.findtext(k)) for k in ("X","Y","Width","Height")) == (80,82,320,160)
        image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGB")
        assert image.size == (320,160) and image.getcolors() == [(51200,(34,68,136))]
    assert settings.read_bytes() == old
    print("PASS delayed frame, staged preview, movement, expansion and contraction")
    key("F1")
    focus("选择截图区域")
    key("r","Left","Escape")
    focus("截图与复拍")
    assert ranges.read_text().splitlines() == ["80,82,320,160"]
    assert list(folder.glob("*.flypin")) == [path]
    print("PASS immediate F1 and recalled region adjustment cancellation")
    key("alt+1")
    focus("自定义截图")
    key("ctrl+a","6","1","Return")
    focus("自定义截图")
    key("ctrl+a","0")
    start = time.monotonic()
    key("Return")
    focus("选择截图区域")
    assert time.monotonic()-start < 3
    key("Escape")
    focus("截图与复拍")
    assert settings.read_bytes() == old and list(folder.glob("*.flypin")) == [path]
    print("PASS 61 rejected, zero seconds skips countdown, no legacy changes")
finally:
    process.terminate()
    process.wait(timeout=6)

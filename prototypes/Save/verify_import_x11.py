"""Migrate a synthetic Windows profile through the GUI on a private Xvfb desktop."""
import ctypes as c
import io
import json
from pathlib import Path
import subprocess as sp
import time
from zipfile import ZipFile

import office_x11 as ui
from file_card_x11 import key


home = ui.launch()
data = Path("env/data")
state = data/".profile-import"
legacy = home/"legacy"
source = legacy/"env/data"
(source/"history").mkdir(parents=True)
(source/"settings.xml").write_text(
    "<Preferences><Theme>Dark</Theme><HistoryLimit>43</HistoryLimit>"
    "<Hotkeys>false</Hotkeys><CaptureKey>Ctrl+F4</CaptureKey>"
    "<QuickFolder>pictures</QuickFolder><VisionEndpoint>excluded</VisionEndpoint></Preferences>")
(source/"capture-regions.txt").write_text("-120,10,80,32\n")
(source/"image-save.xml").write_text(
    "<ImageSaveHistory><LastFolder>pictures</LastFolder><LastFormat>.jpg</LastFormat>"
    "<Favorites><string>pictures</string></Favorites></ImageSaveHistory>")
image = ui.Image.new("RGB", (180, 100), "#21826a")
image.paste("#eac355", (36, 12, 98, 70))
encoded = io.BytesIO()
image.save(encoded, format="PNG")
png = encoded.getvalue()
review = source/"history/sample.flypin"
with ZipFile(review, "w") as archive:
    archive.writestr("review.xml", "<ReviewInfo><Captured>2026-01-02T03:04:05</Captured>"
                     "<Marks/><Note>fixture</Note></ReviewInfo>")
    archive.writestr("baseline.png", png)
with ZipFile(source/"pins.flypins", "w") as archive:
    archive.writestr("pins.xml", """<ArrayOfPinRecord>
      <PinRecord><Bounds><X>30</X><Y>42</Y><Width>180</Width><Height>100</Height></Bounds>
      <Visible>true</Visible><Groups><string>导入</string></Groups>
      <Marks><Mark><Kind>box</Kind><A><X>12</X><Y>9</Y></A><B><X>150</X><Y>88</Y></B></Mark></Marks>
      </PinRecord><PinRecord><Closed>true</Closed><Visible>true</Visible></PinRecord>
      </ArrayOfPinRecord>""")
    archive.writestr("0.png", png)
    archive.writestr("1.png", png)


def snapshot():
    return {p.relative_to(source): p.read_bytes() for p in source.rglob("*") if p.is_file()}


def wait_for(condition, label):
    stop = time.monotonic() + 12
    while not condition():
        if app.poll() is not None or time.monotonic() > stop:
            raise AssertionError((label, app.poll(), [p.name for p in state.rglob("*")]))
        ui.flush(.1)


def close_app(window):
    # Xvfb does not run a window manager. Send the normal close request directly.
    class ClientMessage(c.Structure):
        _fields_ = [("type", c.c_int), ("serial", c.c_ulong), ("send", c.c_int),
                    ("display", c.c_void_p), ("window", c.c_ulong), ("message", c.c_ulong),
                    ("format", c.c_int), ("data", c.c_long*5)]

    storage = (c.c_long*24)()
    msg = ClientMessage.from_buffer(storage)
    msg.type, msg.display, msg.window, msg.format = 33, ui.d, window, 32
    msg.message = ui.x.XInternAtom(ui.d, b"WM_PROTOCOLS", 0)
    msg.data[0] = ui.x.XInternAtom(ui.d, b"WM_DELETE_WINDOW", 0)
    ui.x.XSendEvent(ui.d, window, 0, 0, c.byref(storage))
    ui.flush()
    assert app.wait(timeout=10) == 0


before = snapshot()
current = (data/"image-save.xml").read_bytes()
app = sp.Popen(["./FlyPin.Save"])
try:
    editor = ui.window("保存图片")[0]
    ui.flush(.6)
    key(editor, "ctrl+alt+i")
    dialog = ui.window("迁移旧版资料")[0]
    key(dialog, "ctrl+a")
    sp.run(["xdotool", "type", "--delay", "35", str(legacy)], check=True, timeout=8)
    key(dialog, "Tab", "Tab", "space")
    key(dialog, "ctrl+Return")
    wait_for(lambda: any(state.glob("*/new/pin-prototype/*.json")), "check copy")
    ui.flush(.5)
    assert not (state/"pending").exists()
    assert not (data/"theme.txt").exists() and (data/"image-save.xml").read_bytes() == current
    key(dialog, "ctrl+Return")
    wait_for((state/"pending").is_file, "confirm")
    job = (state/"pending").read_text()
    assert (state/job/"new/theme.txt").read_text() == "Dark"
    assert snapshot() == before and not (data/"theme.txt").exists()
    assert not (data/"pin-prototype").exists() and not list((data/"history").glob("*.flypin"))
    print("PASS migration staged and confirmed without modifying either active or source data")
    key(dialog, "Escape")
    close_app(editor)

    app = sp.Popen(["./FlyPin.Save"])
    editor = ui.window("保存图片")[0]
    wait_for((state/"last").is_file, "activate")
    assert (state/"last").read_text() == job and not (state/"pending").exists()
    assert (state/job/"old/image-save.xml").read_bytes() == current
    assert (data/"theme.txt").read_text() == "Dark"
    assert (data/"history-limit.txt").read_text() == "43"
    assert (data/"global-f1").read_text() == "0"
    assert json.loads((data/"shortcuts.json").read_bytes())[0] == "Ctrl+F4"
    assert json.loads((data/"quick-save.json").read_bytes())["Folder"] == "pictures"
    assert "<string>pictures</string>" in (data/"image-save.xml").read_text()
    assert not (data/"settings.xml").exists()
    assert (data/"capture-regions-v2.txt").read_text().strip() == "-120,10,80,32"
    archive, = (data/"history").glob("*.flypin")
    assert archive.read_bytes() == review.read_bytes()
    layout, = (data/"pin-prototype").glob("*.json")
    assert json.loads(layout.read_bytes())["Groups"] == ["导入"]
    assert layout.with_suffix(".png").read_bytes() == png
    mark, = json.loads(layout.with_suffix(".ink").read_bytes())["Marks"]
    assert mark["Tool"] == 0 and mark["Points"][1] == {"X": 150, "Y": 88}
    ui.window("FlyPin 贴图")
    assert snapshot() == before
    print("PASS restart applied preferences, backup, regions, exact review, one visible editable grouped pin, source unchanged")
    close_app(editor)
finally:
    if app.poll() is None:
        app.terminate()
        app.wait(timeout=8)

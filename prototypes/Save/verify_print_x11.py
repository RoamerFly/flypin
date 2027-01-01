"""Only preview synthetic pages in a disposable Xvfb session. Never request a print job."""
import os
import re
from pathlib import Path
import subprocess as sp
import time
from PIL import Image, ImageGrab
import office_x11 as ui
from file_card_x11 import key

home = ui.launch()
proof = os.getenv("FLYPIN_PRINT_PROOF")
source = home / "彩色长图.png"
# The A4 content box is 523 x 770 points. Each colour fills one exact page.
colours = ((202, 45, 75), (25, 165, 94), (49, 98, 215))
long_image = Image.new("RGB", (523, 770 * 3))
for index, colour in enumerate(colours):
    long_image.paste(colour, (0, index * 770, 523, (index + 1) * 770))
long_image.save(source)
original = source.read_bytes()


def frame(bounds, label, visible):
    xid, width, height, _, _ = bounds
    deadline = time.monotonic() + 12
    while True:
        # Xvfb can map at +10+10 before Avalonia centers the window.
        info = sp.check_output(["xwininfo", "-id", str(xid)], text=True, timeout=3)
        x, y = (int(re.search(r"Absolute upper-left " + axis + r":\s*(-?\d+)", info).group(1))
                for axis in ("X", "Y"))
        shot = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).crop((x, y, x + width, y + height)).convert("RGB")
        counts = dict((rgb, n) for n, rgb in shot.getcolors(width * height))
        hits = [counts.get(colour, 0) for colour in colours]
        # Ignore interpolation around page boundaries; require large solid areas.
        if [i for i, n in enumerate(hits) if n > 2000] == visible:
            if proof:
                shot.save(Path(proof) / (label + ".png"))
            return
        assert app.poll() is None and time.monotonic() < deadline, (label, hits)
        ui.flush(.15)


app = sp.Popen(["./FlyPin.Save", str(source)])
try:
    editor = ui.window("截图与复拍")
    frame(editor, "editor", [0, 1, 2])
    key(editor[0], "ctrl+shift+p")
    dialog = ui.window("打印预览")
    frame(dialog, "fit", [0, 1, 2])
    print("PASS Ctrl+Shift+P shows complete fitted image on one sheet")
    # Initial focus is the scale selector. No mouse clicks or accept keys.
    key(dialog[0], "Down")
    frame(dialog, "page1", [0])
    key(dialog[0], "Next")
    frame(dialog, "page2", [1])
    key(dialog[0], "Next")
    frame(dialog, "page3", [2])
    key(dialog[0], "Prior")
    frame(dialog, "back", [1])
    print("PASS long image split at A4 boundaries, PageDown and PageUp show matching colours")
    key(dialog[0], "Escape")
    assert "打印预览" not in sp.check_output(["xwininfo", "-root", "-tree"], text=True)
    assert ui.window("截图与复拍")[0] == editor[0]
    frame(editor, "returned", [0, 1, 2])
    assert source.read_bytes() == original and not list(home.rglob("*.pdf"))
    print("PASS Escape restores editor, source unchanged, no PDF written")
finally:
    app.terminate()
    app.wait(timeout=8)

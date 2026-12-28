"""Settings smoke in a private Xvfb session and disposable profile only."""
import os
from pathlib import Path
import subprocess as sp
from PIL import ImageGrab
import office_x11 as ui
from file_card_x11 import key

home = ui.launch()
proof = os.getenv("FLYPIN_SETTINGS_PROOF")
data = Path("env/data")
legacy = data / "settings.xml"
legacy.write_text("<Preferences><Theme>Light</Theme></Preferences>")
original = legacy.read_bytes()
theme = data / "theme.txt"


def screenshot(name, bounds):
    _, w, h, x, y = bounds
    ui.flush(.55)
    image = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).crop((x, y, x + w, y + h)).convert("RGB")
    if proof:
        image.save(Path(proof) / (name + ".png"))
    return image


def launch():
    return sp.Popen(["./FlyPin.Save"])


app = launch()
try:
    editor = ui.window("保存图片")
    assert screenshot("editor-light", editor).getpixel((12, 75)) == (255, 255, 255)
    key(editor[0], "alt+s")
    settings = ui.window("FlyPin 设置")
    screenshot("preferences", settings)
    assert not theme.exists()
    # The theme combo receives initial focus. Changing the selection applies it immediately.
    key(settings[0], "Down")
    screenshot("preferences-dark", settings)
    assert theme.read_text() == "Dark"
    key(settings[0], "Escape")
    assert screenshot("editor-dark", editor).getpixel((12, 75)) == (23, 33, 31)
    print("PASS Alt+S, light to dark at runtime and close")
    app.terminate()
    app.wait(timeout=8)
    app = launch()
    editor = ui.window("保存图片")
    assert screenshot("editor-reopened", editor).getpixel((12, 75)) == (23, 33, 31)
    assert legacy.read_bytes() == original and not (home / "config/autostart").exists()
    print("PASS dark theme after restart, original settings and login entries untouched")
finally:
    app.terminate()
    app.wait(timeout=8)

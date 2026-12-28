"""Join two copies of a synthetic image and compare the exported PNG on private Xvfb."""
import json
from pathlib import Path
import subprocess as sp
import time

from PIL import Image
import office_x11 as ui
from file_card_x11 import key


home = ui.launch()
source = home / "拼图样本.png"
output = home / "拼接结果.png"
sample = Image.new("RGB", (213, 97), (24, 73, 116))
sample.paste((225, 91, 20), (3, 7, 110, 81))
sample.paste((69, 215, 137), (112, 88, 213, 97))
sample.save(source)
original = source.read_bytes()
Path("env/data/quick-save.json").write_text(json.dumps({
    "Folder": str(home), "Template": output.name, "Overwrite": False, "Notify": False
}))


def set_gap(dialog):
    # Tab through the toolbar to its only text input. Its exact position varies
    # with the CJK font selected by the system.
    for _ in range(12):
        key(dialog, "Tab", "ctrl+a", "ctrl+c")
        clip = sp.run(["xclip", "-selection", "clipboard", "-o", "-t", "UTF8_STRING"],
                      capture_output=True, timeout=5)
        if clip.returncode == 0 and clip.stdout.rstrip(b"\0") == b"0":
            key(dialog, "ctrl+a", "7")
            return
    raise AssertionError("Gap field was not reachable through keyboard navigation")


app = sp.Popen(["./FlyPin.Save", str(source)])
try:
    editor = ui.window("保存图片")[0]
    ui.flush(.85)
    key(editor, "ctrl+j")
    dialog, w, h, x, y = ui.window("多图拼接")
    ui.flush(.4)
    for _ in range(2):
        ui.click(x + 163, y + 35)  # 加入当前图片
        ui.flush(.3)
    set_gap(dialog)
    ui.click(x + w - 77, y + h - 35)  # 在编辑器中打开
    for _ in range(80):
        if "多图拼接" not in sp.check_output(["xwininfo", "-root", "-tree"]).decode():
            break
        time.sleep(.1)
    else:
        raise AssertionError("Joined image did not return to the editor")
    assert ui.window("保存图片")[0] == editor
    key(editor, "ctrl+shift+s")
    for _ in range(80):
        if output.is_file():
            break
        time.sleep(.1)
    expected = Image.new("RGB", (sample.width, 2 * sample.height + 7), "white")
    expected.paste(sample, (0, 0))
    expected.paste(sample, (0, sample.height + 7))
    with Image.open(output) as result:
        assert result.size == expected.size, (result.size, expected.size)
        assert result.convert("RGB").tobytes() == expected.tobytes(), "Joined pixels or gap changed"
    assert source.read_bytes() == original
    print("PASS Ctrl+J, two current images, 7px gap and exact PNG export", expected.size)
finally:
    app.terminate()
    app.wait(timeout=8)

"""Restore a hidden layer and a damaged copy using only generated data on Xvfb."""
import json
from pathlib import Path
import subprocess as sp

from PIL import Image
from effects_x11 import exact
from file_card_x11 import key
import office_x11 as ui


home = ui.launch()
folder = Path("env/data/pin-prototype")
folder.mkdir()
base = folder/("a"*32)
raw = Image.new("RGBA",(188,116),(0,255,0,128))
marked = raw.copy()
marked.paste((235,57,76,255),(14,28,140,92))
points = [dict(X=14,Y=28),dict(X=140,Y=92)]
mark = dict(Tool=5,Width=4,Color=0xffeb394c,Points=points)
for damaged in (False,True):
    raw.save(base.with_suffix(".png"))
    base.with_suffix(".json").write_text(json.dumps(dict(X=300,Y=300,Scale=1)))
    layer = base.with_suffix(".ink")
    layer.write_text("{bad json" if damaged else json.dumps(dict(Marks=[mark],Hidden=True)))
    with sp.Popen(["./FlyPin.Save"]) as app:
        try:
            editor,*_ = ui.window("保存图片")
            pin,*_ = ui.window("FlyPin 贴图")
            exact(pin,raw)
            key(pin,"h")
            exact(pin,raw if damaged else marked)
            if damaged:
                assert layer.read_text()=="{bad json"
                print("PASS corrupt annotation skipped without modifying original or corrupt record")
            else:
                assert not json.loads(layer.read_bytes())["Hidden"]
                print("PASS hidden annotation restored, H shows layer and updates visibility")
            key(pin,"Escape")
            assert not layer.exists()
        finally:
            if app.poll() is None:
                app.terminate()

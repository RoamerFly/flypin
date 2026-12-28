"""Exercise label creation, editing and reloading in two isolated X11 processes."""
import json
import os
from pathlib import Path
import subprocess as sp
from PIL import Image
import office_x11 as ui
from ink_x11 import stroke
from file_card_x11 import key
from effects_x11 import exact,read


def enter(value,watermark=False):
    dialog,*_=ui.window("编辑水印" if watermark else "编辑文字")
    if value is None:
        key(dialog,"Escape")
        return
    sp.run(["xclip","-selection","clipboard","-i"],input=value.encode(),check=True)
    key(dialog,"ctrl+a","ctrl+v")
    key(dialog,"ctrl+Return")


use_ime=os.environ.get("FLYPIN_LABEL_IME")=="1"
if use_ime:
    import ime_x11 as ime
    home=ime.launch()
else:
    home=ui.launch()
base=Path("env/data/pin-prototype")/("c"*32)
base.parent.mkdir()
raw=Image.new("RGBA",(480,280),"white")
raw.save(base.with_suffix(".png"))
base.with_suffix(".json").write_text(json.dumps(dict(X=300,Y=300,Scale=1)))


def labels():
    return [m["Label"] for m in json.loads(base.with_suffix(".ink").read_bytes())["Marks"]]


for session in (1,2):
    with sp.Popen(["./FlyPin.Save"]) as app:
        try:
            ui.window("保存图片")
            pin,w,h,x,y=ui.window("FlyPin 贴图")
            if session==1:
                key(pin,"space","t")
                stroke(pin,[(40,40)])
                enter(None)
                exact(pin,raw)
                stroke(pin,[(40,40)])
                enter("中文标注\nFlyPin 2026")
                assert labels()[0]["Text"].splitlines()==["中文标注","FlyPin 2026"],labels()
                first=read(pin)
                assert first.getextrema()[0][0]>=230,first.getextrema()
                for top in [43,70]:
                    assert first.crop((40,top,180,top+20)).getextrema()[1][0]<100
                key(pin,"7")
                stroke(pin,[(50,52)])
                key(pin,"Return")
                if use_ime:
                    ime.focus("编辑文字")
                    ime.keys("ctrl+a","BackSpace",*"nihao","space")
                    ime.keys(*"ce","Escape")
                    assert ime.selected()=="你好"
                    ime.keys("ctrl+Return")
                    assert labels()[0]["Text"]=="你好"
                    print("PASS IBus libpinyin composition, cancel pending syllable and commit")
                else:
                    enter("会议纪要")
                    assert labels()[0]["Text"]=='会议纪要'
                key(pin,"ctrl+z")
                exact(pin,first)
                key(pin,"ctrl+y","w")
                stroke(pin,[(260,180)])
                enter("内部讨论",True)
                faded=read(pin).crop((260,180,390,222))
                assert 150<faded.getextrema()[1][0]<200,faded.getextrema()
                print("PASS cancel, multiline Chinese paste, edit, undo, redo and watermark opacity")
                key(pin,"n")
                for cx in (70,150,230):
                    stroke(pin,[(cx,158)])
                assert [m["Text"] for m in labels()[2:]]==["1","2","3"]
                all_three=read(pin)
                key(pin,"8")
                stroke(pin,[(150,158)])
                assert [m["Text"] for m in labels()[2:]]==["1","2"]
                saved=read(pin)
                assert saved.crop((214,142,246,174)).tobytes()==all_three.crop((134,142,166,174)).tobytes()
                key(pin,"ctrl+z")
                exact(pin,all_three)
                key(pin,"ctrl+y")
                exact(pin,saved)
                print("PASS three numbered badges, delete middle and renumber, undo and redo")
            else:
                exact(pin,saved)
                key(pin,"space","7")
                stroke(pin,[(55,53),(90,88)])
                assert read(pin).tobytes()!=saved.tobytes()
                key(pin,"ctrl+z")
                exact(pin,saved)
                key(pin,"h")
                exact(pin,raw)
                key(pin,"Escape")
                assert not base.with_suffix(".ink").exists()
                print("PASS restart, editable text drag, hide and cleanup")
        finally:
            if app.poll() is None:
                app.terminate()

"""Exercise visible pin sets across two app sessions on private X11."""
import json
import subprocess as sp
from pathlib import Path
from PIL import Image
import office_x11 as ui
from file_card_x11 import key

home=ui.launch()
folder=Path("env/data/pin-prototype")
folder.mkdir()
files=[]
for i,color in enumerate(("red","blue")):
    base=folder/(str(i+1)*32)
    Image.new("RGBA",(180+40*i,110),color).save(base.with_suffix(".png"))
    layout=base.with_suffix(".json")
    layout.write_text(json.dumps(dict(X=40,Y=120+180*i,Scale=1)))
    files.append(layout)


def visible():
    lines=sp.check_output(["xwininfo","-root","-tree"]).decode().splitlines()
    return [line for line in lines if "FlyPin 贴图" in line and
            b"IsViewable" in sp.check_output(["xwininfo","-id",line.split()[0]])]


def states():
    return [json.loads(f.read_bytes()) for f in files]


def click(dx,dy):
    ui.click(x+dx,y+dy)
    ui.flush(.38)


def fill(text):
    click(90,239)
    sp.run(["xclip","-selection","clipboard","-i"],input=text.encode(),check=True)
    key(dialog,"ctrl+a","ctrl+v")


for session in (1,2):
    with sp.Popen(["./FlyPin.Save"]) as app:
        try:
            editor,*_=ui.window("保存图片")
            pin,*_=ui.window("FlyPin 贴图")
            ui.flush(.6)
            assert len(visible())==3-session,visible()
            key(pin if session==1 else editor,"ctrl+g")
            dialog,w,h,x,y=ui.window("贴图组")
            ui.flush(.45)
            if session==1:
                click(30,74)
                assert len(visible())==1,visible()
                fill("设计参考")
                click(279,239)
                assert sum("设计参考" in s["Groups"] for s in states())==1,states()
                click(60,32)
                assert len(visible())==2
                click(110,313)
                assert len(visible())==1,visible()
                click(285,32)
                ui.flush(.7)
                assert sorted(s["Scale"] for s in states())==[1,1.12],states()
                fill("评审")
                click(290,313)
                assert sum("评审" in s["Groups"] for s in states())==1,states()
                print("PASS create, show all, isolate group, zoom visible only and rename")
            else:
                assert sum(s["GroupHidden"] for s in states())==1,states()
                click(60,32)
                assert len(visible())==2,visible()
                click(360,313)
                assert any(s["Groups"] for s in states())
                click(360,313)
                assert not any(s["Groups"] for s in states()),states()
                assert len(visible())==2 and len(list(folder.glob("*.png")))==2
                fill("一组")
                click(290,73)
                assert sum(s["Groups"]==["一组"] for s in states())==1,states()
                fill("一组")
                click(290,110)
                assert all(s["Groups"]==["一组"] for s in states()),states()
                click(405,110)
                click(405,110)
                assert sum(s["Groups"]==["一组"] for s in states())==1,states()
                print("PASS move to named group and remove one member")
                print("PASS restore hidden state, show all and confirmed group removal preserves both pins")
            key(dialog,"Escape")
        finally:
            if app.poll() is None:
                app.terminate()

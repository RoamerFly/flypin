"""Exercise node editing and restore on a private display with no user data."""
import json
from pathlib import Path
import subprocess as sp
from PIL import Image
import office_x11 as ui
from ink_x11 import stroke
from file_card_x11 import key
from effects_x11 import exact,read

home=ui.launch()
base=Path("env/data/pin-prototype")/("b"*32)
base.parent.mkdir()
raw=Image.new("RGBA",(480,280),"white")
raw.save(base.with_suffix(".png"))
base.with_suffix(".json").write_text(json.dumps(dict(X=300,Y=300,Scale=1)))


def coordinates():
    return [[(p["X"],p["Y"]) for p in m["Points"]] for m in json.loads(base.with_suffix(".ink").read_bytes())["Marks"]]


def nodes(*points):
    for a,b in points:
        ui.click(x+1+a,y+1+b)
        ui.flush(.12)


red=(235,57,76,255)
line=[(30,110),(110,30),(190,110)]
curve=[(240,180),(320,60),(400,180)]
for session in (1,2):
    with sp.Popen(["./FlyPin.Save"]) as app:
        try:
            ui.window("保存图片")
            pin,w,h,x,y=ui.window("FlyPin 贴图")
            if session==1:
                key(pin,"space","l")
                nodes(*line)
                key(pin,"Escape")
                exact(pin,raw)
                nodes(line[0],(100,70),(110,60))
                key(pin,"ctrl+z","BackSpace")
                nodes(*line[1:])
                key(pin,"Return")
                assert coordinates()==[line],coordinates()
                first=read(pin)
                assert first.getpixel((110,30))==red and first.getpixel((70,70))==red
                key(pin,"b")
                nodes(*curve)
                ui.button(3,1)
                ui.button(3,0)
                ui.flush(.35)
                assert coordinates()==[line,curve],coordinates()
                both=read(pin)
                assert both.getpixel((275,112))==red,both.getpixel((275,112))
                assert both.getpixel((280,120))==(255,255,255,255)
                print("PASS draft cancellation, two ways to remove nodes, Enter and right-click, curved pixels")
                key(pin,"7")
                nodes((275,112))
                stroke(pin,[(320,60),(345,90)])
                changed=[curve[0],(345,90),curve[2]]
                assert coordinates()==[line,changed],coordinates()
                key(pin,"ctrl+z")
                exact(pin,both)
                key(pin,"ctrl+y")
                saved=read(pin)
                assert saved.getpixel((345,90))==red
                print("PASS select curved segment, move one vertex, undo and redo")
            else:
                exact(pin,saved)
                key(pin,"space","7")
                stroke(pin,[(70,70),(85,95)])
                assert coordinates()==[[(a+15,b+25) for a,b in line],changed],coordinates()
                key(pin,"ctrl+z")
                exact(pin,saved)
                key(pin,"l")
                nodes((25,230))
                ui.move(x+1+175,y+1+245)
                sp.run(["xdotool","click","--repeat","2","--delay","70","1"],check=True)
                for _ in range(30):
                    ui.flush(.1)
                    if len(coordinates())==3: break
                assert coordinates()[-1]==[(25,230),(175,245)],coordinates()
                key(pin,"ctrl+z")
                exact(pin,saved)
                key(pin,"8")
                nodes((345,90))
                exact(pin,first)
                key(pin,"Escape","Escape")
                assert not base.with_suffix(".ink").exists()
                print("PASS restore, move whole polyline, double-click finish, erase and cleanup")
        finally:
            if app.poll() is None:
                app.terminate()

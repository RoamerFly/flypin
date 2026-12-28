"""Pixel-exact interactive tests, in verify_tray's private X server."""
import json
from pathlib import Path
import subprocess as sp

from PIL import Image
from effects_x11 import exact
from file_card_x11 import key
import office_x11 as ui


def drag(pin,start,end,*,pan=False,cancel=False):
    current,w,h,x,y = ui.window("FlyPin 贴图")
    assert current==pin
    ui.x.XSetInputFocus(ui.d,pin,2,0)
    ui.move(x+1+start[0],y+1+start[1])
    if pan:
        sp.run(["xdotool","keydown","Shift_L"],check=True)
    ui.button(1 if pan else 3,1)
    ui.move(x+1+end[0],y+1+end[1])
    if cancel:
        sp.run(["xdotool","key","Escape"],check=True)
        ui.flush()
    ui.button(1 if pan else 3,0)
    if pan:
        sp.run(["xdotool","keyup","Shift_L"],check=True)
    ui.flush(.3)


def check(home,click):
    raw = Image.new("RGBA",(320,200))
    raw.putdata([(x%256,y,(x+y)%256,255) for y in range(200) for x in range(320)])
    raw.paste((0,255,0,128),(52,39,88,62))
    path = home/"裁剪.png"
    raw.save(path)
    sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(path)],check=True)
    click("贴出剪贴板内容")
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(322,202)
    def menu_visible():
        tree = sp.check_output(["xwininfo","-root","-tree"]).decode()
        for line in tree.splitlines():
            if '(has no name): ("FlyPin.Save"' not in line or "  1x1+" in line:
                continue
            info = sp.check_output(["xwininfo","-id",line.split()[0]]).decode()
            if "IsViewable" in info and "Width: 1\n" not in info:
                return True
        return False

    drag(pin,(13,22),(178,123),cancel=True)
    assert not menu_visible()
    exact(pin,raw)
    drag(pin,(220,155),(20,15))
    assert ui.window("FlyPin 贴图")[1:]==(202,142,x+20,y+15)
    assert not menu_visible()
    exact(pin,raw.crop((20,15,220,155)))
    drag(pin,(50,40),(50,40))
    assert menu_visible()
    sp.run(["xdotool","key","Escape"],check=True)
    ui.flush(.35)
    assert not menu_visible()
    print("PASS drag and cancellation suppress menu, ordinary right click opens it")
    drag(pin,(105,88),(70,63),pan=True,cancel=True)
    exact(pin,raw.crop((20,15,220,155)))
    drag(pin,(105,88),(85,78),pan=True)
    exact(pin,raw.crop((40,25,240,165)))
    drag(pin,(10,10),(130,80))
    expected = raw.crop((50,35,170,105))
    exact(pin,expected)
    print("PASS reverse crop, Escape during crop and pan, Shift pan and nested crop")
    for n,op in [(1,Image.Transpose.ROTATE_270),(3,Image.Transpose.FLIP_LEFT_RIGHT),
                 (2,Image.Transpose.ROTATE_90),(4,Image.Transpose.FLIP_TOP_BOTTOM)]:
        key(pin,str(n))
        expected = expected.transpose(op)
        exact(pin,expected)
    key(pin,"0")
    exact(pin,raw)
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    ui.move(x+161,y+101)
    key(pin,"r")
    exact(pin,raw.crop((80,50,240,150)))
    key(pin,"r")
    exact(pin,raw)
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    ui.move(x+160,y+100)
    ui.button(4,1)
    ui.button(4,0)
    ui.flush(.3)
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(360,226),(w,h)
    drag(pin,(28,28),(168,140))
    expected = raw.crop((25,25,150,125))
    exact(pin,expected)
    key(pin,"1","ctrl+s")
    expected = expected.transpose(Image.Transpose.ROTATE_270)
    exact(pin,expected)
    print("PASS rotated and flipped crop, R at pointer, 112 percent zoom crop")
    return raw,expected


def restore(state):
    raw,expected = state
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(114,142),(w,h)
    exact(pin,expected)
    key(pin,"r")
    exact(pin,raw.transpose(Image.Transpose.ROTATE_270))
    key(pin,"0")
    exact(pin,raw)
    print("PASS persisted crop and zoom, R preserves rotation, 0 restores original")
    return raw


def damage_record():
    store = Path("env/data/pin-prototype")
    layout = next(store.glob("*.png")).with_suffix(".json")
    saved = json.loads(layout.read_bytes())
    saved["Effects"]["Crop"] = dict(X=2147483647,Y=0,Width=300,Height=80)
    layout.write_text(json.dumps(saved))


def recover(raw):
    pin,*_ = ui.window("FlyPin 贴图")
    exact(pin,raw)
    key(pin,"Escape")
    print("PASS out-of-range persisted crop discarded, original pixels intact")

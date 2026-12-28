"""Real pointer gestures and independent clipboard checks on a private X server."""
import json
from pathlib import Path
import subprocess as sp

from PIL import Image
import office_x11 as ui
from crop_x11 import drag
from effects_x11 import exact,read
from file_card_x11 import key


def stroke(pin,points,cancel=False):
    handle,w,h,x,y = ui.window("FlyPin 贴图")
    assert pin==handle
    ui.move(x+1+points[0][0],y+1+points[0][1])
    ui.button(1,1)
    for a,b in points[1:]:
        ui.move(x+1+a,y+1+b)
    if cancel:
        sp.run(["xdotool","key","Escape"],check=True)
        ui.flush()
    ui.button(1,0)
    ui.flush(.25)


def check(home,click):
    raw = Image.new("RGBA",(480,280),"white")
    raw.paste((0,255,0,128),(12,12,28,28))
    raw.paste((0,0,255,255),(124,124,128,128))
    path = home/"标注.png"
    raw.save(path)
    sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(path)],check=True)
    click("贴出剪贴板内容")
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    key(pin,"space")
    key(pin,"9")
    stroke(pin,[(139,139),(120,120)])
    pixels=raw.copy()
    pixels.paste((0,0,255,255),(120,120,132,132))
    exact(pin,pixels)
    key(pin,"ctrl+z","0")
    stroke(pin,[(30,30),(100,100)])
    stroke(pin,[(240,40),(290,140)])
    lit=read(pin)
    assert lit.getpixel((70,70))==lit.getpixel((270,60))==(255,255,255,255)
    assert lit.getpixel((200,70))==(107,107,107,255),lit.getpixel((200,70))
    assert lit.getpixel((20,20))[3]==128
    key(pin,"ctrl+shift+z","m")
    stroke(pin,[(100,100),(180,180)])
    assert read(pin).getpixel((109,109))==(0,0,255,255)
    key(pin,"ctrl+z")
    ui.click(x+w//2-60,y+h+60)
    stroke(pin,[(100,100),(180,180)])
    zoomed=read(pin)
    assert zoomed.getpixel((104,104))==(0,0,255,255),zoomed.getpixel((104,104))
    assert zoomed.getpixel((109,109))==(255,255,255,255)
    key(pin,"ctrl+z")
    for _ in range(3):
        ui.click(x+w//2-60,y+h+60)
    stroke(pin,[(100,100),(180,180)])
    assert read(pin).getpixel((109,109))==(0,0,255,255)
    print("PASS toolbar lens 2x to 3x and wrap to 2x")
    key(pin,"6")
    stroke(pin,[(123,123),(129,129)])
    assert read(pin).getpixel((109,109))==(235,57,76,255)
    key(pin,"7")
    sp.run(["xdotool","keydown","Control_L"],check=True)
    try:
        stroke(pin,[(126,126),(216,166)])
    finally:
        sp.run(["xdotool","keyup","Control_L"],check=True)
    copied=read(pin)
    assert copied.getpixel((216,166))==copied.getpixel((126,126))==(235,57,76,255)
    key(pin,"ctrl+z")
    assert read(pin).getpixel((216,166))==(255,255,255,255)
    key(pin,"ctrl+shift+z","1")
    exact(pin,raw)
    print("PASS mosaic edge, spotlight union, lens masking, Ctrl drag copy and undo")
    stroke(pin,[(50,40),(170,95)],cancel=True)
    exact(pin,raw)
    stroke(pin,[(50,40),(170,95)])
    red = (235,57,76,255)
    box = read(pin)
    assert box.getpixel((50,60))==red,box.getpixel((50,60))
    assert box.getpixel((80,60))==(255,255,255,255)
    # Use the actual floating toolbar. Locate its center from the 480 px fixture.
    ui.click(x+w//2+90,y+h+28)
    ui.click(x+w//2+130,y+h+28)
    stroke(pin,[(195,30),(230,92)])
    changed=read(pin)
    assert changed.getpixel((198,62))==(19,120,223,255),changed.getpixel((198,62))
    ui.click(x+w//2+175,y+h+28)
    exact(pin,box)
    ui.click(x+w//2+262,y+h+28)
    key(pin,"space")
    key(pin,"7")
    stroke(pin,[(50,60),(50,60)])
    key(pin,"1")
    print("PASS toolbar color, width, undo and finish")
    key(pin,"ctrl+z")
    exact(pin,raw)
    key(pin,"ctrl+y")
    exact(pin,box)
    for n,points in [
        (2,[(220,40),(360,100)]),
        (3,[(45,155),(139,124)]),
        (4,[(235,155),(271,134),(298,160),(331,130)]),
        (5,[(48,202),(167,202)]),
        (6,[(250,194),(350,232)])]:
        key(pin,str(n))
        stroke(pin,points)
    marked = read(pin)
    for pt in [(50,60),(290,40),(92,139),(271,134),(310,210)]:
        assert marked.getpixel(pt)==red,(pt,marked.getpixel(pt))
    highlight = marked.getpixel((110,200))
    assert 170<highlight[1]<190 and highlight[3]==255,highlight
    assert marked.getpixel((18,18))==(0,255,0,128)
    key(pin,"7")
    stroke(pin,[(300,216),(350,236)])
    moved=read(pin)
    assert moved.getpixel((256,208))==(255,255,255,255)
    assert moved.getpixel((380,243))==red
    key(pin,"Delete")
    assert read(pin).getpixel((380,243))==(255,255,255,255)
    key(pin,"ctrl+z")
    exact(pin,moved)
    key(pin,"ctrl+z")
    exact(pin,marked)
    key(pin,"8")
    stroke(pin,[(90,40),(92,40)])
    assert read(pin).getpixel((50,60))==(255,255,255,255)
    key(pin,"ctrl+z")
    exact(pin,marked)
    print("PASS move, delete and erase one stroke, reversible history")
    key(pin,"ctrl+shift+z")
    exact(pin,raw)
    key(pin,"ctrl+z")
    exact(pin,marked)
    key(pin,"h")
    exact(pin,raw)
    key(pin,"h")
    exact(pin,marked)
    print("PASS six ink tools, draft cancellation, undo, redo, clear, hide and alpha")
    key(pin,"1")
    drag(pin,(25,18),(250,440))
    expected = marked.transpose(Image.Transpose.ROTATE_270).crop((25,18,250,440))
    exact(pin,expected)
    key(pin,"space","6")
    stroke(pin,[(40,60),(88,110)])
    key(pin,"0")
    stroke(pin,[(10,10),(200,400)])
    saved=read(pin)
    key(pin,"Escape","ctrl+s")
    base=expected.copy()
    expected.paste(red,(40,60,88,110))
    exact(pin,saved)
    store=Path("env/data/pin-prototype")
    record=next(store.glob("*.ink"))
    assert len(json.loads(record.read_bytes())["Marks"])==8
    with Image.open(record.with_suffix(".png")) as image:
        assert image.convert("RGBA").tobytes()==raw.tobytes()
    print("PASS draw on rotated crop and preserve unmarked original")
    return raw,expected,base,record,saved


def restore(state):
    raw,expected,base,record,saved=state
    pin,*_=ui.window("FlyPin 贴图")
    exact(pin,saved)
    key(pin,"space","8")
    stroke(pin,[(20,25),(20,25)])
    exact(pin,expected)
    key(pin,"7")
    stroke(pin,[(60,85),(92,120)])
    moved=read(pin)
    base.paste((235,57,76,255),(72,95,120,145))
    assert moved.tobytes()==base.tobytes(),(moved.getpixel((45,75)),base.getpixel((45,75)))
    key(pin,"ctrl+z")
    exact(pin,expected)
    key(pin,"Escape","0")
    original_view=read(pin)
    assert original_view.getpixel((50,60))==(235,57,76,255)
    assert original_view.getpixel((103,190))==(235,57,76,255)
    key(pin,"h")
    exact(pin,raw)
    key(pin,"Escape")
    assert not record.exists() and not record.with_suffix(".png").exists()
    print("PASS editable ink restored, aligned after reset and removed on close")

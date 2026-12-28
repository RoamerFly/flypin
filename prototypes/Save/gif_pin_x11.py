"""Independent image decoder and clipboard for the private X11 tray test."""
from io import BytesIO
import json
from pathlib import Path
import shutil
import subprocess as sp
import time

from PIL import Image, ImageSequence
from file_card_x11 import key
from crop_x11 import drag
import office_x11 as ui


def copy(pin):
    ui.x.XSetInputFocus(ui.d,pin,2,0)
    ui.flush(.025)
    sp.run(["xdotool","key","ctrl+c"],check=True)
    ui.flush(.075)
    data = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=5)
    with Image.open(BytesIO(data)) as image:
        return image.convert("RGBA").tobytes()


def animate(home,click):
    path = home/"局部 动画.GIF"
    frames = []
    for n,color in enumerate(("red","lime","blue","yellow")):
        frame = Image.new("RGBA",(152,96))
        frame.paste(color,(12+n*12,12,124+n*6,76))
        frames.append(frame)
    frames[0].save(path,save_all=True,append_images=frames[1:],loop=0,
                   duration=[400,620,450,520],disposal=[1,3,2,1],optimize=True)
    encoded = path.read_bytes()
    with Image.open(path) as image:
        reference = [f.convert("RGBA").tobytes() for f in ImageSequence.Iterator(image)]
    assert len(set(reference))==4
    sp.run(["xclip","-selection","clipboard","-t","text/uri-list","-i"],
           input=(path.as_uri()+"\r\n").encode(),check=True)
    click("贴出剪贴板内容")
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(154,98)
    path.unlink()
    seen = []
    end = time.monotonic()+12
    while len(seen)<6 and time.monotonic()<end:
        pixels = copy(pin)
        assert pixels in reference, "Incorrect GIF composition"
        index = reference.index(pixels)
        if not seen or seen[-1]!=index:
            seen.append(index)
            print("GIF frame",index)
    assert len(seen)==6 and all(b==(a+1)%4 for a,b in zip(seen,seen[1:])),seen
    rotated = [Image.frombytes("RGBA",(152,96),raw).transpose(Image.Transpose.ROTATE_270).tobytes()
               for raw in reference]
    key(pin,"1")
    seen = set()
    end = time.monotonic()+10
    while len(seen)<4 and time.monotonic()<end:
        seen.add(rotated.index(copy(pin)))
    assert len(seen)==4,seen
    key(pin,"0")
    print("PASS all four live GIF frames rotated and copied")
    drag(pin,(28,13),(128,73))
    cropped = [Image.frombytes("RGBA",(152,96),raw).crop((28,13,128,73)).tobytes()
               for raw in reference]
    seen = set()
    end = time.monotonic()+10
    while len(seen)<4 and time.monotonic()<end:
        seen.add(cropped.index(copy(pin)))
    assert len(seen)==4,seen
    key(pin,"r")
    assert copy(pin) in reference
    print("PASS all four cropped GIF frames and restore during playback")
    for _ in range(5):
        key(pin,"space")
        pixels = copy(pin)
        index = reference.index(pixels)
        if index!=0:
            break
        key(pin,"space")
    assert index!=0
    time.sleep(.8)
    assert copy(pin)==pixels
    if shutil.which("ffmpeg"):
        actual = ui.grab_area(x+61,y+41,8,8)
        expected = Image.frombytes("RGBA",(152,96),pixels).getpixel((60,40))[:3]
        assert actual.getpixel((0,0))==expected,(actual.getpixel((0,0)),expected)
    key(pin,"ctrl+s")
    record = next(Path("env/data/pin-prototype").glob("*.gif"))
    assert record.read_bytes()==encoded
    assert json.loads(record.with_suffix(".json").read_bytes())["PausedFrame"]==index
    print("PASS GIF disposal, looping, current frame clipboard, pause and source removal")
    return record,pixels,reference


def change_pause(state):
    record,pixels,reference = state
    pin,*_ = ui.window("FlyPin 贴图")
    assert copy(pin)==pixels
    metadata = record.with_suffix(".json")
    previous = json.loads(metadata.read_bytes())["PausedFrame"]
    key(pin,"space")
    assert json.loads(metadata.read_bytes())["PausedFrame"] is None
    end = time.monotonic()+12
    while time.monotonic()<end:
        observed = reference.index(copy(pin))
        if observed in (previous,0):
            continue
        sp.run(["xdotool","key","space"],check=True)
        ui.flush(.15)
        current = json.loads(metadata.read_bytes())["PausedFrame"]
        if current not in (previous,None,0):
            break
        key(pin,"space")
    else:
        raise AssertionError("No different nonzero pause frame")
    new_pixels = copy(pin)
    assert pixels!=new_pixels
    print("PASS new nonzero pause saved before forced termination",previous,current)
    return record,new_pixels


def resume(state):
    record,pixels = state
    pin,*_ = ui.window("FlyPin 贴图")
    assert copy(pin)==pixels
    time.sleep(.8)
    assert copy(pin)==pixels
    key(pin,"space")
    assert any(copy(pin)!=pixels for _ in range(10))
    key(pin,"space")
    current = copy(pin)
    key(pin,"1")
    rotated = Image.frombytes("RGBA",(152,96),current).transpose(Image.Transpose.ROTATE_270).tobytes()
    assert copy(pin)==rotated
    key(pin,"f")
    assert not record.exists()
    with Image.open(record.with_suffix(".png")) as image:
        assert image.convert("RGBA").tobytes()==current
    time.sleep(.8)
    assert copy(pin)==rotated
    print("PASS GIF paused frame on restart, resume and freeze to PNG with reversible rotation")
    return record,current,rotated


def frozen(state):
    record,pixels,rotated = state
    pin,*_ = ui.window("FlyPin 贴图")
    assert copy(pin)==rotated
    key(pin,"0")
    assert copy(pin)==pixels
    key(pin,"Escape")
    assert not any(record.with_suffix(ext).exists() for ext in [".png",".gif",".json"])
    print("PASS frozen image restart and metadata cleanup")

"""Exercise text and color pins only in the tray test's private X server."""
from pathlib import Path
import shutil
import subprocess as sp

from file_card_x11 import key
import office_x11 as ui


def write(value):
    sp.run(["xclip","-selection","clipboard","-i"],input=value.encode(),check=True)


def read():
    return sp.check_output(["xclip","-selection","clipboard","-o"],timeout=4).decode()


def copy_original(pin, value):
    write("changed after paste")
    key(pin,"ctrl+c")
    result = read()
    assert result==value,(len(result),result[:80])


def check(click):
    store = Path("env/data/pin-prototype")
    write("A"*12001)
    click("贴出剪贴板内容")
    assert "FlyPin 贴图" not in sp.check_output(["xwininfo","-root","-tree"]).decode()
    for value in ["rgb(999,0,0)","文"*12000,"  待办 & 进度\n第二行\t✓ 🟢  "]:
        write(value)
        click("贴出剪贴板内容")
        pin,w,h,x,y = ui.window("FlyPin 贴图")
        assert h!=348
        copy_original(pin,value)
        if len(value)==12000:
            assert h==404,h
            ui.move(x+100,y+135)
            for direction in (4,5,4,4):
                ui.button(direction,1)
                ui.button(direction,0)
            ui.flush(.4)
            assert ui.window("FlyPin 贴图")[1:3]==(w,h)
        if value.startswith("  "):
            key(pin,"ctrl+s")
            assert next(store.glob("*.text")).read_bytes()==value.encode()
            key(pin,"ctrl+s")
            assert not list(store.glob("*.text"))
        key(pin,"Escape")
    print("PASS text fallback, 12000 limit, multiline Unicode, raw whitespace and forget")

    for value,hexa in [("RebeccaPurple","#663399"),("hsl(-120,100%,50%)","#0000FF"),(" #0f08 ","#00FF0088")]:
        write(value)
        click("贴出剪贴板内容")
        pin,w,h,x,y = ui.window("FlyPin 贴图")
        assert (w,h)==(422,348),(w,h)
        copy_original(pin,value)
        write("verify header button")
        ui.click(x+w-44,y+21)
        ui.flush(.2)
        assert read()==value
        expected = [hexa]
        if hexa.endswith("88"):
            expected += ["rgba(0, 255, 0, 0.533)","120°, 100%, 100%","hsl(120, 100%, 50%)",
                         "100%, 0%, 100%, 0%","0, 1, 0, 0.533"]
            if shutil.which("ffmpeg"):
                image = ui.grab_area(x,y,w,h)
                assert image.getpixel((90,75))==(119,255,119),image.getpixel((90,75))
                assert image.getpixel((320,75))==(0,136,0),image.getpixel((320,75))
        for index,code in enumerate(expected):
            ui.click(x+150,y+124+index*34)
            ui.flush(.2)
            actual = read()
            assert actual==code,(actual,code)
        if hexa.endswith("88"):
            key(pin,"ctrl+s")
            assert next(store.glob("*.text")).read_bytes()==value.encode()
        else:
            key(pin,"Escape")
    print("PASS named color, negative hue, short alpha HEX and all six format buttons")
    return value


def restore(value):
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(422,348)
    copy_original(pin,value)
    key(pin,"Escape")
    assert not list(Path("env/data/pin-prototype").glob("*.text"))
    print("PASS color pin restart, original text and cleanup")

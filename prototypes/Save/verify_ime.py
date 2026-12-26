"""Type through IBus into the actual editor on a private X server."""
import os
from pathlib import Path
import subprocess as sp
import time

from PIL import Image
import office_x11 as ui


def keys(*names):
    sp.run(["xdotool","key","--delay","85",*names], check=True,timeout=5)
    ui.flush(.25)


def selection():
    keys("ctrl+a","ctrl+c")
    value = sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode()
    print(repr(value))
    return value


home = ui.launch()
runtime = home/"runtime"
runtime.mkdir(mode=0o700)
os.environ.update(XDG_RUNTIME_DIR=str(runtime),XMODIFIERS="@im=ibus",GTK_IM_MODULE="ibus",
                  LC_ALL="C.UTF-8",IBUS_USE_PORTAL="0")
sp.run(["ibus-daemon","--daemonize","--xim"],check=True)
time.sleep(1)
import gi
gi.require_version("IBus","1.0")
from gi.repository import IBus
IBus.init()
bus = IBus.Bus.new()
for _ in range(50):
    if bus.is_connected():
        break
    time.sleep(.2)
assert bus.is_connected()
assert bus.set_global_engine("libpinyin")
assert bus.get_global_engine().get_name()=="libpinyin"
source = Image.new("RGB",(72,48),(250,126,32))
source.save(home/"sample.png")
with sp.Popen(["./FlyPin.Save",home/"sample.png"]) as app:
    try:
        editor,w,h,x,y = ui.window("保存图片")
        ui.flush(.8)
        sp.run(["xdotool","windowfocus",str(editor)],check=True)
        ui.click(x+w-240,y+245)
        assert selection().startswith("FlyPin_")
        keys("BackSpace",*"nihao","space")
        keys(*"ce","Escape")
        assert selection()=="你好"
        original = Path("你好.png")
        original.write_bytes(b"existing")
        ui.click(x+w-150,y+h-44)
        ui.flush(.4)
        assert original.read_bytes()==b"existing" and set(Path.cwd().glob("*.png"))=={original.resolve()}
        ui.click(x+w-240,y+115)
        ui.click(x+w-240,y+245)
        assert selection()=="你好"
        keys("End")
        keys(*"shijie","space")
        assert selection()=="你好世界"

        def menu(*path):
            ui.move(x+w-332,y+245)
            ui.button(3,1)
            ui.button(3,0)
            ui.flush(.3)
            keys(*path,"Return")

        def clipboard(value):
            sp.run(["xclip","-selection","clipboard","-i"],input=value.encode(),check=True)
            ui.flush(.15)

        def empty():
            clipboard("no selection")
            assert selection()=="no selection"

        keys("End")
        menu("End")  # Select all
        clipboard("before cut")
        menu("End","Up","Up","Up","Up")
        assert sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode()=="你好世界"
        empty()
        menu("Home")  # Undo cut
        assert selection()=="你好世界"
        menu("Home","Down")  # Redo
        empty()
        clipboard("你好世界")
        menu("End")  # Paste, last enabled action in an empty field
        assert selection()=="你好世界"
        clipboard("before copy")
        menu("End","Up","Up","Up")  # Copy
        assert sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode()=="你好世界"
        menu("End","Up")  # Delete
        empty()
        menu("Home")
        assert selection()=="你好世界"
        print("PASS menu select cut undo redo paste copy delete")
        ui.click(x+w-150,y+h-44)
        ui.flush(.8)
        assert original.read_bytes()==b"existing" and len(list(Path.cwd().glob("*.png")))==2
        with Image.open("你好世界.png") as result:
            assert result.size==source.size and result.convert("RGB").tobytes()==source.tobytes()
        print("PASS libpinyin Escape collision focus clipboard 你好世界.png pixels")
    finally:
        app.terminate()
        sp.run(["ibus","exit"],timeout=5)

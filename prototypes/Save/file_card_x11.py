"""Clipboard interaction in the private Xvfb session owned by verify_tray."""
import json
from pathlib import Path
import subprocess as sp
from urllib.parse import unquote, urlsplit

import office_x11 as ui


def key(window, *names):
    ui.x.XSetInputFocus(ui.d,window,2,0)
    ui.flush()
    sp.run(["xdotool","key","--delay","70",*names],check=True)
    ui.flush(.35)


def read_paths():
    data = sp.check_output(["xclip","-selection","clipboard","-o","-t","text/uri-list"],timeout=5)
    return [Path(unquote(urlsplit(line).path)) for line in data.decode().strip("\0\r\n").splitlines() if line]


def paste_files(home, click, wait_for):
    folder = home/"文件 目录"
    folder.mkdir()
    files = [folder/name for name in ("图 #1.PNG","笔记.txt","损坏.png","子目录","稍后删除.png","图 2%.png")]
    first = ui.Image.new("RGBA",(124,83),"teal")
    first.paste((0,255,0,128),(5,8,105,52))
    last = ui.Image.new("RGBA",(141,97),"orange")
    first.save(files[0])
    files[1].write_text("note")
    files[2].write_bytes(b"broken")
    files[3].mkdir()
    first.save(files[4])
    last.save(files[5])
    data = "".join(p.as_uri()+"\r\n" for p in files)
    sp.run(["xclip","-selection","clipboard","-t","text/uri-list","-i"],input=data.encode(),check=True)
    click("贴出剪贴板内容")
    card,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(422,300),(w,h)
    key(card,"Next","ctrl+c")
    assert read_paths()==files[5:],read_paths()
    key(card,"Prior","Down","ctrl+c")
    assert read_paths()==[files[1]],read_paths()
    key(card,"ctrl+shift+c")
    assert read_paths()==files,read_paths()
    print("PASS file card pagination, clipboard order including directory, Unicode, # and %")
    key(card,"End","ctrl+s")
    store = Path("env/data/pin-prototype")
    wait_for(lambda:len(list(store.glob("*.files")))==1)
    record = next(store.glob("*.files"))
    assert json.loads(record.read_bytes())==list(map(str,files))
    assert json.loads(record.with_suffix(".json").read_bytes())["Selected"]==5
    files[4].unlink()
    key(card,"ctrl+i")

    def images():
        tree = sp.check_output(["xwininfo","-root","-tree"]).decode()
        windows = [int(line.split()[0],16) for line in tree.splitlines() if '"FlyPin 贴图' in line]
        return [i for i in windows if i!=card and "IsViewable" in sp.check_output(["xwininfo","-id",str(i)]).decode()]

    wait_for(lambda:len(images())==2)
    for win in images():
        key(win,"ctrl+s")
    saved = {}
    for p in store.glob("*.png"):
        with ui.Image.open(p) as img:
            saved[img.size] = img.convert("RGBA").tobytes()
    assert saved=={im.size:im.tobytes() for im in (first,last)}
    for win in images():
        key(win,"Escape")
    assert not list(store.glob("*.png"))
    print("PASS two exact RGBA pins, skipped document, broken, folder and removed image")
    return record,files[-1],(w,h,x,y)


def restored_card(state, wait_for):
    record,last,geometry = state
    card,*actual = ui.window("FlyPin 贴图")
    assert tuple(actual)==geometry,(actual,geometry)
    key(card,"ctrl+c")
    assert read_paths()==[last],read_paths()
    key(card,"Escape")
    wait_for(lambda:not record.exists() and not record.with_suffix(".json").exists())
    assert last.is_file()
    print("PASS file card restored selection, geometry and cleanup without deleting source")

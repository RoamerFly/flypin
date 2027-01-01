"""Check both packaged OCR paths using visible controls on a clean X11 installation."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import time
from PIL import ImageGrab

home=Path.home()
out=home/"proof"
root=home/"便携 包"
app=root/"flypin"
assert __debug__ and Path("/.dockerenv").exists() and os.geteuid()==15531 and home==Path.cwd()
assert set(os.listdir("/sys/class/net"))=={"lo"} and not Path("/proc/net/route").read_text().splitlines()[1:]
assert not shutil.which("node") and not shutil.which("nodejs") and not Path("/usr/bin/node").exists()
assert not (home/".config/FlyPin").exists()
out.mkdir()
root.mkdir()
archive=Path("/candidate.tar.gz")
with archive.open("rb") as f:
    assert hashlib.file_digest(f,"sha256").hexdigest()==os.environ["ARCHIVE_SHA"]
sp.run(["tar","--no-same-owner","-xzf",archive,"-C",root],check=True)
assert not (app/"env/data").exists()
runtime=home/"runtime"
runtime.mkdir(mode=0o700)
os.environ["XDG_RUNTIME_DIR"]=str(runtime)
child=None
runs=[]


def command(*args):
    return sp.check_output(list(map(str,args)),timeout=4,text=True)


def snap(name):
    ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(out/(name+".png"))
    (out/(name+".txt")).write_text(command("xwininfo","-root","-tree"))


def wait(check,what,seconds=22):
    end=time.monotonic()+seconds
    while time.monotonic()<end:
        assert child.poll() is None,(what,child.returncode)
        value=check()
        if value:
            return value
        time.sleep(.05)
    raise TimeoutError(what)


def windows():
    return {r.split()[0]:r for r in command("xwininfo","-root","-tree").splitlines()
            if '"FlyPin.Save"' in r}


def rect(handle):
    data=command("xwininfo","-id",handle)
    assert "IsViewable" in data
    return tuple(int(re.search(field+r":\s+(-?\d+)",data)[1])
                 for field in ["Absolute upper-left X","Absolute upper-left Y","Width","Height"])


def window(title):
    handle,=wait(lambda:[k for k,r in windows().items() if '"'+title+'"' in r],title)
    time.sleep(.55)
    command("xdotool","windowactivate","--sync",handle)
    return rect(handle)


def click(x,y):
    command("xdotool","mousemove",x,y,"sleep",".14","click",1)
    time.sleep(.45)


def key(keys):
    command("xdotool","key","--clearmodifiers",keys)


def clipboard():
    return command("xclip","-selection","clipboard","-o","-t","UTF8_STRING").replace("\r","").strip()


def engine(mode):
    parent=Path("/proc")/str(child.pid)
    def observe():
        for f in (parent/"task").glob("*/children"):
            try:
                for pid in f.read_text().split():
                    base=Path("/proc")/pid
                    if (base/"exe").resolve(strict=True)!=app/"env/bin/node":
                        continue
                    args=(base/"cmdline").read_bytes().decode().split("\0")
                    if str(app/"env/ocr/ocr.cjs") in args:
                        return int(pid),args
            except (ProcessLookupError,FileNotFoundError):
                continue
    pid,args=wait(observe,"packaged node "+mode)
    print("OCR",mode,pid,args)
    assert any(s.startswith(str(app/"env/temp")+"/") and s.endswith("input.png") for s in args)
    assert any(s.endswith("cells.json") for s in args)==(mode=="table")
    wait(lambda:not Path(f"/proc/{pid}").exists(),"finish "+mode,45)
    time.sleep(.7)
    runs.append(mode)


def read(sample):
    global child
    child=sp.Popen([app/"FlyPin.Save",Path("/samples")/(sample+".png")])
    try:
        window("FlyPin · 截图与复拍")
        key("ctrl+shift+t")
        engine("plain-"+sample)
        x,y,w,h=window("图片转文字")
        snap(sample)
        click(x+64,y+h-32)
        text=clipboard()
        print(sample,repr(text))
        if sample=="baseline":
            assert text=="FLYPIN 6789"
            return
        before=windows()
        click(x+w-40,y+26)
        snap("menu")
        popup,=wait(lambda:[k for k in windows() if k not in before],"more menu",4)
        a,b,width,height=rect(popup)
        print("popup",a,b,width,height)
        click(a+width//2,b+height-31)
        engine("table")
        window("表格识别")
        snap("table")
        key("ctrl+c")
        time.sleep(.6)
        rows=[s.split("\t") for s in clipboard().splitlines()]
        print(rows)
        assert rows==[["NAME","CITY","TOTAL"],["ALPHA","NEW YORK","125"],["BETA","","240"]]
    except Exception:
        snap("failed")
        raise
    finally:
        if child.poll() is None:
            child.terminate()
            child.wait(6)


wm=sp.Popen(["openbox","--sm-disable"])
try:
    time.sleep(.8)
    assert wm.poll() is None
    read("baseline")
    read("ruled")
    assert not list((app/"env/temp").glob("ocr-*"))
    print("::notice title=X11 fresh OCR::new user 15531 without system node, network none, packaged UI",runs,
          "FLYPIN 6789 and 3x3 incl. blank")
finally:
    wm.terminate()
    wm.wait(5)

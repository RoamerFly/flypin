"""Remove an XRandR monitor while two persisted pins are on it."""
import ctypes as c
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image

if len(sys.argv)==2:
    with tempfile.TemporaryDirectory(prefix="pin-disconnect-") as location:
        app=Path(location)/"测试 app"
        shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
        env=dict(os.environ,XDG_SESSION_TYPE="x11")
        env.pop("WAYLAND_DISPLAY",None)
        sp.run(["xvfb-run","-a","-s","-screen 0 2800x900x24 -noreset -nolisten tcp",
                "dbus-run-session","--",sys.executable,"-Bu",str(Path(__file__).resolve()),"--child",location],
               env=env,cwd=app,timeout=65,check=True)
    sys.exit()
if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"测试 app":
    sys.exit("Pass a self-contained linux-x64 application directory")

store=Path("env/data/pin-prototype")
store.mkdir(parents=True)
x=c.CDLL("libX11.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))


def pins():
    listing=sp.check_output(["xwininfo","-root","-tree"]).decode()
    result={}
    for line in listing.splitlines():
        if 'FlyPin 贴图' not in line:
            continue
        xid=int(line.split()[0],16)
        if "IsViewable" in sp.check_output(["xwininfo","-id",str(xid)]).decode():
            result[xid]=tuple(map(int,re.findall(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line)[0]))
    return result


def settled(test):
    for _ in range(50):
        rects=pins()
        if len(rects)==2 and test(list(rects.values())):
            time.sleep(.65)
            return pins()
        time.sleep(.18)
    raise TimeoutError(rects)


def remaining(rects):
    return all(a>=0 and b>=0 and a+w<=1200 and b+h<=900 for w,h,a,b in rects)


def right():
    sp.check_call(["xrandr","--setmonitor","Right","1600/423x900/238+1200+0","none"])


def saved():
    return sorted((v["X"],v["Y"]) for v in (json.loads(f.read_text()) for f in store.glob("*.json")))


for i,color in enumerate(("red","blue")):
    name="%032x"%(i+1)
    Image.new("RGB",(260,156),color).save(store/(name+".png"))
    (store/(name+".json")).write_text(json.dumps({"X":1470+500*i,"Y":200,"Scale":1.0}))

sp.check_call(["xrandr","--setmonitor","Left","1200/317x900/238+0+0","screen"])
right()
with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        before=settled(lambda r:all(a>=1200 for _,_,a,_ in r))
        print("pins before",before)
        sp.check_call(["xrandr","--delmonitor","Right"])
        print(sp.check_output(["xrandr","--listactivemonitors"]).decode())
        current=settled(remaining)
        print("after removal",current,saved())
        assert current.keys()==before.keys()
        positions=sorted((a,b) for _,_,a,b in current.values())
        assert len(set(positions))==2 and positions==saved(),positions
        right()
        time.sleep(1)
        assert pins()==current
    finally:
        app.terminate()

with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        restored=settled(remaining)
        assert sorted(restored.values())==sorted(current.values()),restored
        print("PASS pin monitor removal, distinct recovery, reconnect and restart",restored)
    finally:
        app.terminate()

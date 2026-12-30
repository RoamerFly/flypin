"""F06-19. Revoke the private PipeWire window after two real appends.

The existing diagnostics entry supplies the opt-in and crop. Weston gets
the final physical click. Neither the portal nor input uses a login seat.
"""
from contextlib import ExitStack
import io
import json
import os
from pathlib import Path
import random
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from zipfile import ZipFile

import cv2
from gi.repository import Gio,GLib
import numpy as np
from PIL import Image
from wayland_record_input import bind_cast,stream
from wayland_reuse_input import Source


def supervise(binary):
    out=Path.cwd()/"artifacts/parity/wayland-input/scroll-revoked"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-scroll-",dir=os.environ["RUNNER_TEMP"]) as temp:
        home=Path(temp)
        app=home/"FlyPin"
        shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
        env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                 XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",LANG="C.UTF-8",
                 LIBGL_ALWAYS_SOFTWARE="1",XDG_SESSION_TYPE="wayland",FLYPIN_SCROLL_RETAIN="1")
        for key in list(env):
            if key.startswith(("PIPEWIRE_","PULSE_","DBUS_","WAYLAND_","FLYPIN_WAYLAND_")) or key in (
                "DISPLAY","SWAYSOCK","XDG_CURRENT_DESKTOP"):
                env.pop(key)
        sp.run(["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out],
               cwd=app,env=env,timeout=80,check=True)


def run(stack,out):
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-scroll-")
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and Path.cwd()==home/"FlyPin"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")
    assert not os.environ.get("WAYLAND_DISPLAY")
    host=dict(os.environ)
    procs=[]
    calls=[]
    result=out/"capture"

    def start(label,args):
        log=stack.enter_context((out/(label+".log")).open("wb"))
        proc=sp.Popen(args,stdout=log,stderr=sp.STDOUT)
        procs.append(proc)
        def finish():
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait()
        stack.callback(finish)
        return proc

    def wait(predicate,label,timeout=9):
        stop=time.monotonic()+timeout
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if predicate():
                return
            assert time.monotonic()<stop and all(p.poll() is None for p in procs),(label,calls)
            time.sleep(.02)

    def settle(duration):
        until=time.monotonic()+duration
        wait(lambda:time.monotonic()>=until,"settle")

    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],env=host,text=True,timeout=3)

    socket="scroll-revoke"
    start("weston",["weston","--backend=x11-backend.so","--width=1600","--height=1000",
                    "--socket="+socket,"--idle-time=0","--no-config"])
    wait((home/socket).is_socket,"private Weston")
    settle(.8)
    tree=sp.check_output(["xwininfo","-root","-tree"],env=host,text=True)
    win,=re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
    geo=dict(s.split("=") for s in xd("getwindowgeometry","--shell",win).splitlines())
    x,y=int(geo["X"]),int(geo["Y"])
    xd("windowfocus",win,"mousemove",x+1450,y+920)
    os.environ.pop("DISPLAY")
    os.environ["WAYLAND_DISPLAY"]=socket
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    name="org.freedesktop.DBus"
    assert bus.call_sync(name,"/org/freedesktop/DBus",name,"RequestName",
        GLib.Variant("(su)",("org.freedesktop.portal.Desktop",4)),None,Gio.DBusCallFlags.NONE,2500,None).unpack()==(1,)
    page=Image.frombytes("RGB",(320,440),random.Random(42).randbytes(320*440*3))
    def frame(offset):
        return page.crop((0,offset,320,offset+200))
    source=Source(frame(0))
    node=stream(stack,out,wait,settle,source)
    revoke=bind_cast(bus,"/org/freedesktop/portal/desktop",calls,node)

    def links():
        entries=json.loads(sp.check_output(["pw-dump"],timeout=4))
        return sum(int(n["info"]["output-node-id"])==node for n in entries if n["type"]=="PipeWire:Interface:Link")

    original=out/"original.png"
    Image.new("RGB",(160,130),"navy").save(original)
    app=start("app",["./FlyPin.Save","--cast-revoke-smoke",original,result])
    wait((result/"seen-0").is_file,"first shared frame",15)
    expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert calls==expected,calls
    linked=links()
    assert linked>0,"missing input link"
    source.update(frame(48))
    wait((result/"seen-48").is_file,"320x248")
    source.update(frame(112))
    wait((result/"stop").is_file,"320x312")
    revoke()
    wait((result/"ready").is_file,"stopped controls and retained size")
    source.update(frame(176))
    settle(.9)
    held=links()
    assert calls==expected+["Closed"],calls
    print(f"::notice title=F06-19 transport::links live={linked}, stopped={held}, later source frames={source.sent}")
    assert held==0 or source.sent>=2,"private source stalled"
    # Compare the actual stopped toolbar pixels before clicking Done.
    sp.run(["scrot","-o",out/"retained.png"],env=host,check=True,timeout=4)
    cv2.setNumThreads(1)
    desktop=cv2.imread(str(out/"retained.png"))
    patch=cv2.imread(str(result/"bar.png"))[3:-3,3:-3]
    assert patch.std()>2
    _,score,_,(bx,by)=cv2.minMaxLoc(cv2.matchTemplate(desktop,patch,cv2.TM_CCOEFF_NORMED))
    seen=desktop[by:by+patch.shape[0],bx:bx+patch.shape[1]]
    agreement=float(np.mean(cv2.absdiff(patch,seen).max(axis=2)<=9))
    assert score>.72 and agreement>.78,("stopped toolbar not visible",score,agreement)
    dx,dy=map(int,(result/"ready").read_text().split())
    assert x<=bx-3+dx<x+1600 and y<=by-3+dy<y+1000
    xd("mousemove",bx-3+dx,by-3+dy,"sleep",".12","click",1)
    wait(lambda:app.poll() is not None,"editor export",13)
    assert app.returncode==0 and (result/"clicked").read_text()=="done",app.returncode
    assert calls==expected+["Closed","Close"] and links()==0,calls
    reference=page.crop((0,0,320,312))
    def same(path):
        with Image.open(path) as image:
            assert image.size==reference.size and image.convert("RGBA").getchannel("A").getextrema()==(255,255),image.size
            assert image.convert("RGB").tobytes()==reference.tobytes(),"stitch pixels changed"
    same(result/"scroll.png")
    archive,=(result/"env/data/history").glob("*--自动截图.flypin")
    with ZipFile(archive) as z:
        same(io.BytesIO(z.read("baseline.png")))
    print(f"::notice title=Wayland F06-19::MEASURED Weston private Session.Closed 200+48+64, "
          f"stopped, Done click, PNG and history 320x312 exact, one grant, links {linked}/{held}/0")


if __name__=="__main__":
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if len(sys.argv)==2:
        supervise(Path(sys.argv[1]).resolve(strict=True))
    else:
        assert len(sys.argv)==3 and sys.argv[1]=="--seat"
        out=Path(sys.argv[2])
        try:
            with ExitStack() as stack:
                run(stack,out)
        except Exception as error:
            log=" / ".join(p.read_text(errors="replace")[-480:] for p in (
                out/"app.log",out/"capture/failure.txt") if p.exists())
            print(f"::error title=Wayland F06-19::{error} {log}".replace("\n"," / ")[:940])
            raise

"""F06-11. Isolated Weston seat and a single, private PipeWire window grant."""
from contextlib import ExitStack
import io
import os
from pathlib import Path
import random
import re
import shutil
import socket
import subprocess as sp
import sys
import tempfile
import time
from zipfile import ZipFile

import cv2
from gi.repository import Gio,GLib
import numpy as np
from PIL import Image,ImageChops
from wayland_record_input import active_links,pipewire_snapshot


def launch(binary,provider,cases):
    assert cases and set(cases)<={"inside","outside","disabled","unsupported","stationary","pin-key","pin-menu","pin-revoke","pin-close"} and len(cases)==len(set(cases))
    native=binary/"env/bin/libflypin-portal.so"
    assert native.is_file() and (binary/"FlyPin.Save").is_file()
    failed=[]
    for mode in cases:
        out=Path.cwd()/"artifacts/parity/wayland-input"/("scroll-pointer-"+mode)
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-scroll-",dir=os.environ["RUNNER_TEMP"]) as temp:
            home=Path(temp)
            app=home/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            (app/"env/bin").mkdir(parents=True)
            shutil.copy2(native,app/"env/bin")
            shutil.copy2(provider,home/"wayland-cursor-source")
            env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                     XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",LANG="C.UTF-8",
                     LIBGL_ALWAYS_SOFTWARE="1",XDG_SESSION_TYPE="wayland",FLYPIN_SCROLL_CURSOR=mode)
            for key in list(env):
                if key.startswith(("PIPEWIRE_","PULSE_","DBUS_","WAYLAND_","FLYPIN_WAYLAND_")) or key in (
                    "DISPLAY","SWAYSOCK","XDG_CURRENT_DESKTOP"):
                    env.pop(key)
            try:
                sp.run(["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                        "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out],
                       cwd=app,env=env,timeout=75,check=True)
            except (sp.CalledProcessError,sp.TimeoutExpired):
                failed.append(mode)
    if failed:
        raise SystemExit("Failed private cursor seats "+str(failed))


def grant(bus,node,serial,calls,mode):
    root="/org/freedesktop/portal/desktop"
    V=GLib.Variant
    schema=Gio.DBusNodeInfo.new_for_xml("""<node>
    <interface name="org.freedesktop.portal.ScreenCast">
      <property name="AvailableCursorModes" type="u" access="read"/>
      <property name="AvailableSourceTypes" type="u" access="read"/>
      <property name="version" type="u" access="read"/>
      <method name="CreateSession"><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="SelectSources"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="Start"><arg type="o" direction="in"/><arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="OpenPipeWireRemote"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="h" direction="out"/></method>
    </interface>
    <interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
    </node>""")
    monitor=mode=="clock-monitor"
    client=session=None
    reads=[]
    def prop(conn,sender,path,interface,key):
        reads.append(key)
        return V("u",{"AvailableCursorModes":1 if mode=="unsupported" else 5,"AvailableSourceTypes":3 if monitor else 2,"version":5}[key])

    def receive(conn,sender,path,interface,method,args,reply):
        nonlocal client,session
        try:
            if method=="Close":
                assert sender==client and path==session
                calls.append(method)
                reply.return_value(V("()",()))
                return
            values=args.unpack()
            opts=values[-1]
            if method!="CreateSession":
                assert sender==client and values[0]==session
            if method=="OpenPipeWireRemote":
                assert calls[-1]=="Start",calls
                with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as remote:
                    remote.connect(str(Path.home()/"pipewire-0"))
                    fds=Gio.UnixFDList.new()
                    index=fds.append(remote.fileno())
                    calls.append(method)
                    reply.return_value_with_unix_fd_list(V("(h)",(index,)),fds)
                return
            owner=sender[1:].replace(".","_")+"/"
            request=root+"/request/"+owner+opts["handle_token"]
            values={}
            if method=="CreateSession":
                assert not calls,calls
                client=sender
                session=root+"/session/"+owner+opts["session_handle_token"]
                conn.register_object(session,schema.interfaces[1],receive)
                values["session_handle"]=V("s",session)
            elif method=="SelectSources":
                assert opts["types"]==(3 if monitor else 2) and not opts["multiple"] and not opts.get("persist_mode",0),opts
                if monitor or mode=="unsupported" or mode.startswith("pin-"):
                    assert "cursor_mode" not in opts,opts
                else:
                    assert opts.get("cursor_mode",1)==(1 if mode=="disabled" else 4),("cursor_mode",opts)
                assert monitor or mode=="disabled" or mode.startswith("pin-") or "AvailableCursorModes" in reads,reads
            elif method=="Start":
                values["streams"]=V("a(ua{sv})",[(node,{"source_type":V("u",1 if monitor else 2),"pipewire-serial":V("t",serial)})])
            calls.append(method)
            reply.return_value(V("(o)",(request,)))
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(0,values)))
        except Exception as error:
            calls.append(repr(error))
            reply.return_dbus_error("org.freedesktop.portal.Error.Failed",str(error))
    bus.register_object(root,schema.interfaces[0],receive,prop)
    def revoke():
        assert session and client and calls[-1]=="OpenPipeWireRemote"
        bus.emit_signal(client,session,"org.freedesktop.portal.Session","Closed",V("()",()))
    return revoke


def trial(stack,out,mode,calls):
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-scroll-")
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and Path.cwd()==home/"FlyPin"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")
    assert not os.environ.get("WAYLAND_DISPLAY")
    host=dict(os.environ)
    procs=[]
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
    def wait(predicate,label,timeout=8):
        stop=time.monotonic()+timeout
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if predicate():
                return
            assert time.monotonic()<stop and all(p.poll() is None for p in procs),label
            time.sleep(.04)
    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],env=host,text=True,timeout=3)

    display="scroll-pointer"
    start("weston",["weston","--backend=x11-backend.so","--width=1600","--height=1000",
                    "--socket="+display,"--idle-time=0","--no-config"])
    wait((home/display).is_socket,"private Weston")
    time.sleep(.8)
    tree=sp.check_output(["xwininfo","-root","-tree"],env=host,text=True)
    win,=re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
    geo=dict(s.split("=") for s in xd("getwindowgeometry","--shell",win).splitlines())
    x,y=int(geo["X"]),int(geo["Y"])
    xd("windowfocus",win,"mousemove",x+1450,y+920)
    os.environ.pop("DISPLAY")
    os.environ["WAYLAND_DISPLAY"]=display
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    name="org.freedesktop.DBus"
    assert bus.call_sync(name,"/org/freedesktop/DBus",name,"RequestName",
        GLib.Variant("(su)",("org.freedesktop.portal.Desktop",4)),None,Gio.DBusCallFlags.NONE,2500,None).unpack()==(1,)
    page=Image.frombytes("RGB",(320,440),random.Random(6011).randbytes(320*440*3))
    (home/"page.bgrx").write_bytes(page.tobytes("raw","BGRX"))
    # Hotspot y=140 maps to the first deleted row 160 at offset 40.
    # Reuse the cursor ID and shape. In the stationary case, stop video
    # entirely after the last scroll and change the position separately.
    steps=[(0,95,74,1),(40,120,140,1)]
    steps+= [(0,5,100,0),(40,5,100,0)] if mode=="outside" else [(80,193,102,0),(40,201,87,0)]
    if mode=="stationary":
        steps[-1]=(40,119,90,1)
    def publish(state):
        path=home/"next-state"
        path.write_text(" ".join(map(str,state))+"\n")
        path.replace(home/"state.txt")
    publish(steps[0])
    start("pipewire",["pipewire"])
    wait((home/"pipewire-0").is_socket,"private PipeWire")
    start("wireplumber",["wireplumber"])
    time.sleep(.7)
    arguments=[home/"wayland-cursor-source",home/"page.bgrx",home/"state.txt"]
    if mode in ("disabled","unsupported") or mode.startswith("pin-"):
        arguments.append("--no-cursor")
    start("source",arguments)
    sources=[]
    def connected():
        sources[:]=[n for n in pipewire_snapshot() if n["type"]=="PipeWire:Interface:Node" and
                    n["info"]["props"].get("media.class")=="Video/Source"]
        return bool(sources)
    wait(connected,"private cursor provider")
    source,=sources
    node=source["id"]
    serial=int(source["info"]["props"]["object.serial"])
    revoke=grant(bus,node,serial,calls,mode)
    original=out/"original.png"
    Image.new("RGB",(160,130),"navy").save(original)
    app=start("app",["./FlyPin.Save","--cast-scroll-smoke",original,result])
    if mode.startswith("pin-"):
        expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
        def check(name,row):
            with Image.open(result/(name+".png")) as pin:
                sample=page.crop((20,row+20,300,row+180))
                assert pin.size==sample.size and pin.convert("RGBA").getchannel("A").getextrema()==(255,255)
                diff=ImageChops.difference(pin.convert("RGB"),sample).getbbox()
                assert not diff,(name,diff)
        wait((result/"first").is_file,"initial live window",16)
        assert calls==expected and active_links(node)==1,calls
        check("initial",0)
        publish((120,100,50,0))
        wait((result/"updated").is_file,"live replacement")
        check("next",120)
        assert calls==expected and active_links(node)==1
        time.sleep(.4)
        sp.run(["scrot","-o",out/"pin.png"],env=host,check=True,timeout=4)
        scene=cv2.imread(str(out/"pin.png"))
        needle=cv2.imread(str(result/"next.png"))[40:120,80:200]
        _,score,_,(bx,by)=cv2.minMaxLoc(cv2.matchTemplate(scene,needle,cv2.TM_CCOEFF_NORMED))
        assert score>.78,("pin on Weston",score)
        (result/"end").touch()
        time.sleep(.2)
        if mode=="pin-key":
            xd("mousemove",bx+60,by+40,"sleep",".15","click",1,"sleep",".25","key","f")
        elif mode=="pin-revoke":
            revoke()
        wait(lambda:calls==expected+["Close"] and active_links(node)==0,"portal and PipeWire detached")
        publish((0,30,40,0))
        wait(lambda:app.poll() is not None,"pin state after stop",12)
        assert app.returncode==0 and (result/"passed").exists() and calls==expected+["Close"],calls
        if mode!="pin-close":
            check("frozen",120)
        detail=(f"F04-34 {mode} Weston, private window grant, PipeWire serial {serial}, 44800 pixels exact "
                f"before/after update, desktop match {score:.3f}, one Close and 0 links, "+(result/"passed").read_text())
        print("::notice title=Wayland live pin::"+detail,flush=True)
        (out/"passed.txt").write_text(detail)
        return
    for n,step in enumerate(steps):
        if n:
            publish(step)
        wait((result/f"seen-{n}").is_file,f"step {n} {step}",16 if not n else 7)
        assert (result/f"seen-{n}").read_text()==f"280 × {160+step[0]}"
        time.sleep(.35)
    if mode=="stationary":
        # First drain the last video at its original hotspot. Don't send
        # the new location until the real reader reports status 2.
        for px,py in [(119,90),(201,87)]:
            publish((40,px,py,2))
            marker=result/f"cursor-only-{px}"
            wait(marker.is_file,f"status 2 at {px},{py}")
            assert marker.read_text()=="2"
    wait((result/"ready").is_file,"physical Done ready")
    expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert calls==expected and active_links(node)==1,calls
    sp.run(["scrot","-o",out/"desktop.png"],env=host,check=True,timeout=4)
    cv2.setNumThreads(1)
    desktop=cv2.imread(str(out/"desktop.png"))
    patch=cv2.imread(str(result/"bar.png"))[3:41,3:-3]
    assert patch.std()>2
    _,score,_,(bx,by)=cv2.minMaxLoc(cv2.matchTemplate(desktop,patch,cv2.TM_CCOEFF_NORMED))
    seen=desktop[by:by+patch.shape[0],bx:bx+patch.shape[1]]
    agreement=float(np.mean(cv2.absdiff(patch,seen).max(axis=2)<=9))
    assert score>.72 and agreement>.78,("toolbar pixels",score,agreement)
    dx,dy=map(int,(result/"ready").read_text().split())
    assert x<=bx-3+dx<x+1600 and y<=by-3+dy<y+1000
    xd("mousemove",bx-3+dx,by-3+dy,"sleep",".12","click",1)
    wait(lambda:app.poll() is not None,"workbench PNG",13)
    assert app.returncode==0 and (result/"clicked").read_text()=="done",app.returncode
    assert calls==expected+["Close"] and active_links(node)==0,calls

    reference=page.crop((20,20,300,220))
    if mode=="stationary":
        frames=[line.split(" ",1)[1] for line in (out/"source.log").read_text().splitlines() if line.startswith("frame=")]
        drain="row=40 x=119 y=90 mode=2 video=0"
        moved="row=40 x=201 y=87 mode=2 video=0"
        first=frames.index(drain)
        last=frames.index(moved)
        assert 0<first<last and frames[first-1]=="row=40 x=119 y=90 mode=1 video=256000",frames[-8:]
        assert all(line==drain for line in frames[first:last]) and all(line==moved for line in frames[last:]),frames[-8:]
    if mode in ("inside","stationary"):
        # Source hotspot (201,87) minus the crop, plus 40 rows of scroll.
        for j in range(-9,10):
            for i in range(-9,10):
                gap=min(abs(i),abs(j))
                if gap<2:
                    reference.putpixel((181+i,107+j),(255,255,255) if gap==0 else (0,0,0))
    reference.save(out/"expected.png")
    def same(path,label):
        with Image.open(path) as image:
            assert image.size==reference.size and image.convert("RGBA").getchannel("A").getextrema()==(255,255),image.size
            diff=ImageChops.difference(image.convert("RGB"),reference).getbbox()
            assert not diff,(label,"cursor mismatch",diff)
    same(result/"scroll.png","PNG")
    archive,=(result/"env/data/history").glob("*--自动截图.flypin")
    with ZipFile(archive) as z:
        same(io.BytesIO(z.read("baseline.png")),"archive")
    metadata=mode in ("inside","outside","stationary")
    detail=(f"F06-11 private Weston, one PipeWire window, cursor_mode={4 if metadata else 'omitted' if mode=='unsupported' else 'hidden'}, "
            f"offsets {[s[0] for s in steps]}, Done, 56000 pixels exact in PNG and history, "
            +("two status 2 updates, zero video resumed, one cross at 181,107" if mode=="stationary"
              else "one cross at 181,107" if mode=="inside" else "no cursor after trim" if mode=="outside"
              else "modes=1, preference kept on, clean" if mode=="unsupported" else "disabled, clean"))
    (out/"checks.txt").write_text(detail+"\nPASS\n")
    print(f"::notice title=Wayland cursor {mode}::{detail}")


if __name__=="__main__":
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        launch(Path(sys.argv[1]).resolve(strict=True),Path(sys.argv[2]).resolve(strict=True),sys.argv[3:])
    else:
        mode=os.environ["FLYPIN_SCROLL_CURSOR"]
        out=Path(sys.argv[2])
        calls=[]
        try:
            with ExitStack() as stack:
                trial(stack,out,mode,calls)
        except Exception as error:
            log=" / ".join(p.read_text(errors="replace")[-310:] for p in (
                out/"source.log",out/"app.log",out/"capture/failure.txt") if p.exists())
            print(f"::error title=Wayland cursor {mode}::{error} calls={calls} {log}".replace("\n"," / ")[:1050])
            raise

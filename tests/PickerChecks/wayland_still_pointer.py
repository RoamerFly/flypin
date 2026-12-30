"""F01-17. Single-use private monitor, native Weston picker and physical inputs."""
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

from gi.repository import Gio,GLib
from PIL import Image,ImageChops
from wayland_record_input import active_links,pipewire_snapshot


def launch(binary,provider,cases):
    assert cases and set(cases)<={"still","cancel","unsupported"} and len(cases)==len(set(cases))
    native=binary/"env/bin/libflypin-portal.so"
    assert native.is_file() and (binary/"FlyPin.Save").is_file()
    failed=[]
    for mode in cases:
        out=Path.cwd()/"artifacts/parity/wayland-input"/("still-pointer-"+mode)
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-still-",dir=os.environ["RUNNER_TEMP"]) as temp:
            home=Path(temp)
            app=home/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            (app/"env/bin").mkdir(parents=True)
            shutil.copy2(native,app/"env/bin")
            shutil.copy2(provider,home/"provider")
            env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                     XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",LANG="C.UTF-8",
                     LIBGL_ALWAYS_SOFTWARE="1",XDG_SESSION_TYPE="wayland")
            for key in list(env):
                if key.startswith(("PIPEWIRE_","PULSE_","DBUS_","WAYLAND_","FLYPIN_")) or key in (
                    "DISPLAY","SWAYSOCK","XDG_CURRENT_DESKTOP"):
                    env.pop(key)
            try:
                sp.run(["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                        "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",mode,out],
                       cwd=app,env=env,timeout=75,check=True)
            except (sp.CalledProcessError,sp.TimeoutExpired):
                failed.append(mode)
    if failed:
        raise SystemExit("Failed private still seats "+str(failed))


def portal(bus,node,serial,mode,calls):
    root="/org/freedesktop/portal/desktop"
    V=GLib.Variant
    schema=Gio.DBusNodeInfo.new_for_xml("""<node>
    <interface name="org.freedesktop.portal.ScreenCast">
      <property name="AvailableCursorModes" type="u" access="read"/>
      <property name="AvailableSourceTypes" type="u" access="read"/>
      <method name="CreateSession"><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="SelectSources"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="Start"><arg type="o" direction="in"/><arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
      <method name="OpenPipeWireRemote"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="h" direction="out"/></method>
    </interface>
    <interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
    <interface name="org.freedesktop.portal.Screenshot"><method name="Screenshot">
      <arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/>
    </method></interface>
    </node>""")
    client=session=None
    def prop(conn,sender,path,interface,key):
        calls.append(key)
        return V("u",{"AvailableCursorModes":1 if mode=="unsupported" else 5,"AvailableSourceTypes":1}[key])

    def receive(conn,sender,path,interface,method,args,reply):
        nonlocal client,session
        calls.append(method)
        try:
            if method=="Close":
                assert sender==client and path==session
                Path("session-closed").write_text("closed")
                reply.return_value(V("()",()))
                return
            args=args.unpack()
            opts=args[-1]
            if method not in ("CreateSession","Screenshot"):
                assert sender==client and args[0]==session
            if method=="OpenPipeWireRemote":
                assert mode=="still" and calls[-2]=="Start"
                with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as remote:
                    remote.connect(str(Path.home()/"pipewire-0"))
                    fds=Gio.UnixFDList.new()
                    index=fds.append(remote.fileno())
                    reply.return_value_with_unix_fd_list(V("(h)",(index,)),fds)
                return
            owner=sender[1:].replace(".","_")+"/"
            request=root+"/request/"+owner+opts["handle_token"]
            result={}
            status=0
            if method=="CreateSession":
                assert mode!="unsupported" and session is None
                client=sender
                session=root+"/session/"+owner+opts["session_handle_token"]
                conn.register_object(session,schema.interfaces[1],receive)
                result["session_handle"]=V("s",session)
            elif method=="SelectSources":
                assert opts["types"]==1 and not opts["multiple"] and opts["cursor_mode"]==4,opts
                assert not opts.get("persist_mode",0) and "restore_token" not in opts,opts
            elif method=="Start":
                if mode=="cancel":
                    status=1
                else:
                    result["streams"]=V("a(ua{sv})",[(node,{"source_type":V("u",1),"pipewire-serial":V("t",serial),
                        "position":V("(ii)",(0,0)),"size":V("(ii)",(1600,1000))})])
            elif method=="Screenshot":
                assert mode=="unsupported" and opts["interactive"] and session is None
                result["uri"]=V("s",(Path.home()/"image.png").as_uri())
            reply.return_value(V("(o)",(request,)))
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(status,result)))
        except Exception as error:
            calls.append(repr(error))
            reply.return_dbus_error("org.freedesktop.portal.Error.Failed",str(error))
    bus.register_object(root,schema.interfaces[0],receive,prop)
    bus.register_object(root,schema.interfaces[2],receive)


def seat(stack,out,mode,calls):
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-still-")
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and Path.cwd()==home/"FlyPin"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")
    assert not os.environ.get("WAYLAND_DISPLAY")
    host=dict(os.environ)
    procs=[]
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
    def wait(check,label,timeout=9):
        stop=time.monotonic()+timeout
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if check():
                return
            assert time.monotonic()<stop and all(p.poll() is None for p in procs),label
            time.sleep(.03)
    def marker(name):
        path=Path(name)
        wait(lambda:path.is_file() and path.stat().st_size>0,name,14)
        return path.read_text()
    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],env=host,text=True,timeout=4)

    display="still-pointer"
    start("weston",["weston","--backend=x11-backend.so","--width=1600","--height=1000",
                    "--socket="+display,"--idle-time=0","--no-config"])
    wait((home/display).is_socket,"private Weston")
    time.sleep(.8)
    tree=sp.check_output(["xwininfo","-root","-tree"],env=host,text=True)
    win,=re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
    geo=dict(s.split("=") for s in xd("getwindowgeometry","--shell",win).splitlines())
    x,y=int(geo["X"]),int(geo["Y"])
    xd("windowfocus",win,"mousemove",x+900,y+540)
    os.environ.pop("DISPLAY")
    os.environ["WAYLAND_DISPLAY"]=display
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    name="org.freedesktop.DBus"
    assert bus.call_sync(name,"/org/freedesktop/DBus",name,"RequestName",
        GLib.Variant("(su)",("org.freedesktop.portal.Desktop",4)),None,Gio.DBusCallFlags.NONE,2500,None).unpack()==(1,)
    base=Image.frombytes("RGB",(1600,1000),random.Random(1017).randbytes(1600*1000*3))
    base.putpixel((800,444),(11,42,191))
    stamped=base.copy()
    for j in range(-9,10):
        for i in range(-9,10):
            gap=min(abs(i),abs(j))
            if gap<2:
                stamped.putpixel((900+i,540+j),(255,255,255) if gap==0 else (0,0,0))
    node=serial=None
    granted=mode=="still"
    if granted:
        (home/"page.bgrx").write_bytes(base.tobytes("raw","BGRX"))
        (home/"state.txt").write_text("0 900 540 1\n")
        start("pipewire",["pipewire"])
        wait((home/"pipewire-0").is_socket,"private PipeWire")
        start("wireplumber",["wireplumber"])
        time.sleep(.7)
        start("source",[home/"provider",home/"page.bgrx",home/"state.txt"])
        sources=[]
        def connected():
            sources[:]=[n for n in pipewire_snapshot() if n["type"]=="PipeWire:Interface:Node" and
                        n["info"]["props"].get("media.class")=="Video/Source"]
            return bool(sources)
        wait(connected,"private PipeWire monitor")
        source,=sources
        node=source["id"]
        serial=int(source["info"]["props"]["object.serial"])
    elif mode=="unsupported":
        base.save(home/"image.png")
    portal(bus,node,serial,mode,calls)
    app=start("app",["./FlyPin.Save",mode])
    def check_calls():
        properties=["AvailableCursorModes","AvailableSourceTypes"]
        if mode=="unsupported":
            assert calls in ([properties[0],"Screenshot"],properties+["Screenshot"]),calls
        else:
            expected=properties+["CreateSession","SelectSources","Start"]
            if granted:
                expected.append("OpenPipeWireRemote")
            assert calls==expected+["Close"],calls
    def snap(label,active):
        time.sleep(.28)
        path=out/(label+".png")
        sp.run(["scrot","-o",path],env=host,check=True,timeout=4)
        with Image.open(path) as image:
            area=(879,519,922,562)
            seen=image.crop((x+879,y+519,x+922,y+562)).convert("RGB")
        diff=ImageChops.difference(seen,(stamped if active else base).crop(area)).getbbox()
        assert not diff,(label,"picker pointer patch",diff)

    if mode!="cancel":
        assert marker("picker")==str(granted),"initial pointer"
        check_calls()
        if granted:
            assert active_links(node)==0,"picker opened with stream attached"
            assert "frame=0 row=0 x=900 y=540 mode=1 video=6400000" in (out/"source.log").read_text()
        time.sleep(.6)
        xd("mousemove",x+610,y+370,"sleep",".15","mousedown",1,"sleep",".18","mousemove",x+890,y+590,
           "sleep",".12","mousemove",x+1290,y+730,"sleep",".16","mouseup",1)
        coords=list(map(int,marker("buttons").split()))
        assert coords[:4]==[610,370,680,360] and len(coords)==8,coords
        mx,my,ex,ey=coords[4:]
        xd("mousemove",x+1120,y+570)
        snap("initial",granted)
        xd("key","--delay",95,"grave")
        assert marker("grave-1")=="False"
        snap("off",False)
        if granted:
            xd("key","--delay",95,"grave")
            assert marker("grave-2")=="True"
            snap("on",True)
        xd("mousemove",x+mx,y+my,"sleep",".15","click",1)
        menu=marker("menu")
        assert menu==("True True True" if granted else "absent"),menu
        time.sleep(.28)
        sp.run(["scrot","-o",out/"more.png"],env=host,check=True,timeout=4)
        xd("key","--delay",95,"Escape")
        marker("dismissed")
        xd("sleep",".24","mousemove",x+ex,y+ey,"sleep",".2","click",1)
    wait(lambda:app.poll() is not None,"capture completed",15)
    assert app.returncode==0,app.returncode
    check_calls()
    records=list(Path("env/data/history").glob("*.flypin"))
    if mode=="cancel":
        assert not records and not Path("still.png").exists() and not Path("picker").exists()
        detail="Start cancelled, one session closed, no remote, Screenshot, picker, PNG or history"
    else:
        reference=(stamped if granted else base).crop((610,370,1290,730))
        reference.save(out/"expected.png")
        def same(path,label):
            with Image.open(path) as image:
                assert image.size==reference.size and image.convert("RGBA").getchannel("A").getextrema()==(255,255),image.size
                diff=ImageChops.difference(image.convert("RGB"),reference).getbbox()
                assert not diff,(label,"cursor mismatch",diff)
        shutil.copy2("still.png",out)
        same("still.png","PNG")
        archive,=records
        assert archive.name.endswith("--自动截图.flypin")
        with ZipFile(archive) as z:
            same(io.BytesIO(z.read("baseline.png")),"archive")
        detail=("types=1 cursor_mode=4, closed before picker, links 0, first hotspot 900,540, moved, grave off/on, More checked"
                if granted else "modes=1, Screenshot only, grave ignored, no pointer option")
        detail+=", Edit click, PNG + history 244800 pixels exact, preference on"
    (out/"checks.txt").write_text(detail+"\nPASS\n")
    print(f"::notice title=Wayland still {mode}::F01-17 Weston private portal, {detail}")


if __name__=="__main__":
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        launch(Path(sys.argv[1]).resolve(strict=True),Path(sys.argv[2]).resolve(strict=True),sys.argv[3:])
    else:
        mode=sys.argv[2]
        out=Path(sys.argv[3])
        calls=[]
        try:
            with ExitStack() as stack:
                seat(stack,out,mode,calls)
        except Exception as error:
            log=" / ".join(p.read_text(errors="replace")[:510] for p in (
                out/"source.log",out/"app.log") if p.exists())
            print(f"::error title=Wayland still {mode}::{error} calls={calls} {log}".replace("\n"," / ")[:1070])
            raise

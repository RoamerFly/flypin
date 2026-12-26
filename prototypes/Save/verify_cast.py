"""Private portal fixture and real PipeWire stream. Never use a desktop's remote."""
import json, random, threading
from PIL import Image, ImageChops
import os
from pathlib import Path
import socket
import subprocess as sp
import sys
import tempfile
import time
from gi.repository import GLib, Gio

if len(sys.argv)==2:
    with tempfile.TemporaryDirectory(prefix="flypin-cast-") as location:
        env = dict(os.environ, HOME=location, XDG_RUNTIME_DIR=location, XDG_CONFIG_HOME=location+"/config")
        for key in ("DISPLAY","WAYLAND_DISPLAY","DBUS_SESSION_BUS_ADDRESS","PIPEWIRE_REMOTE","PIPEWIRE_RUNTIME_DIR"):
            env.pop(key,None)
        sp.run(["dbus-run-session","--",sys.executable,"-Bu",__file__,"--child",location,sys.argv[1]],
               check=True,env=env,timeout=65)
    sys.exit()
if len(sys.argv)!=4 or sys.argv[1]!="--child" or sys.argv[2]!=os.environ.get("XDG_RUNTIME_DIR"):
    sys.exit("Expected FlyPin.Save path")
root=Path(sys.argv[2])
exe=Path(sys.argv[3]).resolve()
V=GLib.Variant
bus=Gio.bus_get_sync(Gio.BusType.SESSION)
service="org.freedesktop.portal.Desktop"
base="/org/freedesktop/portal/desktop"
node=Gio.DBusNodeInfo.new_for_xml("""<node>
<interface name="org.freedesktop.portal.ScreenCast">
<method name="CreateSession"><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="SelectSources"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="Start"><arg type="o" direction="in"/><arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
<method name="OpenPipeWireRemote"><arg type="o" direction="in"/><arg type="a{sv}" direction="in"/><arg type="h" direction="out"/></method>
</interface>
<interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
<interface name="org.freedesktop.portal.Request"><method name="Close"/></interface>
</node>""")
calls=[]


def receive(conn,sender,path,interface,method,args,reply):
    global session, client
    client=sender
    print(method,flush=True)
    calls.append(interface.split(".")[-1]+method if method=="Close" else method)
    if method=="Close":
        if mode=="timeout" and interface.endswith(".Request"):
            conn.emit_signal(sender,session,"org.freedesktop.portal.Session","Closed",V("(a{sv})",({},)))
        reply.return_value(V("()",()))
        return
    values=args.unpack()
    options=values[-1]
    owner=sender[1:].replace(".","_")
    if method!="CreateSession":
        assert values[0]==session
    if method=="OpenPipeWireRemote":
        with socket.socket(socket.AF_UNIX,socket.SOCK_STREAM) as remote:
            remote.connect(str(root/"pipewire-0"))
            fds=Gio.UnixFDList.new()
            index=fds.append(remote.fileno())
            reply.return_value_with_unix_fd_list(V("(h)",(index,)),fds)
        return
    handle=base+"/request/"+owner+"/"+options["handle_token"]
    result={}
    if method=="CreateSession":
        session=base+"/session/"+owner+"/"+options["session_handle_token"]
        conn.register_object(session,node.interfaces[1],receive)
        result["session_handle"]=V("s",session)
    if method=="SelectSources":
        assert options["types"]==2 and not options["multiple"]
    status=0
    if method=="Start":
        if mode=="timeout":
            conn.register_object(handle,node.interfaces[2],receive)
            reply.return_value(V("(o)",(handle,)))
            return
        if mode=="decline":
            status=1
        else:
            props={"source_type":V("u",1 if mode=="monitor" else 2)}
            if mode=="serial":
                props["pipewire-serial"]=V("t",source["info"]["props"]["object.serial"])
            result["streams"]=V("a(ua{sv})",[(source["id"],props)]*(2 if mode=="multiple" else 1))
    conn.emit_signal(sender,handle,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(status,result)))
    reply.return_value(V("(o)",(handle,)))


def run():
    global source, mode
    bus.register_object(base,node.interfaces[0],receive)
    bus.call_sync("org.freedesktop.DBus","/org/freedesktop/DBus","org.freedesktop.DBus","RequestName",
                  V("(su)",(service,0)),None,Gio.DBusCallFlags.NONE,5000,None)
    for _ in range(80):
        time.sleep(.1)
        nodes=json.loads(sp.check_output(["pw-dump"],timeout=5))
        streams=[n for n in nodes if n["type"]=="PipeWire:Interface:Node" and
                 n["info"]["props"].get("media.class")=="Video/Source"]
        if streams:
            source,=streams
            print("node",source["id"],source["info"]["props"].get("object.serial"))
            break
    else:
        raise RuntimeError([n["info"]["props"].get("media.class") for n in nodes if n["type"]=="PipeWire:Interface:Node"])
    original=reference.crop((4,4,184,100))
    original.save(root/"original.png")
    for mode in ("scroll","revoke","serial","monitor","multiple","decline","timeout"):
        calls.clear()
        target=root/mode
        ui=mode in ("scroll","revoke")
        cmd=[exe,"--probe-window-cast"]
        if ui:
            cmd=["xvfb-run","-a","env","WAYLAND_DISPLAY=private-test",exe,
                 "--cast-"+mode+"-smoke",root/"original.png",target]
        with sp.Popen(cmd,stdout=sp.PIPE,text=True) as child:
            loop=GLib.MainLoop()
            def poll():
                if child.poll() is not None:
                    loop.quit()
                    return False
                if (target/"stop").exists():
                    (target/"stop").unlink()
                    bus.emit_signal(client,session,"org.freedesktop.portal.Session","Closed",V("(a{sv})",({},)))
                return True
            GLib.timeout_add(60,poll)
            loop.run()
            out=child.stdout.read()
            if (target/"failure.txt").exists():
                print((target/"failure.txt").read_text())
            expected=["CreateSession","SelectSources","Start"]
            if mode=="timeout":
                expected.append("RequestClose")
            if ui or mode=="serial":
                expected.append("OpenPipeWireRemote")
            assert calls==expected+["SessionClose"],calls
            assert child.returncode==int(mode in ("multiple","monitor")), (mode,child.returncode,out)
            if ui:
                with Image.open(target/"scroll.png") as saved:
                    wanted=reference if mode=="scroll" else original
                    assert saved.size==wanted.size,saved.size
                    assert not ImageChops.difference(saved.convert("RGB"),wanted).getbbox()
                    assert saved.convert("RGBA").getchannel("A").getextrema()==(255,255)
            elif not child.returncode:
                assert out.strip()==dict(timeout="cancelled",decline="declined",serial="window 320x200")[mode],out
            print("PASS",mode,calls)


reference=Image.frombytes("RGB",(320,440),random.Random(42).randbytes(320*440*3))

def feed(pipe):
    frames=[reference.crop((0,y,320,y+200)).tobytes("raw","BGRX") for y in (0,48,112,176,240)]
    try:
        while True:
            i=sum((root/"scroll"/f"seen-{n}").exists() for n in (0,48,112,176))
            pipe.write(frames[i])
            pipe.flush()
            time.sleep(.1)
    except BrokenPipeError:
        pass


tasks=[]
try:
    tasks.append(sp.Popen(["pipewire"]))
    for _ in range(60):
        if (root/"pipewire-0").is_socket():
            break
        time.sleep(.1)
    assert (root/"pipewire-0").is_socket()
    tasks.append(sp.Popen(["wireplumber"]))
    time.sleep(.65)
    tasks.append(sp.Popen(["gst-launch-1.0","-q","fdsrc","fd=0","!","rawvideoparse","format=bgrx",
        "width=320","height=200","framerate=10/1","!","pipewiresink","mode=provide",
        "stream-properties=props,media.class=Video/Source"],stdin=sp.PIPE))
    producer=threading.Thread(target=feed,args=(tasks[-1].stdin,),daemon=True)
    producer.start()
    run()
finally:
    for task in reversed(tasks):
        task.terminate()
        task.wait(5)

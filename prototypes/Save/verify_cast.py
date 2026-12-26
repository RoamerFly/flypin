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
               check=True,env=env,timeout=150)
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
screens=("screen","untyped")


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
        assert options["types"]==(3 if mode in screens else 2) and not options["multiple"]
    status=0
    if method=="Start":
        if mode=="timeout":
            conn.register_object(handle,node.interfaces[2],receive)
            reply.return_value(V("(o)",(handle,)))
            return
        if mode=="decline":
            status=1
        else:
            props={"source_type":V("u",1 if mode in ("monitor","screen") else 2)}
            if mode=="untyped":
                props={}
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
    modes = ["scroll","revoke","serial","monitor","multiple","decline","timeout"]
    if os.getenv("FLYPIN_CAST_RECORD") == "1":
        modes.extend(["record","interrupt"])
    if audio_tests:
        modes.extend(audio_tests)
    if os.getenv("FLYPIN_CAST_SCREEN")=="1":
        modes.extend(screens)
    for mode in modes:
        calls.clear()
        target=root/mode
        audio=audio_tests.get(mode,0)
        interrupted=mode in ("interrupt","lostmix")
        recording=bool(audio) or mode=="record" or mode in screens or interrupted
        ui=recording or mode in ("scroll","revoke")
        cmd=[exe,"--probe-window-cast"]
        if ui:
            flags=["WAYLAND_DISPLAY=private-test"]
            action=mode
            if audio:
                flags.extend(["FLYPIN_XVFB_TEST=1","FLYPIN_XVFB_CAMERA=1",f"FLYPIN_CAST_TONES={audio}"])
                action="interrupt" if interrupted else "record"
            cmd=["xvfb-run","-a","env",*flags,exe,"--cast-"+action+"-smoke",root/"original.png",target]
        if mode in screens:
            cmd=["xvfb-run","-a","-s","-screen 0 1280x800x24 -nolisten tcp",sys.executable,"-Bu",
                 Path(__file__).with_name("verify_cast_screen.py"),exe,target]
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
            if mode in screens: print(out)
            if (target/"failure.txt").exists():
                print((target/"failure.txt").read_text())
            expected=["CreateSession","SelectSources","Start"]
            if mode=="timeout":
                expected.append("RequestClose")
            if ui or mode=="serial":
                expected.append("OpenPipeWireRemote")
            assert calls==expected+["SessionClose"],calls
            assert child.returncode==int(mode in ("multiple","monitor")), (mode,child.returncode,out)
            if recording:
                movies=list(target.glob("*.mp4"))
                if interrupted:
                    movie,=movies
                    assert movie.name.startswith("FlyPin_恢复_")
                    assert len(list(target.glob(".FlyPin-*/clip-*.mkv")))==1
                    assert len(list(target.glob(".FlyPin-*/*.part.mkv")))==1
                else:
                    movie,=movies
                    assert not list(target.glob(".FlyPin-*"))
                tracks=json.loads(sp.check_output(["ffprobe","-v","error","-show_entries",
                    "stream=codec_type,width,height,sample_rate,channels","-of","json",movie],timeout=8))["streams"]
                size=(320,200) if mode in screens else (192,110)
                assert tracks[0]==dict(codec_type="video",width=size[0],height=size[1]),tracks
                assert tracks[1:]==([dict(codec_type="audio",sample_rate="48000",channels=1)] if audio else []),tracks
                raw=sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,"-vf","format=rgb24",
                                     "-fps_mode","passthrough","-f","rawvideo","-"],timeout=10)
                length=size[0]*size[1]*3
                assert len(raw)%length==0
                colors=[]
                pictures=[]
                for pos in range(0,len(raw),length):
                    frame=raw[pos:pos+length]
                    image=Image.frombytes("RGB",size,frame)
                    if mode in screens:
                        # The whole scaled monitor must contain only the background.
                        assert all(hi-lo<18 for lo,hi in image.getextrema()),(pos//length,image.getextrema())
                    inset=image.crop((162,87,189,108))
                    if max(high-low for low,high in inset.getextrema())>100:
                        pictures.append(inset.resize((9,7)).tobytes())
                    channels=image.crop((0,0,148,110)).resize((1,1)).getpixel((0,0))
                    assert max(channels)>230 and sorted(channels)[1]<20,channels
                    colors.append(channels.index(max(channels)))
                print("crop frames",colors.count(1),colors.count(2),"pip",len(pictures),"tracks",len(tracks))
                assert colors.count(1)>=12 and 0 not in colors
                assert colors.count(2)>=10 and colors==sorted(colors)
                if audio==3:
                    assert len(pictures)>.8*len(colors) and len(set(pictures))>=5,len(pictures)
                else:
                    assert not pictures
                if audio:
                    check_audio(movie,audio,colors)
            elif ui:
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
            current=globals().get("mode")
            if current in screens:
                path=root/(current+".bgrx")
                if not path.exists():
                    time.sleep(.05)
                    continue
                pipe.write(path.read_bytes())
            elif current in ("record","interrupt") or current in audio_tests:
                target=root/current
                if (target/"resume").exists() and time.time()-(target/"resume").stat().st_mtime>.8:
                    time.sleep(.1)
                    continue
                color="blue" if (target/"resume").exists() else "red" if (target/"paused").exists() else "lime"
                frame=Image.new("RGB",(320,200),"white")
                frame.paste(color,(32,20,224,130))
                pipe.write(frame.tobytes("raw","BGRX"))
            else:
                pipe.write(frames[i])
            pipe.flush()
            time.sleep(.1)
    except BrokenPipeError:
        pass


audio_tests={"monitoronly":1,"miconly":2,"mixed":3,"lostmix":3} if os.getenv("FLYPIN_CAST_AUDIO")=="1" else {}


def start_audio():
    import math
    from array import array
    os.environ.pop("PULSE_SOURCE",None)
    os.environ.pop("PULSE_SINK",None)
    os.environ["PULSE_SERVER"]="unix:"+str(root/"pulse/native")
    tasks.append(sp.Popen(["pipewire-pulse"]))
    for _ in range(80):
        if (root/"pulse/native").is_socket():
            break
        time.sleep(.1)
    def pulse(*args):
        return sp.check_output(["pactl",*args],text=True,timeout=6).strip()
    for sink in ("flypin_test","flypin_mic"):
        pulse("load-module","module-null-sink","sink_name="+sink,"rate=48000")
    time.sleep(.6)
    pulse("load-module","module-remap-source","master=flypin_mic.monitor","source_name=flypin_capture")
    time.sleep(.6)
    pulse("set-default-source","flypin_capture")
    pulse("set-default-sink","flypin_test")
    assert pulse("get-default-source")=="flypin_capture" and pulse("get-default-sink")=="flypin_test"
    for hz,sink in ((800,"flypin_test"),(1200,"flypin_mic")):
        data=array("h",(int(10500*math.sin(2*math.pi*hz*i/48000)) for i in range(48000)))
        path=root/(sink+".raw")
        path.write_bytes(data.tobytes()*150)
        with path.open("rb") as source:
            tasks.append(sp.Popen(["pacat","--playback","--device="+sink,"--raw","--channels=1",
                                   "--format=s16le","--rate=48000","--latency-msec=20"],stdin=source))


def check_audio(movie,audio,colors):
    from array import array
    import math
    pcm=array("h",sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,"-vn","-ac","1",
                                    "-ar","48000","-f","s16le","-"],timeout=15))
    assert abs(len(pcm)-4000*len(colors))<=1024,(len(pcm),len(colors))
    cut=colors.index(2)*4000
    for i,center in enumerate((38400,cut-24000,cut+38400,len(pcm)-24000)):
        section=pcm[center-4800:center+4800]
        assert len(section)==9600
        def level(hz):
            return round(2*math.hypot(*(sum(x*f(2*math.pi*hz*n/48000) for n,x in enumerate(section))
                                        for f in (math.sin,math.cos)))/len(section))
        levels=(level(800),level(1200))
        print("portal audio",audio,i,levels)
        for value,present in zip(levels,(audio!=2,audio>=2 and i in (0,3))):
            assert (value>2500 if present else value<100),levels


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
    video_input=tasks[-1].stdin
    if audio_tests:
        start_audio()
    producer=threading.Thread(target=feed,args=(video_input,),daemon=True)
    producer.start()
    run()
finally:
    for task in reversed(tasks):
        task.terminate()
        task.wait(5)

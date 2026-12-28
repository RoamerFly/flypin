"""Private portal fixture and real PipeWire stream. Never use a desktop's remote."""
import io, json, random, threading
from zipfile import ZipFile
from PIL import Image, ImageChops
import os
from pathlib import Path
import socket
import shutil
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
               check=True,env=env,timeout=250 if os.getenv("FLYPIN_CAST_AUDIO")=="1" else 150)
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
screens=("screen","untyped","scaled")
test_format = os.getenv("FLYPIN_CAST_FORMAT")
assert test_format in (None,"RGBx","RGBA","BGRA","RGB","BGR","BGRx")
fallback = os.getenv("FLYPIN_CAST_FALLBACK")=="1"
failures={"CreateSession":"无法创建共享会话", "SelectSources":"无法选择共享来源", "Start":"无法启动共享"}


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
        if fallback and calls.count(method)==1:
            # First descriptor closed before the stream could start.
            closed,peer=socket.socketpair()
            peer.close()
            with closed:
                fds=Gio.UnixFDList.new()
                index=fds.append(closed.fileno())
                reply.return_value_with_unix_fd_list(V("(h)",(index,)),fds)
            return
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
    if mode==method and mode in failures:
        status=2
        result={}
    elif method=="Start":
        if mode=="timeout":
            conn.register_object(handle,node.interfaces[2],receive)
            reply.return_value(V("(o)",(handle,)))
            return
        if mode=="decline":
            status=1
        else:
            props={"source_type":V("u",1 if mode in ("monitor","screen","scaled") else 2)}
            if mode=="untyped":
                props={}
            elif mode=="scaled":
                props.update(position=V("(ii)",(0,0)),size=V("(ii)",(1280,800)))
            elif mode=="record":
                # A window stream must never be treated as an absolute monitor.
                props.update(position=V("(ii)",(-1280,0)),size=V("(ii)",(1280,800)))
            elif mode=="screen" and os.getenv("FLYPIN_CAST_SWAY"):
                props.update(position=V("(ii)",(-960,0)),size=V("(ii)",(960,600)))
            elif mode=="screen":
                props.update(position=V("s","invalid"),size=V("(ii)",(0,-1)))
            if mode=="serial":
                props["pipewire-serial"]=V("t",source["info"]["props"]["object.serial"])
            result["streams"]=V("a(ua{sv})",[(source["id"],props)]*(2 if mode=="multiple" else 1))
    conn.emit_signal(sender,handle,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(status,result)))
    reply.return_value(V("(o)",(handle,)))


def check_video(movie,mode,audio):
    tracks=json.loads(sp.check_output(["ffprobe","-v","error","-show_entries",
        "stream=codec_type,width,height,sample_rate,channels","-of","json",movie],timeout=8))["streams"]
    size=(320,200) if mode in ("screen","untyped") else (192,110)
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
        check_audio(movie,audio,colors,mode in service_tests)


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
    live_modes=["live","liveend","liveclose","livehide","livecancel"]
    modes = ["scroll","revoke","follow","serial","monitor","multiple","decline","timeout",*failures]
    if os.getenv("FLYPIN_CAST_RECORD") == "1":
        modes.extend(["resize","record","interrupt"])
    if audio_tests:
        modes.extend(audio_tests)
    if os.getenv("FLYPIN_CAST_SCREEN")=="1":
        modes.extend(screens)
    if os.getenv("FLYPIN_CAST_LIVE")=="1":
        modes.extend(live_modes)
    if service_tests:
        modes=list(service_tests)
    if fallback or test_format:
        assert (exe.parent/"env/bin/libflypin-portal.so").is_file()
        modes=["screen"]
    sway_image=os.getenv("FLYPIN_CAST_SWAY")
    sway_scroll=os.getenv("FLYPIN_CAST_SWAY_SCROLL")=="1"
    assert not sway_scroll or sway_image
    if sway_image:
        assert not fallback and not test_format
        modes=["scroll"] if sway_scroll else ["screen"]
    # Target individual regressions without repeating unrelated portal cases.
    if "FLYPIN_CAST_ONLY" in os.environ:
        requested = [name.strip() for name in os.environ["FLYPIN_CAST_ONLY"].split(",")]
        if len(set(requested)) != len(requested) or not set(requested).issubset(modes):
            raise ValueError(f"Expected unique enabled cast modes from {modes}, got {requested}")
        modes = [mode for mode in modes if mode in requested]
    for mode in modes:
        calls.clear()
        target=root/mode
        audio=audio_tests.get(mode,0)
        resize=mode in ("resize","resizemix")
        interrupted=resize or mode in ("interrupt","lostmix")
        recording=bool(audio) or mode=="record" or mode in screens or interrupted
        ui=recording or mode in ("scroll","revoke","follow") or mode in live_modes
        cmd=[exe,"--probe-window-cast"]
        if ui:
            flags=["WAYLAND_DISPLAY=private-test"]
            action=mode
            if audio:
                flags.extend(["FLYPIN_XVFB_TEST=1","FLYPIN_XVFB_CAMERA=1",f"FLYPIN_CAST_TONES={audio}"])
                action="resize" if resize else "interrupt" if interrupted else "record"
                if mode in service_tests:
                    flags.append("FLYPIN_CAST_SERVICE=1")
                if mode=="route":
                    # Fail only the recorder's routing queries. Keep audio flowing
                    # and leave all other clients on the isolated server untouched.
                    tools=root/"route-tools"
                    tools.mkdir()
                    probe=tools/"pactl"
                    probe.write_text("""#!/bin/sh
if [ "$1" = get-default-sink ]; then
    echo probe >> "$ROUTE_LOG"
    case "$(wc -l < "$ROUTE_LOG")" in
        2|3|4) exit 1 ;;
    esac
fi
exec "$REAL_PACTL" "$@"
""")
                    probe.chmod(0o700)
                    flags.extend(["FLYPIN_CAST_ROUTE=1",f"PATH={tools}:{os.environ['PATH']}",f"ROUTE_LOG={tools}/queries",
                                  "REAL_PACTL="+shutil.which("pactl")])
            cmd=["xvfb-run","-a","env",*flags,exe,"--cast-"+action+"-smoke",root/"original.png",target]
        if mode in screens:
            cmd=["xvfb-run","-a","-s","-screen 0 1280x800x24 -nolisten tcp",sys.executable,"-Bu",
                 Path(__file__).with_name("verify_cast_screen.py"),exe,target]
        if sway_image:
            address=os.environ["DBUS_SESSION_BUS_ADDRESS"]
            assert address.startswith("unix:path=/tmp/dbus-")
            sock=Path(address.split(",",1)[0].split("=",1)[1])
            assert sock.is_socket()
            if not sway_scroll: target.mkdir()
            cmd=["docker","run","--pull=never","--rm","--init","--network","none","--shm-size","512m",
                 "-v",f"{sock}:/session:ro","-v",f"{root}:/cast",
                 "-v",f"{exe.parent}:/app:ro","-v",f"{Path(__file__).resolve().parent}:/test:ro",
                 "-e","FLYPIN_SWAY_MODE=native","-e","FLYPIN_SWAY_RECORD="+("scroll" if sway_scroll else "fixture"),
                 sway_image,"python3","-Bu","/test/verify_wlr_question.py","/app"]
        with sp.Popen(cmd,stdout=sp.PIPE,stderr=sp.STDOUT if mode in failures else None,text=True) as child:
            loop=GLib.MainLoop()
            def poll():
                if child.poll() is not None:
                    loop.quit()
                    return False
                for name in ("offline","online","silent","restore") if mode in service_tests else ():
                    if (target/name).exists() and not (target/(name+".done")).exists():
                        try:
                            if name in ("offline","silent"):
                                pulse_process.terminate()
                                assert pulse_process.wait(5) is not None
                                assert not (root/"pulse/native").exists()
                            else:
                                start_audio()
                            print(mode,name,flush=True)
                            (target/(name+".done")).touch()
                        except Exception:
                            import traceback
                            traceback.print_exc()
                            child.terminate()
                            loop.quit()
                            return False
                if (target/"stop").exists():
                    (target/"stop").unlink()
                    bus.emit_signal(client,session,"org.freedesktop.portal.Session","Closed",V("(a{sv})",({},)))
                return True
            GLib.timeout_add(60,poll)
            loop.run()
            out=child.stdout.read()
            if mode in screens or sway_scroll: print(out)
            if (target/"failure.txt").exists():
                print((target/"failure.txt").read_text())
            expected=["CreateSession","SelectSources","Start"]
            if mode in failures:
                expected=expected[:expected.index(mode)+1]
                if mode!="CreateSession":
                    expected.append("SessionClose")
                assert child.returncode==1 and failures[mode] in out,(mode,out)
                assert calls==expected,calls
                print("PASS",mode,calls,failures[mode])
                continue
            if mode=="timeout":
                expected.append("RequestClose")
            if ui or mode=="serial":
                expected.append("OpenPipeWireRemote")
                if fallback:
                    expected.append("OpenPipeWireRemote")
            assert calls==(expected+["SessionClose"])*(2 if resize or mode in service_tests else 1),calls
            assert child.returncode==int(mode in ("multiple","monitor")), (mode,child.returncode,out)
            if mode=="route":
                assert len((tools/"queries").read_text().splitlines())>=7
            if recording:
                movies=list(target.glob("*.mp4"))
                if interrupted:
                    movie,=movies
                    assert movie.name.startswith("FlyPin_恢复_")
                    assert len(list(target.glob(".FlyPin-*/clip-*.mkv")))==(2 if resize else 1)
                    assert len(list(target.glob(".FlyPin-*/*.part.mkv")))==(0 if resize else 1)
                else:
                    movie,=movies
                    assert not list(target.glob(".FlyPin-*"))
                if mode in service_tests:
                    retry,=(target/"retry").glob("*.mp4")
                    check_video(retry,mode,0)
                    assert not list((target/"retry").glob(".FlyPin-*"))
                outputs=[movie]
                if resize:
                    retry,=(target/"retry").glob("*.mp4")
                    assert not list((target/"retry").glob(".FlyPin-*"))
                    outputs.append(retry)
                for output in outputs:
                    check_video(output,mode,audio)
            elif mode=="follow":
                files = sorted((target/"env/data/history").glob("*.flypin"))
                assert len(files)==2
                for index,path in enumerate(files):
                    with ZipFile(path) as archive:
                        assert ("retake.png" in archive.namelist()) == bool(index)
                        for name, color in [("baseline.png","lime"),("retake.png","blue")][:index+1]:
                            expected_image=Image.new("RGB",(320,200),"red")
                            expected_image.paste(color,(32,20,224,130))
                            with Image.open(io.BytesIO(archive.read(name))) as saved:
                                assert saved.size==expected_image.size
                                assert saved.convert("RGB").tobytes()==expected_image.tobytes()
                print("PASS portal follow, fresh retake, revocation with viewer open")
            elif mode=="livecancel":
                assert not (target/"next").exists() and not (target/"frozen.png").exists()
            elif mode in live_modes:
                assert (target/"next").exists()
                if mode=="liveclose":
                    assert not (target/"frozen.png").exists()
                else:
                    with Image.open(target/"frozen.png") as saved:
                        assert saved.size==(192,110)
                        assert saved.convert("RGBA").getextrema()==((0,0),(0,0),(255,255),(255,255))
            elif ui:
                with Image.open(target/"scroll.png") as saved:
                    wanted=reference if mode=="scroll" else original
                    assert saved.size==wanted.size,saved.size
                    assert not ImageChops.difference(saved.convert("RGB"),wanted).getbbox()
                    assert saved.convert("RGBA").getchannel("A").getextrema()==(255,255)
                history = target/"env/data/history"
                if mode == "scroll":
                    archive, = history.glob("*--自动截图.flypin")
                    with ZipFile(archive) as z:
                        assert set(z.namelist()) == {"review.xml","baseline.png"}
                        with Image.open(io.BytesIO(z.read("baseline.png"))) as baseline:
                            assert baseline.size == reference.size
                            assert baseline.convert("RGB").tobytes() == reference.tobytes()
                    print("PASS complete 320x440 scroll archive")
                else:
                    assert mode == "revoke" and not history.exists()
                    print("PASS no archive after revocation")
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
            if current=="scroll" and os.getenv("FLYPIN_CAST_SWAY_SCROLL")=="1" and not (root/"dragged").exists():
                i=0
            if current in screens:
                path=root/(current+".bgrx")
                if not path.exists():
                    time.sleep(.05)
                    continue
                pipe.write(path.read_bytes())
            elif current in ("live","liveend","liveclose","livehide","livecancel","follow"):
                frame=Image.new("RGB",(320,200),"red")
                color="blue" if (root/current/"next").exists() else "lime"
                frame.paste(color,(32,20,224,130))
                pipe.write(frame.tobytes("raw","BGRX"))
            elif current in ("record","interrupt","resize") or current in audio_tests:
                target=root/current
                if (current in ("resize","resizemix") or current in service_tests) and (target/"retry").is_dir():
                    target=target/"retry"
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


audio_tests={"monitoronly":1,"miconly":2,"mixed":3,"lostmix":3,"resizemix":3,"route":3} if os.getenv("FLYPIN_CAST_AUDIO")=="1" else {}


service_tests={"servermonitor":1,"servermic":2,"servermix":3} if os.getenv("FLYPIN_CAST_SERVICE")=="1" else {}
audio_tests.update(service_tests)


def start_audio():
    global pulse_process
    import math
    from array import array
    os.environ.pop("PULSE_SOURCE",None)
    os.environ.pop("PULSE_SINK",None)
    os.environ["PULSE_SERVER"]="unix:"+str(root/"pulse/native")
    pulse_process=sp.Popen(["pipewire-pulse"])
    tasks.append(pulse_process)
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


def check_audio(movie,audio,colors,restarted):
    from array import array
    import math
    pcm=array("h",sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,"-vn","-ac","1",
                                    "-ar","48000","-f","s16le","-"],timeout=15))
    assert abs(len(pcm)-4000*len(colors))<=1024,(len(pcm),len(colors))
    cut=colors.index(2)*4000
    if restarted:
        gap=pcm[2*48000:3*48000]
        assert len(gap)==48000 and max(map(abs,gap))<100
        # Measure while the mic is still enabled, before the deliberate mute.
        at=cut-(48000 if audio==1 else 96000)
        block=pcm[at-4800:at+4800]
        for hz,present in ((800,audio!=2),(1200,audio!=1)):
            level=2*math.hypot(*(sum(x*f(2*math.pi*hz*n/48000) for n,x in enumerate(block))
                                 for f in (math.sin,math.cos)))/len(block)
            assert (level>2500 if present else level<100),(hz,level)
        print("PASS silent gap and live reconnect before pause",audio)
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
        "width=320","height=200","framerate=10/1","!",
        *(["videoconvert","!",f"video/x-raw,format={test_format}","!"] if test_format else []),
        "pipewiresink","mode=provide",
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

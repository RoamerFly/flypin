"""Regular recording on a real secondary GNOME grant with two private Pulse inputs."""
import array
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import subprocess as sp

import numpy as np
from wayland_audio_reconnect import bands, levels
from wayland_ink_input import locate


def ctl(*args):
    assert os.environ["PULSE_SERVER"]=="unix:"+str(Path.home()/"pulse/native")
    return sp.check_output(["pactl",*args],text=True,timeout=4).strip()


def routes():
    return [s["source"] for s in json.loads(ctl("-f","json","list","source-outputs"))
            if s["properties"].get("media.name","").startswith("flypin-")]


def microphone(launch,wait):
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-weston-") and Path.cwd()==home/"FlyPin"
    socket=home/"pulse/native"
    assert not socket.exists() and "PULSE_SERVER" not in os.environ
    os.environ["PULSE_SERVER"]="unix:"+str(socket)
    pulse=launch("pulse",["pulseaudio","-n","--daemonize=no","--exit-idle-time=-1","--use-pid-file=no",
        "-L","module-null-sink sink_name=tone800 rate=48000",
        "-L","module-null-sink sink_name=tone1200 rate=48000",
        "-L","module-native-protocol-unix socket="+str(socket)])
    wait(socket.is_socket,"private Pulse")
    assert pulse.poll() is None and socket.resolve()==socket
    players=[]
    for hz,source,label in [(800,"flypin_default","FlyPin-M800"),(1200,"flypin_selected","FlyPin-Z1200")]:
        module=ctl("load-module","module-remap-source",f"master=tone{hz}.monitor","source_name="+source,
                   "source_properties=device.description="+label)
        assert module.isdecimal()
        wave=array.array("h",(round(8400*math.sin(math.tau*hz*n/48000)) for n in range(48000//hz)))
        raw=home/f"{hz}.raw"
        raw.write_bytes(wave.tobytes()*hz*90)
        players.append(launch(str(hz),["pacat","--playback","--raw","--format=s16le","--channels=1",
            "--rate=48000","--latency-msec=70",f"--device=tone{hz}",raw]))
    ctl("set-default-source","flypin_default")
    selected,=[s["index"] for s in json.loads(ctl("-f","json","list","sources")) if s["name"]=="flypin_selected"]

    def unplug():
        assert all(p.poll() is None for p in players) and not routes()
        ctl("unload-module",module)
        assert ctl("get-default-source")=="flypin_default"
        assert not any(s["name"]=="flypin_selected" for s in json.loads(ctl("-f","json","list","sources")))
    return selected,unplug


def media(file,count):
    from gnome_ink_live import reference
    def decode(*args):
        return sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",file,*args,"pipe:1"],timeout=12)
    samples=array.array("h",decode("-map","0:a:0","-ac","1","-ar","48000","-f","s16le"))
    assert abs(len(samples)-4000*count)<(1 if file.suffix==".mkv" else 2400),(count,len(samples))
    default=max(bands(samples,800))
    peak=levels(samples,count)[1]
    assert default<300 and peak[0]>=1000,(file,default,peak)
    video=decode("-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo")
    frames=np.frombuffer(video,np.uint8).reshape(-1,166,420,3)[:,:165]
    assert len(frames)==count
    error=int(np.abs(frames.astype(np.int16)-reference(0)).max())
    assert error<=20,(file,error)
    return f"{file.suffix} RGB error={error}, 1200Hz={peak}, 800Hz max={default}"


def retry(out,app,events,snap,wait,settle,mic,links,move,click,cx,cy):
    selected,unplug=mic
    movie=Path.home()/"monitor.mp4"
    Path("choose-mic").touch()
    wait(Path("mic-ready").exists,"two inputs, non-default selected")
    snap("selected-microphone")
    click(cx+143,cy)
    move(1380,830)
    wait(lambda:routes()==[selected],"capture from selected input",18)
    wait(lambda:any(Path("env/temp").glob(".FlyPin-*/pending-*.part.mkv")),"first segment")
    settle(1.8)
    assert routes()==[selected] and links()==1
    Path("pause-1").touch()

    def controls(name):
        path=Path("ink-"+name+".txt")
        wait(lambda:path.exists() and path.stat().st_size>0,name+" toolbar",15)
        shutil.copy2(path,out/path.name)
        px,py,sx,sy,mappings,opacity=map(int,path.read_text().split())
        move(1380,830)
        settle(.28)
        x,y=locate(out,name,name,snap,settle)
        windows=json.loads((Path.home()/"focus.json").read_text())["windows"]
        assert [app.pid,x,y,446,192,"FlyPin · 录屏"] in windows,windows
        assert 1600<=x<=2434 and 0<=y<=528 and (x>=2340 or y>=345),(x,y)
        if name=="offline":
            assert mappings==1 and opacity==0,(mappings,opacity)
        return (x+px,y+py),(x+sx,y+sy),(x,y)

    resume,_,first=controls("paused")
    session,=Path("env/temp").glob(".FlyPin-*")
    clip,=session.glob("*.mkv")
    count=int(re.fullmatch(r"clip-000000-(\d{10})\.mkv",clip.name)[1])
    assert count>=14
    original=shutil.copy2(clip,out/clip.name)
    digest=hashlib.sha256(clip.read_bytes()).digest()
    stamp=clip.stat().st_mtime_ns
    unplug()
    before=events().count("member=PlaceControl\n")
    assert before>0
    click(*resume)
    _,stop,second=controls("offline")
    calls=events().split("member=PlaceControl\n")[before+1:]
    assert calls and links()==1 and not routes()
    for call in calls:
        values=list(map(int,re.findall(r"\bint32 (-?\d+)",call.split("method call")[0])))
        assert values==[1600,0,1280,720,1920,180,420,165],values
    click(*stop)
    wait(Path("editor-ready").exists,"actual editing window",12)
    snap("editor")
    assert list(session.glob("*.mkv"))==[clip] and not movie.exists() and not routes()
    assert clip.stat().st_mtime_ns==stamp and hashlib.sha256(clip.read_bytes()).digest()==digest
    Path("export-now").touch()
    wait(lambda:app.poll()!=None,"stop and export without the selected microphone",24)
    assert app.returncode==0 and movie.exists() and not session.exists() and links()==0
    assert events().count("interface=org.freedesktop.portal.Session; member=Close\n")==1
    assert re.findall(r"interface=org\.freedesktop\.portal\.ScreenCast; member=(\w+)",events())==[
        "CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    report=media(original,count)+" / "+media(shutil.copy2(movie,out/movie.name),count)
    print(f"::notice title=GNOME F09-15 secondary retry::manual pause at {first}, selected virtual microphone "
          f"removed, Continue refused, controls remapped transparent at {second}, {len(calls)} new PlaceControl, "
          f"stop and edit, exported {count} frames, sealed bytes and mtime unchanged. {report}")

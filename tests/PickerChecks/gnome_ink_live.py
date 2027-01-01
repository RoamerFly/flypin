"""Real GTK secondary output and GNOME ScreenCast, no simulated grant or video source."""
from pathlib import Path
import re
import shutil
import subprocess as sp

import numpy as np
from PIL import Image
from gi.repository import GdkPixbuf,GLib
import wayland_gnome_input as seat
from wayland_record_input import options,pipewire_snapshot
from wayland_ink_input import locate
from wayland_monitor_ink import Overlay


def page(phase):
    # A constant chroma with unequal, luma-only landmarks. Their placement
    # is measured against the authorized image, not the controller window.
    image=Image.new("RGB",(1280,720),(40,45,55))
    base=((0,196,0),(196,0,196),(0,0,196))[phase]
    image.paste(base,(300,162,764,364))
    for x,y,w,h,step in [(16,16,64,24,56),(336,120,48,32,40),(208,32,32,16,48)]:
        color=tuple(c+step for c in base)
        image.paste(color,(320+x,180+y,320+x+w,180+y+h))
    return image


def paint(view,phase):
    image=page(phase)
    view.set_from_pixbuf(GdkPixbuf.Pixbuf.new_from_bytes(GLib.Bytes.new(image.tobytes()),
                         GdkPixbuf.Colorspace.RGB,False,8,1280,720,3840))


def reference(phase):
    return np.asarray(page(phase).crop((320,180,740,345))).astype(np.int16)


def verify_screen(image,phase):
    actual=np.asarray(image.crop((1920,180,2340,345)))
    assert np.array_equal(actual,reference(phase)),("GTK secondary pixels",phase)


def check_frames(out,movie,cut):
    shutil.copy2(movie,out/movie.name)
    raw=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",movie,"-an",
                         "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    frames=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
    assert cut>=6 and len(frames)>=cut+6,(cut,len(frames))
    for i in (0,cut-1,cut,len(frames)-1):
        Image.fromarray(frames[i]).save(out/f"frame-{i}.png")
    before,after=frames[:cut].astype(np.int16),frames[cut:].astype(np.int16)
    clean=np.ones((165,420),bool)
    clean[62:103,72:352]=False
    e0=np.abs(before-reference(0)).max(axis=(1,2,3))
    e1=np.abs(after[:,clean]-reference(2)[clean]).max(axis=(1,2))
    distance=np.abs(after-[216,74,47]).max(axis=3)
    red=(after[:,:,:,0]>140)&(after[:,:,:,2]<132)&(after[:,:,:,1]<140)
    head=red[:,69:96,316:322].sum(axis=1).max(axis=1)
    shaft=red[:,69:96,145].sum(axis=1)
    print(f"::notice title=GNOME recorded pixels::cut={cut} total={len(frames)} "
          f"green={e0.tolist()} blue={e1.tolist()} shaft={shaft.tolist()} head={head.tolist()}")
    assert e0.max()<=20 and e1.max()<=20,"shifted crop, leaked overlay or stale paused frame"
    assert distance[:,82,100:308].max()<58 and np.all((shaft>=6)&(shaft<=10)&(head>=shaft+2))
    assert not np.any((after[:,:,:,0]>145)&(after[:,:,:,2]>145)&(after[:,:,:,1]<64)),"paused magenta"
    return len(after)


def run(out,app,window,view,events,snap,wait,settle,mic=None):
    def observed():
        path=Path("wayland-input.txt")
        return path.read_text().splitlines() if path.exists() else []
    def move(x,y):
        seat.drive("mousemove",x,y)
    def click(x,y):
        seat.drive("mousemove",x,y,"sleep",.15,"click",1)
        settle(.2)
    cx,cy,_=options(out,observed,snap,wait,settle)
    stream=re.search(r'string "streams"\s+variant\s+array\s*\[\s*struct\s*\{\s*uint32 (\d+)',events())
    assert stream and "interface=org.freedesktop.impl.portal.ScreenCast; member=Start" in events()
    node=int(stream[1])
    def links():
        return sum(p["type"]=="PipeWire:Interface:Link" and int(p["info"]["output-node-id"])==node
                   for p in pipewire_snapshot())
    wait(lambda:links()==1,"live PipeWire monitor link")
    if mic is not None:
        from gnome_secondary_mic import retry
        retry(out,app,events,snap,wait,settle,mic,links,move,click,cx,cy)
        return
    overlay=Overlay(out,window,move,seat.drive,click,wait,settle,snap,observed)
    movie=Path.home()/"monitor.mp4"
    click(cx,cy-52)
    click(cx+143,cy)
    for n in (1,2):
        move(1380,830)
        wait(lambda:any(s.startswith(f"monitor hidden {n} ") for s in observed()),"live capture",19)
        settle(1.55)
        overlay.hidden()
        verify_screen(snap(f"recording-{n}"),0 if n==1 else 2)
        assert links()==1 and not movie.exists()
        Path(f"pause-{n}").touch()
        wait(lambda:any(s.startswith((f"monitor paused {n} ","monitor error ")) for s in observed()),"pause",12)
        assert not any(s.startswith("monitor error ") for s in observed()),observed()[-5:]
        left,top=locate(out,"bar",f"paused-{n}",snap,settle)
        overlay.toolbar(n,(left,top))
        if n==1:
            paint(view,1)
            settle(.55)
            verify_screen(snap("paused-magenta"),1)
            left,top=overlay.draw()
            paint(view,2)
            move(1380,830)
            settle(.6)
            overlay.visible_arrow("paused-blue")
        button="pause" if n==1 else "save"
        logs=[s.split()[3:5] for s in observed() if s.startswith("monitor action "+button+" ")]
        assert len(logs)==n,logs
        click(left+int(logs[-1][0]),top+int(logs[-1][1]))
    wait(lambda:app.poll()!=None,"close real recording",24)
    assert app.returncode==0 and movie.exists() and links()==0
    assert events().count("interface=org.freedesktop.portal.Session; member=Close\n")==1
    assert re.findall(r"interface=org\.freedesktop\.portal\.ScreenCast; member=(\w+)",events())==[
        "CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert re.findall(r"member=Response\s+uint32 (\d+)",events())==["0","0","0"]
    calls=events().split("member=PlaceMonitor\n")[1:]
    assert calls
    for call in calls:
        values=list(map(int,re.findall(r"\bint32 (-?\d+)",call.split("method call")[0])))
        assert values==[1600,0,1280,720,1920,180,420,165],values
    count=check_frames(out,movie,overlay.cut)
    print(f"::notice title=GNOME F09-12/13 live::real system chooser and GTK secondary, PipeWire 1/0, "
          f"{overlay.cut} unmarked green + {count} blue with timed arrow, local crop 320,180 420x165, "
          "test crop, pause command and output path")

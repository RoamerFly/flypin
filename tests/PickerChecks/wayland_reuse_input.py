"""Workbench recording against a new, private, independent PipeWire grant.

Use the GTK pixels from this test's own F1 screenshot. Moving a pattern is
not an OS window identity check. No source is trusted without confirmation.
"""
from pathlib import Path
import shutil
import subprocess as sp
import threading

import numpy as np
from PIL import Image

from wayland_ink_input import locate,save_portal
from wayland_record_input import stream,bind_cast,options


OLD = (250,170,1090,500)
MOVED = (430,370,1270,700)
NEW = (268,184,1068,484)


class Source:
    def __init__(self,picture):
        self.size = picture.size
        self.update(picture)

    def update(self,picture):
        assert picture.size==self.size
        self.frame = picture.tobytes("raw","BGRX")
        self.sent = 0

    def feed(self,stack,pipe):
        self.stop = stop = threading.Event()
        def pump():
            try:
                while not stop.is_set():
                    current = self.frame
                    pipe.write(current)
                    pipe.flush()
                    if self.frame is current:
                        self.sent += 1
                    stop.wait(.08)
            except BrokenPipeError:
                pass
        threading.Thread(target=pump,daemon=True).start()
        stack.callback(stop.set)


def decode(out,movie,target):
    raw = sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",shutil.copy2(movie,out/movie.name),
                           "-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    frames = np.frombuffer(raw,np.uint8).reshape(-1,target.height,target.width,3)
    assert len(frames)>=8,len(frames)
    expected = np.asarray(target).astype(np.int16)
    Image.fromarray(frames[0]).save(out/"first-frame.png")
    worst = max(float(np.abs(frame-expected).mean()) for frame in frames)
    assert worst<6,("wrong crop",worst)
    probes = [(8,8),(117,127),(390,75),(675,272),(target.width-9,target.height-9)]
    for x,y in probes:
        delta = np.abs(frames[:,y,x]-expected[y,x]).max()
        assert delta<20,("wrong pixel",x,y,delta,frames[0,y,x],expected[y,x])
    return f"{target.width}x{target.height}, {len(frames)} decoded MP4 frames, worst mean RGB error {worst:.2f}"


def test(name,out,bus,root,cast,requested,stack,check,move,xd,key,click,wait,settle,snap,observed):
    with Image.open(out/"source-1.png") as image:
        old = image.convert("RGB")
    picture = old.copy()
    chosen = OLD
    if name in ("record-moved","record-gone"):
        picture = Image.new("RGB",old.size,"#912333")
        if name=="record-moved":
            picture.paste(old.crop(OLD),MOVED[:2])
            chosen = MOVED
    elif name=="record-size":
        picture = picture.resize((800,500))
    elif name=="record-redraw":
        chosen = NEW
    source = Source(picture)
    picture.save(out/"stream.png")
    edit, = [s for s in observed() if s.startswith("edit-button ")]
    click(*map(int,edit.split()[1:]))
    wait(lambda:any(s.startswith("workbench ") for s in observed()),"workbench after physical Edit")
    node = stream(stack,out,wait,settle,source)
    bind_cast(bus,root,cast,node)
    movie = Path.home()/"reuse.mp4"
    chooser = save_portal(bus,root,movie)
    for part in ("media","menu"):
        move(30,70)
        wait(lambda:any(s.startswith("workbench "+part+" ") for s in observed()),"workbench "+part)
        item, = [s for s in observed() if s.startswith("workbench "+part+" ")]
        x,y = map(int,item.split()[2:])
        left,top = locate(out,part,part,snap,settle)
        click(left+x,top+y)
    wait(lambda:any(s.startswith("grant initial") for s in observed()),"new Stream grant for existing image",15)
    expected = ["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert cast==expected and requested==[True] and "options opened" not in observed(),(cast,requested)
    move(1380,830)
    settle(.5)
    snap("new-source")
    initial = name in ("record-reuse","record-stale","record-redraw","record-dry","record-still")
    dimensions = f"{picture.width}x{picture.height}"
    state = "250,170,840,330 custom=True toolbar=False" if initial else "empty reselect=True"
    assert f"grant initial {dimensions} {state}" in observed(),observed()[-5:]
    redraw = name in ("record-redraw","record-still")
    if redraw:
        key("r")
    if not initial or redraw:
        key("Return")
        settle(.4)
        assert f"grant Return {dimensions} empty reselect=True" in observed(),observed()[-7:]
        assert "options opened" not in observed() and cast==expected and observed().count("closed")==1
        check(workbench=True)
        if name in ("record-gone","record-size"):
            key("Escape")
            wait(lambda:"Close" in cast and "workbench restored selection=True" in observed(),"cancel to same document")
            assert cast==expected+["Close"] and "options opened" not in observed() and not chooser
            check(workbench=True)
            return f"F09-04 {dimensions}, no preselection, Enter blocked, Esc restored image, no worker or movie"
        x,y,u,v = chosen
        move(x,y)
        settle(.12)
        xd("mousedown",1)
        try:
            settle(.15)
            move((x+u)//2,(y+v)//2)
            settle(.15)
            move(u,v)
            settle(.15)
        finally:
            xd("mouseup",1)
        settle(.35)
        snap("redrawn")
        assert "options opened" not in observed()
    key("Return")
    x,y,u,v = chosen
    assert f"grant Return {dimensions} {x},{y},{u-x},{v-y} custom=True toolbar=False" in observed(),observed()[-9:]
    cx,cy,_ = options(out,observed,snap,wait,settle)
    if name in ("record-dry","record-still"):
        source.stop.set()
        settle(.7)
        sent = source.sent
        settle(.45)
        assert source.sent==sent and sent>4
    if name in ("record-stale","record-redraw"):
        picture = Image.new("RGB",old.size,"#1c66c8")
        picture.paste("#ef662d",(314,225,451,396))
        picture.paste("#5eae2d",(818,294,995,477))
        picture.save(out/"changed.png")
        source.update(picture)
        wait(lambda:source.sent>=6,"changed stream visible before Start")
    check(workbench=True)
    click(cx,cy-52)
    click(cx+143,cy)
    wait(lambda:chooser,"private MP4 chooser")
    assert chooser==["SaveFile"],chooser
    if name in ("record-stale","record-dry"):
        wait(lambda:"Close" in cast and "workbench restored selection=True" in observed(),"stale selection cancelled")
        wait(lambda:"workbench redraw advised" in observed(),"manual redraw guidance")
        assert cast==expected+["Close"] and "ink bar ready" not in observed() and not movie.exists()
        if name=="record-dry":
            opened = check(workbench=True,allow_staging=True)
            return f"F09-04 no fresh frames, redraw advised, idle executable opens={opened}, no clip or movie"
        check(workbench=True)
        return "F09-04 source changed during options, worker blocked, same document and redraw guidance, no movie"
    wait(lambda:"ink bar ready" in observed(),"recording toolbar",21)
    assert source.sent>4 and cast==expected
    move(30,70)
    settle(1.2)
    left,top = locate(out,"bar","recording",snap,settle)
    save, = [s for s in observed() if s.startswith("ink button save ")]
    sx,sy = map(int,save.split()[3:5])
    click(left+sx,top+sy)
    wait(lambda:movie.exists() and "Close" in cast,"MP4 and release",25)
    assert cast==expected+["Close"] and requested==[True]
    result = decode(out,movie,picture.crop(chosen))
    return f"F09-04 private ScreenCast, suggested={initial}, redraw={redraw}, confirmed={chosen}, {result}"

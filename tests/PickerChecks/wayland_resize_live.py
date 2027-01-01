"""F09-15. One grant, one PipeWire source, three live format changes."""
import os
from pathlib import Path
import re
import shutil
import subprocess as sp

import numpy as np

from wayland_ink_input import locate,save_portal
from wayland_record_input import active_links,pipewire_snapshot
from wayland_record_revoked import timestamps


def check_resize(node,out,bus,root,cast,cx,cy,move,click,wait,settle,snap,observed):
    assert Path.cwd()==Path.home()/"FlyPin" and os.getenv("FLYPIN_WAYLAND_RESIZE_LIVE")=="1"
    assert Path("env/bin/libflypin-portal.so").is_file() and cast.count("OpenPipeWireRemote")==1
    movie=Path.home()/"改尺寸续录.mp4"
    chooser=save_portal(bus,root,movie,quick=False)
    log=out/"flypin-resize-source.log"

    def serial():
        src,=[n for n in pipewire_snapshot() if n["id"]==node and n["type"]=="PipeWire:Interface:Node"]
        return src["info"]["props"]["object.serial"]

    identity=serial()

    def lines(prefix):
        history=observed()
        assert not any(s.startswith("revoked error") for s in history),history[-8:]
        return [s for s in history if s.startswith("revoked "+prefix)]

    def mode(index):
        tmp=out/"mode.tmp"
        tmp.write_text(str(index))
        tmp.replace(out/"source-mode")
        try:
            wait(lambda:log.read_text().count(f"mode={index} frame=")>=4,f"renegotiated {index}",7)
        finally:
            print(f"::notice title=F09-15 PipeWire mode {index}::"+' / '.join(log.read_text().splitlines()[-4:]))
        assert serial()==identity and active_links(node)==1 and cast[-1]=="OpenPipeWireRemote",cast

    def press(bar,key):
        fields,=lines("button "+key+" ")
        _,_,_,x,y,flag=fields.split()
        assert flag=="enabled=True"
        count=len(lines("clicked "+key))
        click(bar[0]+int(x),bar[1]+int(y))
        wait(lambda:len(lines("clicked "+key))==count+1,"click "+key)
        move(1430,840)

    def pause(index):
        wait(lambda:len(lines("resize paused 共享尺寸已改变 · 已暂停"))==index,"automatic resize pause")
        move(1430,840)
        settle(.4)
        assert not chooser and not movie.exists() and len(lines("running "))==index
        return locate(out,"resized",f"paused-{index}",snap,settle)

    def sealed(part):
        path,=session.glob(f"clip-{part:06d}-*.mkv")
        count=int(re.fullmatch(r"clip-[0-9]{6}-([0-9]{10})\.mkv",path.name).group(1))
        assert count>=8,count
        timestamps(path,count)
        return path,count

    click(cx+143,cy)
    move(1380,830)
    wait(lambda:len(lines("running "))==1,"hidden recording on native PipeWire",20)
    settle(1.65)
    session,=Path("env/temp").glob(".FlyPin-*")
    mode(1)
    bar=pause(1)
    first,n=sealed(0)
    original=first.read_bytes()
    stamp=first.stat().st_mtime_ns
    press(bar,"resume")
    settle(1.4)
    locate(out,"resized","wrong-size-retry",snap,settle)
    assert len(lines("running "))==1 and list(session.glob("*.mkv"))==[first]
    mode(2)
    settle(.7)
    bar=locate(out,"resized","waiting-for-resume",snap,settle)
    assert len(lines("running "))==1 and list(session.glob("*.mkv"))==[first]
    press(bar,"resume")
    wait(lambda:len(lines("running "))==2,"manual resume with original dimensions",12)
    settle(1.7)
    mode(3)
    bar=pause(2)
    _,m=sealed(1)
    assert first.read_bytes()==original and first.stat().st_mtime_ns==stamp
    press(bar,"stop")
    wait(lambda:lines("editor ready"),"stop into real editor",18)
    editor=locate(out,"editor","resize-editor",snap,settle)
    press(editor,"export")
    wait(lambda:lines("editor closed") and movie.exists() and "Close" in cast and not session.exists(),
         "export and release",22)
    assert chooser==["SaveFile"] and active_links(node)==0 and serial()==identity
    shutil.copy2(movie,out/movie.name)
    timestamps(movie,n+m)
    raw=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",movie,"-an",
                         "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=16)
    rgb=np.frombuffer(raw,np.uint8).reshape(n+m,166,420,3)[:,:165].astype(np.int16)
    peak=max(np.abs(rgb[:n]-[0,255,0]).max(),np.abs(rgb[n:]-[0,0,255]).max())
    assert peak<=12,(n,m,peak)
    return (f"F09-15 native PipeWire serial {identity}, private Weston monitor 800x500 -> 704x500 "
            f"retry refused -> 800x500 manually resumed -> 800x416 stop to editor. Original MKV bytes+mtime "
            f"unchanged. {n}+{m} green/blue frames 12fps, RGB peak {peak}, zero magenta, links 1/0.")

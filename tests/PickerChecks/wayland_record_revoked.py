"""F09-15: revoke only the Weston test seat's generated monitor grant."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp

import numpy as np
from PIL import Image

from wayland_ink_input import locate,save_portal
from wayland_record_input import active_links


def verify(out,movie,expected):
    path=shutil.copy2(movie,out/movie.name)
    info=json.loads(sp.check_output(["ffprobe","-v","error","-show_entries",
        "stream=codec_name,width,height","-of","json",path],timeout=8))
    assert info["streams"]==[{"codec_name":"h264","width":420,"height":166}],info
    raw=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",path,"-an",
                         "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    # The final row is H.264 padding outside the 420x165 approved crop.
    frames=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
    assert len(frames)>=8 and (expected is None or len(frames)==expected),(len(frames),expected)
    errors=np.abs(frames.astype(np.int16)-[0,255,0]).max(axis=(1,2,3))
    assert errors.max()<=12,("post-revocation pixels",errors.tolist())
    for index in (0,len(frames)-1):
        Image.fromarray(frames[index]).save(out/f"revoked-{index}.png")
    return f"silent H264 {len(frames)} green frames, peak RGB error={errors.max()}, no magenta"


def timestamps(path,count):
    report=json.loads(sp.check_output(["ffprobe","-v","error","-select_streams","v:0",
        "-show_entries","frame=best_effort_timestamp_time","-of","json",path],timeout=8))
    pts=np.array([float(frame["best_effort_timestamp_time"]) for frame in report["frames"]])
    # Matroska timestamps use milliseconds, MP4 can be more precise.
    assert len(pts)==count and np.max(np.abs(pts-np.arange(count)/12))<.001,pts
    return pts


def check_revoked(quick,source,node,out,bus,root,cast,revoke,cx,cy,move,click,wait,settle,snap,observed,pause=None):
    assert Path(os.environ["XDG_RUNTIME_DIR"])==Path.home() and "DISPLAY" not in os.environ
    assert Path.cwd()==Path.home()/"FlyPin" and os.getenv("FLYPIN_WAYLAND_REVOCATION")=="1"
    movie=Path.home()/("撤回快速.mp4" if quick else "撤回剪辑.mp4")
    chooser=save_portal(bus,root,movie,quick=quick)

    def lines():
        seen=[s for s in observed() if s.startswith("revoked ")]
        assert not any(s.startswith("revoked error ") for s in seen),seen
        return seen

    def emitted(key):
        return "revoked "+key in lines()

    def surface(part):
        move(1430,840)
        wait(lambda:emitted(part+" ready"),"visible "+part,16)
        settle(.25)
        return locate(out,part,"revoked-"+part,snap,settle)

    def press(origin,button,enabled=True):
        match,=[s.split() for s in lines() if s.startswith("revoked button "+button+" ")]
        assert match[-1]==f"enabled={enabled}",match
        click(origin[0]+int(match[3]),origin[1]+int(match[4]))
        if enabled:
            wait(lambda:emitted("clicked "+button),"physical "+button)
        else:
            settle(.28)
            assert not emitted("clicked "+button),button

    assert not movie.exists() and cast[-1]=="OpenPipeWireRemote"
    if quick:
        click(cx,cy-52)
    click(cx+143,cy)
    move(1380,830)
    wait(lambda:any(s.startswith("revoked running ") for s in lines()),"active hidden recording",20)
    assert observed().count("options start clicked")==1 and not movie.exists()
    assert chooser==(["SaveFile"] if quick else []),chooser
    settle(1.55)
    directory=Path.home() if quick else Path("env/temp")
    session,=directory.glob(".FlyPin-*")
    assert not movie.exists() and cast[-1]=="OpenPipeWireRemote"
    linked=active_links(node)
    assert linked==1,("unexpected live connections",linked)
    if pause:
        assert not quick and Path("env/bin/libflypin-portal.so").is_file()
        pause()
        wait(lambda:any(s.startswith("revoked native paused ") for s in lines()),"real F1 paused controller")
        move(1430,840)
        settle(.25)
        locate(out,"sealed","paused-before-revocation",snap,settle)
        # Native monitor availability plus one remote excludes the GStreamer
        # fallback, which requires its own second OpenPipeWireRemote call.
        assert cast.count("OpenPipeWireRemote")==1 and cast[-1]=="OpenPipeWireRemote"
        sealed,=session.glob("*.mkv")
        count=int(re.fullmatch(r"clip-000000-(\d{10})\.mkv",sealed.name).group(1))
        assert count>=8 and any(f"已暂停   00:00:{count//12:02d}" in s for s in lines()),lines()
        original=sealed.read_bytes()
        modified=sealed.stat().st_mtime_ns
        pts=timestamps(sealed,count)
        source.update(Image.new("RGB",source.size,"blue"))
        wait(lambda:source.sent>=2,"still live while paused")
        assert active_links(node)==1 and not chooser and not movie.exists()
    # The source stays alive. Session.Closed must end the active take or
    # leave the existing, paused take intact and prevent another segment.
    revoke()
    bus.flush_sync(None)
    source.update(Image.new("RGB",source.size,"magenta"))
    # PipeWire can stop requesting frames once the last link disconnects.
    # Require that exact source to remain available, with no consumers,
    # before acknowledging the notice or giving any further input.
    wait(lambda:active_links(node)==0,"revoke detached the active PipeWire transport",5)
    assert cast[-1]=="Closed",cast
    expected=None
    if quick:
        notice=surface("notice")
        assert movie.is_file() and not emitted("editor ready")
        press(notice,"ok")
        wait(lambda:emitted("notice closed"),"quick notice dismissed")
        result="quick MP4 + visible revocation notice acknowledged"
    else:
        bar=surface("controller")
        assert emitted("status 共享已结束，可停止并剪辑已录片段。")
        clip,=session.glob("*.mkv")
        expected=int(re.fullmatch(r"clip-000000-(\d{10})\.mkv",clip.name).group(1))
        assert expected>=8 and not chooser and not movie.exists()
        if pause:
            assert (clip==sealed and expected==count and clip.stat().st_mtime_ns==modified and
                    clip.read_bytes()==original and np.array_equal(pts,timestamps(clip,count)))
        stamp=clip.stat()
        for button in ("resume","restart"):
            press(bar,button,False)
        press(bar,"discard")
        confirm=surface("confirm")
        press(confirm,"cancel")
        wait(lambda:emitted("confirm closed"),"discard cancelled")
        move(1430,840)
        settle(.3)
        again=locate(out,"controller","revoked-restored",snap,settle)
        assert list(session.glob("*.mkv"))==[clip] and clip.stat().st_size==stamp.st_size
        assert clip.stat().st_mtime_ns==stamp.st_mtime_ns and not chooser and not movie.exists()
        assert sum(s.startswith("revoked running ") for s in lines())==1
        press(again,"stop")
        editor=surface("editor")
        assert not movie.exists() and not chooser
        if pause:
            assert sealed.stat().st_mtime_ns==modified and sealed.read_bytes()==original
        press(editor,"export")
        wait(lambda:emitted("editor closed"),"recording exported from editor",22)
        result="continue/restart disabled, discard cancelled, stopped into actual editor and exported"
    wait(lambda:emitted("controller closed") and "Close" in cast and movie.exists() and not session.exists(),
         "recording session released",15)
    assert chooser==["SaveFile"] and list(Path.home().glob("*.mp4"))==[movie],chooser
    assert active_links(node)==0,"grant reconnected"
    phase="during capture"
    if pause:
        assert np.max(np.abs(pts-timestamps(movie,count)))<.001
        phase="while F1 paused, native libflypin-portal.so + serial, original bytes, mtime and PTS preserved"
    return (f"F09-15 private Weston Session.Closed {phase}, {result}, {verify(out,movie,expected)}, "
            f"links {linked}/0/0, provider writes after revoke={source.sent}, grant released")

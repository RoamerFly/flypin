"""F09-15: revoke or resize only the Weston test seat's generated window or monitor grant."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import time

import numpy as np
from PIL import Image

from wayland_ink_input import locate,save_portal
from wayland_record_input import active_links,pipewire_snapshot


def verify(out,movie,expected,camera=False,missing=0,audio=False):
    path=shutil.copy2(movie,out/movie.name)
    info=json.loads(sp.check_output(["ffprobe","-v","error","-show_entries",
        "stream=codec_name,width,height","-of","json",path],timeout=8))
    codec="ffv1" if path.suffix==".mkv" else "h264"
    streams=[{"codec_name":codec,"width":420,"height":166}]
    if audio:
        streams.append({"codec_name":"pcm_s16le" if codec=="ffv1" else "aac"})
    assert info["streams"]==streams,info
    raw=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",path,"-an",
                         "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    # The final row is H.264 padding outside the 420x165 approved crop.
    frames=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
    assert len(frames)>=8 and (expected is None or len(frames)==expected),(len(frames),expected)
    errors=np.abs(frames.astype(np.int16)-[0,255,0]).max(axis=3)
    if missing:
        assert camera and 0<missing<=len(frames)
        assert errors[:missing].max()<=12,("camera present before reconnect",errors[:missing].max())
        Image.fromarray(frames[missing-1]).save(out/f"{codec}-missing-last.png")
        if missing==len(frames):
            return f"silent {codec} {missing} all green frames without camera"
        Image.fromarray(frames[missing]).save(out/f"{codec}-connected-first.png")
    if camera:
        # A red 4:3 camera is scaled into the lower-right 54x40 area.
        # Keep the 4:2:0 transition separate from the flat-colour probes.
        red=frames[missing:,132:156,374:414].astype(np.int16)
        red_error=np.abs(red-[255,0,0]).max(axis=(1,2,3))
        assert red_error.max()<=12,("missing camera",red_error.tolist())
        assert frames[:,:,:,2].max()<80,"blue or magenta leaked into the approved take"
        errors=np.maximum(errors[:,:112,:].max(axis=(1,2)),errors[:,:,:352].max(axis=(1,2)))
    else:
        errors=errors.max(axis=(1,2))
    assert errors.max()<=12,("post-revocation pixels",errors.tolist())
    for index in (0,len(frames)-1):
        prefix=codec+"-" if camera or audio else ""
        Image.fromarray(frames[index]).save(out/f"{prefix}revoked-{index}.png")
    if camera:
        return f"silent {codec} {len(frames)} frames, green peak error={errors.max()}, lower right camera peak error={red_error.max()}, absent first {missing}"
    if audio:
        from wayland_audio_reconnect import levels
        pcm=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",path,"-vn",
                             "-ac","1","-ar","48000","-f","s16le","-"],timeout=12)
        samples=np.frombuffer(pcm,"<i2")
        assert abs(len(samples)-4000*len(frames))<(1 if codec=="ffv1" else 2400),(len(samples),len(frames))
        tone,noise=levels(samples.tolist(),len(frames))
        assert tone[0]>=1000 and noise[1]<300,(tone,noise)
        return f"{codec} {len(frames)} green frames, {len(samples)} samples, 800Hz {tone}, 1200Hz {noise}"
    return f"silent {codec} {len(frames)} green frames, peak RGB error={errors.max()}, no magenta"


def timestamps(path,count):
    report=json.loads(sp.check_output(["ffprobe","-v","error","-select_streams","v:0",
        "-show_entries","frame=best_effort_timestamp_time","-of","json",path],timeout=8))
    pts=np.array([float(frame["best_effort_timestamp_time"]) for frame in report["frames"]])
    # Matroska timestamps use milliseconds, MP4 can be more precise.
    assert len(pts)==count and np.max(np.abs(pts-np.arange(count)/12))<.001,pts
    return pts


def check_revoked(stack,quick,source,node,out,bus,root,cast,revoke,cx,cy,move,click,wait,settle,snap,observed,pause=None,key=None):
    assert Path(os.environ["XDG_RUNTIME_DIR"])==Path.home() and "DISPLAY" not in os.environ
    assert Path.cwd()==Path.home()/"FlyPin" and os.getenv("FLYPIN_WAYLAND_REVOCATION")=="1"
    movie=Path.home()/("撤回快速.mp4" if quick else "撤回剪辑.mp4")
    chooser=save_portal(bus,root,movie,quick=quick)
    camera=os.getenv("CLOCK_CAMERA_UI")=="1"
    audio=os.getenv("FLYPIN_REVOKE_AUDIO_UI")=="1"
    resize=os.getenv("FLYPIN_WAYLAND_RESIZE_LIVE")=="1"
    retry_loss=os.getenv("FLYPIN_RETRY_LOSS")=="1"
    if retry_loss: assert resize and audio
    modal=os.getenv("FLYPIN_REVOKE_MODAL_UI")=="1"
    paused_question=os.getenv("FLYPIN_PAUSED_QUESTION")
    if paused_question:
        assert modal and paused_question in ("discard","retake")
    question="paused-discard" if paused_question=="discard" else "retake"
    if modal:
        assert not (quick or pause or audio or camera or resize)
    if resize:
        assert audio
        changed=Path.home()/"audio-resized"
        assert not changed.exists()
        log=out/"flypin-resize-source.log"
        def serial():
            src,=[n for n in pipewire_snapshot() if n["id"]==node and n["type"]=="PipeWire:Interface:Node"]
            return src["info"]["props"]["object.serial"]
        identity=serial()
    if audio:
        assert pause and not quick and not camera
        assert os.environ["PULSE_SERVER"]=="unix:"+str(Path.home()/"pulse"/"native")
        def pulse_list(kind):
            return json.loads(sp.check_output(["pactl","-f","json","list",kind],timeout=3))
        monitor,=pulse_list("sources")
        assert monitor["name"]=="tone800.monitor"
        def readers():
            rows=pulse_list("source-outputs")
            assert all(r["source"]==monitor["index"] for r in rows),rows
            return [r["index"] for r in rows]
        assert not readers()
    retake=os.getenv("FLYPIN_RETAKE_GRANT")=="1"
    late=os.getenv("FLYPIN_RETAKE_RACE")=="1"
    if late: assert retake and not (Path.home()/"retake-ready").exists()
    if retake: assert camera and pause and not quick
    def camera_sockets():
        return [p for p in Path.home().glob("flypin-camera-*/v") if p.is_socket()]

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
    if audio:
        toggle,=[s.split() for s in observed() if s.startswith("audio toggle ")]
        click(cx+int(toggle[2]),cy+int(toggle[3]))
        settle(.25)
        snap("system-audio-selected")
    if camera:
        assert pause and key and not quick and Path(os.environ["TMPDIR"])==Path.home()
        assert not camera_sockets()
        # The load button and Cancel share the same recording options body.
        click(cx+8,cy-183)
        wait(lambda:"camera opened 2" in observed(),"camera choices including off")
        key("Down")
        key("Return")
        wait(lambda:"camera closed fixture corner=0" in observed(),"camera selection confirmed")
        assert "options start clicked" not in observed() and not camera_sockets()
        snap("camera-selected")
    if quick:
        click(cx,cy-52)
    click(cx+143,cy)
    move(1380,830)
    wait(lambda:any(s.startswith("revoked running ") for s in lines()),"active shared recording",20)
    assert observed().count("options start clicked")==1 and not movie.exists()
    if audio:
        assert "audio start 1 noCamera=True" in observed() and emitted("audio ready 1"),observed()
        first_reader,=readers()
    if camera:
        assert "camera start fixture corner=0 audio=0" in observed(),observed()
        first_socket,=camera_sockets()
    assert chooser==(["SaveFile"] if quick else []),chooser
    settle(1.55)
    directory=Path.home() if quick else Path("env/temp")
    session,=directory.glob(".FlyPin-*")
    assert not movie.exists() and cast[-1]=="OpenPipeWireRemote"
    linked=active_links(node)
    assert linked==1,("unexpected live connections",linked)
    if modal:
        origin=surface("bar")
        if paused_question:
            press(origin,"pause")
            origin=surface("paused")
            pending,=session.glob("clip-000000-*.mkv")
            original=pending.read_bytes()
            modified=pending.stat().st_mtime_ns
            assert original and not list(session.glob("*.part.mkv"))
        else:
            pending,=session.glob("pending-000000-*.part.mkv")
        live_inode=pending.stat().st_ino
        press(origin,"ask")
        surface(question)
        assert not emitted(question+" closed") and not emitted("clicked replace") and not emitted("clicked abandoned")
        assert active_links(node)==1 and list(directory.glob(".FlyPin-*"))==[session]
        assert list(session.glob("*.mkv"))==[pending] and pending.stat().st_ino==live_inode
    if pause:
        assert not quick and Path("env/bin/libflypin-portal.so").is_file()
        pause()
        wait(lambda:any(s.startswith("revoked native paused ") for s in lines()),"real F1 paused controller")
        move(1430,840)
        settle(.25)
        paused_bar=locate(out,"sealed","paused-before-revocation",snap,settle)
        # Native monitor availability plus one remote excludes the GStreamer
        # fallback, which requires its own second OpenPipeWireRemote call.
        assert cast.count("OpenPipeWireRemote")==1 and cast[-1]=="OpenPipeWireRemote"
        sealed,=session.glob("*.mkv")
        count=int(re.fullmatch(r"clip-000000-(\d{10})\.mkv",sealed.name).group(1))
        assert count>=8 and any(f"已暂停   00:00:{count//12:02d}" in s for s in lines()),lines()
        original=sealed.read_bytes()
        modified=sealed.stat().st_mtime_ns
        pts=timestamps(sealed,count)
        if resize:
            assert "size=800x500" in log.read_text() and "mode=1" not in log.read_text()
        else:
            source.update(Image.new("RGB",source.size,"blue"))
            wait(lambda:source.sent>=2,"still live while paused")
        assert active_links(node)==1 and not chooser and not movie.exists()
        if audio:
            from wayland_audio_reconnect import watch_sealed
            assert not readers()
            original_result=verify(out,sealed,count,audio=True)
            unchanged=watch_sealed(stack,sealed)
            press(paused_bar,"continue")
            wait(lambda:emitted("audio ready 2"),"second AUDIO_READY",10)
            second_reader,=readers()
            assert first_reader!=second_reader and not emitted("audio cancelled")
            unchanged()
        if camera:
            assert not camera_sockets()
            original_result=verify(out,sealed,count,True)
            if retake:
                press(paused_bar,"retake")
                dialog=surface("retake")
                assert sealed.read_bytes()==original and sealed.stat().st_mtime_ns==modified
                press(dialog,"replace")
            else:
                press(paused_bar,"continue")
            wait(camera_sockets,"second camera warming on new take",6)
            second_socket,=camera_sockets()
            assert second_socket!=first_socket
            if late:
                marker=Path.home()/"retake-ready"
                wait(marker.is_file,"replacement encoder frame",12)
                candidate,=[d for d in directory.glob(".FlyPin-*") if d!=session]
                assert len(list(candidate.glob("pending-*.part.mkv")))==1
                assert sealed.read_bytes()==original and sealed.stat().st_mtime_ns==modified
                age=(time.time_ns()-marker.stat().st_mtime_ns)/1_000_000
                assert 0<=age<2500,("missed acknowledgement delay",age)
            else:
                # The diagnostic camera delays its first frame by 700 ms.
                age=(time.time_ns()-second_socket.stat().st_ctime_ns)/1_000_000
                assert 0<=age<700,("missed warm-up",age)
    if resize:
        # Keep the grant live. Renegotiate only after Pulse has opened the
        # second reader and before the controller permits encoder startup.
        tmp=out/"mode.tmp"
        tmp.write_text("1")
        tmp.replace(out/"source-mode")
        wait(lambda:log.read_text().count("size=704x500")>=4,"704x500 on the original node",7)
        assert serial()==identity and active_links(node)==1 and cast[-1]=="OpenPipeWireRemote"
        assert readers()==[second_reader] and not emitted("audio resized")
        if retry_loss:
            # Stop only the local Pulse reader of this uncommitted attempt.
            import signal
            row,=pulse_list("source-outputs")
            name=row["properties"]["media.name"]
            pid=int(row["properties"]["application.process.id"])
            assert row["index"]==second_reader and name.startswith("flypin-") and pid>1
            fd=os.pidfd_open(pid)
            try:
                proc=Path("/proc")/str(pid)
                parent=next(s.split()[1] for s in (proc/"status").read_text().splitlines() if s.startswith("PPid:"))
                assert (proc/"exe").samefile("env/bin/ffmpeg")
                assert (Path("/proc")/parent/"exe").samefile("env/recorder/FlyPin.Recording")
                args=(proc/"cmdline").read_bytes().decode().split(chr(0))
                assert args[args.index("-stream_name")+1]==name and args[args.index("-f")+1]=="pulse"
                assert args[args.index("-i")+1]=="tone800.monitor" and args[-2]=="pipe:1"
                signal.pidfd_send_signal(fd,signal.SIGTERM)
            finally:
                os.close(fd)
            wait(lambda:emitted("monitor loss"),"loss pending during AUDIO_READY",5)
        unchanged()
        changed.touch(exist_ok=False)
    else:
        # The source stays alive. Session.Closed must end the active take or
        # leave the existing, paused take intact and prevent another segment.
        revoke()
        if modal:
            revoked_at=time.monotonic()
        bus.flush_sync(None)
        source.update(Image.new("RGB",source.size,"magenta"))
        # PipeWire can stop requesting frames once the last link disconnects.
        # Require that exact source to remain available, with no consumers,
        # before acknowledging the notice or giving any further input.
        if modal:
            wait(lambda:emitted(question+" closed"),question+" dismissed without answering",5)
            assert not emitted("clicked abandoned")
            dismissed_ms=round(1000*(time.monotonic()-revoked_at),1)
            assert not emitted("clicked replace")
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
        if resize:
            wait(lambda:emitted("resize paused 共享尺寸已改变 · 已暂停"),"paused for changed size",16)
            assert serial()==identity and active_links(node)==1 and cast[-1]=="OpenPipeWireRemote"
            bar=locate(out,"resized","audio-resized",snap,settle)
        else:
            bar=surface("controller")
            assert emitted("status 共享已结束，可停止并剪辑已录片段。")
        if retry_loss:
            assert emitted("audio resized") and not readers() and sealed.read_bytes()==original
            unchanged()
            before=log.read_text().count("size=800x500")
            tmp.write_text("0")
            tmp.replace(out/"source-mode")
            wait(lambda:log.read_text().count("size=800x500")>=before+6,"restored size",8)
            assert serial()==identity
            press(bar,"resume")
            wait(lambda:emitted("audio ready 3"),"fresh Pulse reader",10)
            wait(lambda:sum(s.startswith("revoked running ") for s in lines())==2,"continued after resize",10)
            settle(1.7)
            assert len(readers())==1 and len(list(session.glob("*.part.mkv")))==1,lines()[-15:]
            pause()
            wait(lambda:sum(s.startswith("revoked native paused ") for s in lines())==2,"explicit pause after recovery",10)
            move(1430,840)
            settle(.3)
            bar=locate(out,"sealed","recovered-paused",snap,settle)
            second,=session.glob("clip-000001-*.mkv")
            extra=int(second.stem.split("-")[-1])
            assert extra>=12 and not readers() and active_links(node)==1
            assert sealed.read_bytes()==original and sealed.stat().st_mtime_ns==modified
            second_result=verify(out,second,extra,audio=True)
            press(bar,"stop")
            editor=surface("editor")
            assert not chooser and not movie.exists() and sealed.read_bytes()==original
            press(editor,"export")
            wait(lambda:emitted("editor closed") and "Close" in cast and movie.exists() and not session.exists(),
                 "export both sealed clips",22)
            assert chooser==["SaveFile"] and active_links(node)==0
            timestamps(movie,count+extra)
            return (f"F09-15 cancelled audio setup after source loss and resize, explicit retry, "
                    f"original unchanged {original_result}, resumed {second_result}, {verify(out,movie,count+extra,audio=True)}")
        clip,=session.glob("*.mkv")
        expected=int(re.fullmatch(r"clip-000000-(\d{10})\.mkv",clip.name).group(1))
        assert expected>=8 and not chooser and not movie.exists()
        if pause:
            assert (clip==sealed and expected==count and clip.stat().st_mtime_ns==modified and
                    clip.read_bytes()==original and np.array_equal(pts,timestamps(clip,count)))
        stamp=clip.stat()
        if modal:
            from wayland_audio_reconnect import watch_sealed
            assert list(directory.glob(".FlyPin-*"))==[session] and stamp.st_ino==live_inode
            if paused_question:
                assert clip==pending and stamp.st_mtime_ns==modified and clip.read_bytes()==original
                for button in ("resume","restart"):
                    press(bar,button,False)
                press(bar,"discard")
                press(surface("confirm"),"cancel")
                wait(lambda:emitted("confirm closed"),"new discard cancelled")
                move(1430,840)
                settle(.3)
                bar=locate(out,"controller","restored-after-cancel",snap,settle)
            unchanged=watch_sealed(stack,clip)
            original_result=verify(out,clip,expected)
            pts=timestamps(clip,expected)
            again=bar
        elif audio:
            assert emitted("audio resized" if resize else "audio cancelled") and not readers()
            assert lines().count("revoked clicked continue")==1
            unchanged()
            again=bar
        elif camera:
            assert not list(Path.home().glob("flypin-camera-*"))
            if retake:
                assert lines().count("revoked clicked replace")==1
                assert list(directory.glob(".FlyPin-*"))==[session]
                assert not any(s=="revoked clicked continue" for s in lines())
            else:
                assert lines().count("revoked clicked continue")==1
            again=bar
        else:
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
        if modal:
            unchanged()
            assert clip.stat().st_mtime_ns==stamp.st_mtime_ns and list(session.glob("*.mkv"))==[clip]
        press(editor,"export")
        wait(lambda:emitted("editor closed"),"recording exported from editor",22)
        result="continue/restart disabled, discard cancelled, stopped into actual editor and exported"
        if modal:
            assert np.max(np.abs(pts-timestamps(movie,expected)))<.001
            result=f"prompt auto-dismissed in {dismissed_ms} ms, one original inode, {original_result}, continue/restart disabled, editor export"
        if audio:
            controls="continue enabled, restart disabled" if resize else "continue/restart disabled"
            result=f"monitor readers {first_reader}/none/{second_reader}/none, no staging, {controls}, editor export"
        if camera:
            action="Retake confirmed, replacement retired" if retake else "Continue clicked"
            result=f"camera selected, {action}, continue/restart disabled, stopped into actual editor and exported"
    wait(lambda:emitted("controller closed") and "Close" in cast and movie.exists() and not session.exists(),
         "recording session released",15)
    assert chooser==["SaveFile"] and list(Path.home().glob("*.mp4"))==[movie],chooser
    assert active_links(node)==0,"grant reconnected"
    phase="during retake question, live window" if modal else "during capture"
    if paused_question:
        phase=f"paused {paused_question} question, sealed bytes and mtime preserved, new discard cancelled"
    if pause:
        assert np.max(np.abs(pts-timestamps(movie,count)))<.001
        phase="while F1 paused, native libflypin-portal.so + serial, original bytes, mtime and PTS preserved"
    if camera:
        moment="after first encoded frame" if late else "during camera warm-up"
        phase=f"{moment} (+{age:.1f} ms), one sealed clip unchanged, {original_result}"
    if audio:
        phase=f"at Continue AUDIO_READY, no camera, original bytes, mtime and PTS preserved, {original_result}"
    if resize:
        assert serial()==identity and not readers()
        return (f"F09-15 private Weston PipeWire serial {identity} 800x500 -> 704x500 {phase}, {result}, "
                f"{verify(out,movie,expected,audio=True)}, links 1/1/0, grant released")
    return (f"F09-15 private Weston Session.Closed {phase}, {result}, {verify(out,movie,expected,camera,audio=audio)}, "
            f"links {linked}/0/0, provider writes after revoke={source.sent}, grant released")

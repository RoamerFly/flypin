"""F09-15. One private native PipeWire grant across live format changes or encoder exits."""
import os
from pathlib import Path
import re
import select
import shutil
import signal
import subprocess as sp
import time

import numpy as np

from wayland_ink_input import locate,save_portal
from wayland_record_input import active_links,pipewire_snapshot
from wayland_record_revoked import timestamps


def interrupt_private_encoder(app,env):
    # exec preserves both the PID for the stall test and ITIMER_REAL
    # for the original exit test. Only tag live staging commands.
    assert env["RUNNER_ENVIRONMENT"]=="github-hosted" and env["GITHUB_ACTIONS"]=="true"
    assert app.parent==Path(env["HOME"]) and app.parent.parent==Path(env["RUNNER_TEMP"])
    assert app.parent.name.startswith("flypin-weston-") and app.name=="FlyPin"
    private=app/"env/bin/ffmpeg"
    assert private.is_file() and not private.is_symlink()
    private.rename(private.with_name("ffmpeg-original"))
    private.write_text("""#!/usr/bin/python3
import os,signal,sys
from pathlib import Path
base=Path(__file__).resolve().parent
binary=base/"ffmpeg-original"
target=Path(sys.argv[-1])
if target.name.startswith("pending-") and target.name.endswith(".part.mkv"):
    both=os.getenv("FLYPIN_INTERRUPT_BOTH")=="1"
    assert (both or os.getenv("FLYPIN_WAYLAND_ENCODER_LIVE")=="1") and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert base==Path.home()/"FlyPin/env/bin"
    assert target.parent.parent==(Path.home() if os.getenv("FLYPIN_INTERRUPT_QUICK")=="1" else base.parent/"temp")
    assert target.parent.name.startswith(".FlyPin-") and "ffv1" in sys.argv
    marker=target.parent.parent/("armed-"+target.name)
    with marker.open("x") as f:
        if os.getenv("FLYPIN_INTERRUPT_STALL")=="1":
            assert not both and os.getenv("FLYPIN_INTERRUPT_QUICK")!="1"
            f.write(str(os.getpid()))
    if os.getenv("FLYPIN_INTERRUPT_STALL")=="1":
        os.execv(binary,[str(binary),*sys.argv[1:]])
    if both:
        # End only our own staging child when the resize requests a seal.
        import subprocess
        assert os.getenv("FLYPIN_WAYLAND_RESIZE_LIVE")=="1"
        with subprocess.Popen([str(binary),*sys.argv[1:]],stdin=subprocess.DEVNULL) as child:
            try:
                assert sys.stdin.readline().strip()=="q"
            finally:
                child.kill()
                child.wait()
        sys.exit(93)
    signal.signal(signal.SIGALRM,signal.SIG_DFL)
    signal.setitimer(signal.ITIMER_REAL,2.9)
os.execv(binary,[str(binary),*sys.argv[1:]])
""")
    private.chmod(0o700)
    env["FLYPIN_WAYLAND_ENCODER_LIVE"]="1"


def check_interruption(node,out,bus,root,cast,cx,cy,move,click,wait,settle,snap,observed,source,request_pause=None,key=None):
    both=os.getenv("FLYPIN_INTERRUPT_BOTH")=="1"
    encoder=source is not None
    assert not both or not encoder
    flag="FLYPIN_WAYLAND_ENCODER_LIVE" if encoder else "FLYPIN_WAYLAND_RESIZE_LIVE"
    assert Path.cwd()==Path.home()/"FlyPin" and os.getenv(flag)=="1"
    assert Path("env/bin/libflypin-portal.so").is_file() and cast.count("OpenPipeWireRemote")==1
    movie=Path.home()/("中断续录.mp4" if encoder else "改尺寸续录.mp4")
    quick=os.getenv("FLYPIN_INTERRUPT_QUICK")=="1"
    stall=os.getenv("FLYPIN_INTERRUPT_STALL")=="1"
    camera=os.getenv("CLOCK_CAMERA_UI")=="1"
    retake_race=os.getenv("FLYPIN_RETAKE_RACE")=="1"
    camera_missing=os.getenv("FLYPIN_RETAKE_CAMERA")=="1"
    retake_camera=camera_missing and not retake_race
    if retake_race or retake_camera:
        assert camera and os.getenv("FLYPIN_RETAKE_GRANT")=="1"
        assert not (Path.home()/"retake-ready").exists()
    assert not stall or (encoder and not quick and not both and request_pause is not None)
    chooser=save_portal(bus,root,movie,quick=quick)
    log=out/"flypin-resize-source.log"

    def serial():
        src,=[n for n in pipewire_snapshot() if n["id"]==node and n["type"]=="PipeWire:Interface:Node"]
        return src["info"]["props"]["object.serial"]

    identity=serial()

    def lines(prefix):
        history=observed()
        assert not any(s.startswith("revoked error") for s in history),history[-8:]
        return [s for s in history if s.startswith("revoked "+prefix)]

    def mode(index,warming=None):
        tmp=out/"mode.tmp"
        tmp.write_text(str(index))
        tmp.replace(out/"source-mode")
        try:
            if warming is not None:
                wait(lambda:f"mode={index} frame=" in log.read_text(),"changed frame before camera ready",2)
                age=(time.time_ns()-warming)/1_000_000
                assert 0<=age<700,("missed camera warm-up",age)
                print(f"::notice title=F09-15 camera::704x500 frame observed {age:.1f} ms after second socket")
            wait(lambda:log.read_text().count(f"mode={index} frame=")>=4,f"renegotiated {index}",7)
        finally:
            print(f"::notice title=F09-15 PipeWire mode {index}::"+' / '.join(log.read_text().splitlines()[-4:]))
        assert serial()==identity and (quick or active_links(node)==1 and cast[-1]=="OpenPipeWireRemote"),cast

    def press(bar,key):
        fields,=lines("button "+key+" ")
        _,_,_,x,y,flag=fields.split()
        assert flag=="enabled=True"
        count=len(lines("clicked "+key))
        click(bar[0]+int(x),bar[1]+int(y))
        wait(lambda:len(lines("clicked "+key))==count+1,"click "+key)
        move(1430,840)

    def pause(index):
        expected="encoder paused 编码器中断 · 重连后点继续，也可停止并剪辑" if encoder else "resize paused 共享尺寸已改变 · 已暂停"
        if both: expected="resize paused 共享尺寸已改变 · 编码器中断，已暂停"
        wait(lambda:len(lines(expected))==index,"automatic pause: "+expected,18)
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

    def stalled_pause(index):
        # Keep the same pixels flowing for longer than the watchdog.
        if index==1:
            for _ in range(3):
                settle(4.6)
                assert not lines("encoder paused") and active_links(node)==1
        target,=session.glob(f"pending-{index-1:06d}-*.part.mkv")
        assert target.stat().st_size and not target.is_symlink()
        pid=int((session.parent/("armed-"+target.name)).read_text())
        proc=Path(f"/proc/{pid}")
        fd=os.pidfd_open(pid)
        try:
            # Pin first, then verify the executable, live output, worker
            # and progress channel. Never signal a process by a bare PID.
            assert (proc/"exe").samefile("env/bin/ffmpeg-original")
            parent=int(re.search(r"^PPid:\s*(\d+)",(proc/"status").read_text(),re.M)[1])
            assert Path(f"/proc/{parent}/exe").samefile("env/recorder/FlyPin.Recording")
            args=(proc/"cmdline").read_bytes().split(b"\0")
            assert args[-2]==os.fsencode(target.resolve()) and b"-progress" in args and b"ffv1" in args
            signal.pidfd_send_signal(fd,signal.SIGSTOP)
            start=time.monotonic()
            wait(lambda:"State:\tT" in (proc/"status").read_text(),"private FFmpeg stopped",1)
            if index==2:
                request_pause()
            wait(lambda:bool(select.select([fd],[],[],0)[0]),"worker reaped suspended FFmpeg",18)
            elapsed=time.monotonic()-start
            print(f"::notice title=F09-15 Weston stall::segment={index} manual={index==2} exit after {elapsed:.3f}s")
            # The second segment must be interrupted by the user pause,
            # well before the idle watchdog could have fired.
            assert (11<=elapsed<=18 if index==1 else 7<=elapsed<12),elapsed
        finally:
            if not select.select([fd],[],[],0)[0]:
                try:
                    signal.pidfd_send_signal(fd,signal.SIGCONT)
                except ProcessLookupError:
                    pass
            os.close(fd)
        return pause(index)

    def camera_sockets():
        return [p for p in Path.home().glob("flypin-camera-*/v") if p.is_socket()]

    if camera:
        assert not (quick or stall or encoder or both) and request_pause and key
        assert Path(os.environ["TMPDIR"])==Path.home() and not camera_sockets()
        click(cx+8,cy-183)
        wait(lambda:"camera opened 2" in observed(),"camera list")
        key("Down")
        key("Return")
        wait(lambda:"camera closed fixture corner=0" in observed(),"lower-right camera selected")
        assert not camera_sockets() and "options start clicked" not in observed()
        snap("camera-selected")
    if quick: click(cx,cy-52)
    click(cx+143,cy)
    move(1380,830)
    wait(lambda:len(lines("running "))==1,"hidden recording on native PipeWire",20)
    settle(1.65)
    directory=Path.home() if quick else Path("env/temp")
    session,=directory.glob(".FlyPin-*")
    if quick:
        from wayland_record_revoked import verify
        assert not movie.exists() and chooser==["SaveFile"] and active_links(node)==1
        if encoder:
            assert len(list(directory.glob("armed-pending-*.part.mkv")))==1
        else:
            mode(1)
        wait(lambda:lines("notice ready"),"automatic recovery notice",20)
        assert movie.is_file() and not lines("editor ready") and not session.exists()
        before=movie.stat().st_mtime_ns,movie.read_bytes()
        notice=locate(out,"notice","quick-recovery",snap,settle)
        press(notice,"ok")
        wait(lambda:lines("notice closed") and "Close" in cast and active_links(node)==0,"release after quick MP4",10)
        assert before==(movie.stat().st_mtime_ns,movie.read_bytes())
        assert chooser==["SaveFile"] and len(lines("notice ready"))==1 and list(directory.glob("*.mp4"))==[movie]
        detail=verify(out,movie,None)
        timestamps(movie,int(detail.split()[2]))
        return (f"F09-15 PipeWire serial {identity} quick {'resize and encoder exit' if both else 'encoder exit' if encoder else 'resize'}, {detail}, "
                "12fps, one notice, no rewrite or editor, link released")

    pending={}
    def check_fragments(index):
        fragments=sorted(session.glob("pending-*.part.mkv"))
        assert len(fragments)==index and len(list(session.glob("clip-*.mkv")))==index
        assert active_links(node)==1 and serial()==identity and cast[-1]=="OpenPipeWireRemote"
        for offset,fragment in enumerate(fragments):
            assert fragment.name.startswith(f"pending-{offset:06d}-")
            assert (session.parent/("armed-"+fragment.name)).is_file() and fragment.stat().st_size>0
            state=(fragment.stat().st_mtime_ns,fragment.read_bytes())
            assert pending.setdefault(fragment,state)==state
        print(f"::notice title=F09-15 encoder::{index} interrupted originals and {index} sealed MKV intact, native link retained")
    if camera:
        import ctypes as ct
        from wayland_record_revoked import verify
        assert "camera start fixture corner=0 audio=0" in observed()
        first_socket,=camera_sockets()
        request_pause()
        wait(lambda:lines("native paused "),"F1 paused with camera")
        move(1430,840)
        settle(.3)
        before=locate(out,"sealed","camera-paused",snap,settle)
        first,n=sealed(0)
        assert not camera_sockets()
        original=first.read_bytes()
        stamp=first.stat().st_mtime_ns
        original_out=out/"original" if retake_camera else out
        if retake_camera: original_out.mkdir()
        print("::notice title=F09-15 camera original::"+verify(original_out,first,n,True))
        if retake_race or retake_camera:
            ready=Path.home()/"retake-ready"
            press(before,"retake")
            wait(lambda:lines("retake ready"),"retake confirmation")
            settle(.25)
            dialog=locate(out,"retake","confirm-retake",snap,settle)
            assert not ready.exists() and first.read_bytes()==original and first.stat().st_mtime_ns==stamp
            press(dialog,"replace")
            if camera_missing:
                wait(lambda:lines("candidate camera lost=True prior=False"),"camera failed before commit",12)
                print("::notice title=F09-08 candidate::camera lost during warm-up, prior warning=False")
        if retake_camera:
            # The replacement worker misses its first camera open only. Keep
            # the desktop grant alive across two real F1 pauses and compare
            # the sealed segments with the exported movie at the exact cut.
            def pause_camera(index,label):
                wait(lambda:len(lines("running "))==index,"hidden recording "+label,12)
                assert active_links(node)==1 and serial()==identity and cast[-1]=="OpenPipeWireRemote"
                settle(1.6)
                request_pause()
                wait(lambda:len(lines("native paused "))==index,"F1 pause "+label,12)
                move(1430,840)
                settle(.3)
                assert not camera_sockets() and not chooser and not movie.exists()
                return locate(out,"sealed",label,snap,settle)

            bar=pause_camera(2,"camera-missing")
            previous=session
            session,=directory.glob(".FlyPin-*")
            assert previous!=session and not previous.exists() and not ready.exists()
            first,n=sealed(0)
            assert list(session.glob("*.mkv"))==[first]
            original=first.read_bytes()
            stamp=first.stat().st_mtime_ns
            print("::notice title=F09-08 missing camera::"+verify(out,first,n,True,n))
            press(bar,"continue")
            bar=pause_camera(3,"camera-restored")
            assert lines("camera pause ")==[
                "revoked camera pause 1 warning=False",
                "revoked camera pause 2 warning=True",
                "revoked camera pause 3 warning=False"],lines("camera pause ")
            second,m=sealed(1)
            assert sorted(session.glob("*.mkv"))==[first,second]
            assert first.read_bytes()==original and first.stat().st_mtime_ns==stamp
            print("::notice title=F09-08 restored camera::"+verify(out,second,m,True))
            press(bar,"stop")
            wait(lambda:lines("editor ready"),"edit replacement and resumed clip",18)
            editor=locate(out,"editor","camera-retake-editor",snap,settle)
            press(editor,"export")
            wait(lambda:lines("editor closed") and movie.exists() and "Close" in cast and not session.exists(),
                 "export replacement and release grant",22)
            assert chooser==["SaveFile"] and active_links(node)==0 and serial()==identity
            assert not list(directory.glob(".FlyPin-*")) and len(lines("running "))==3
            timestamps(movie,n+m)
            result=verify(out,movie,n+m,True,n)
            return (f"F09-08 Weston PipeWire serial {identity}, 3 F1 pauses, confirmed retake, "
                    f"{n} camera absent + {m} camera restored, links 1/0, {result}")
        if retake_race:
            # Change the grant only after the replacement encoder is live,
            # while the worker still owes its RECORDING acknowledgement.
            wait(ready.is_file,"replacement encoder started",12)
            candidate,=[p for p in directory.glob(".FlyPin-*") if p!=session]
            pending_clip,=candidate.glob("pending-*.part.mkv")
            assert pending_clip.is_file() and not pending_clip.is_symlink()
            second,=camera_sockets()
            assert second!=first_socket and first.read_bytes()==original and first.stat().st_mtime_ns==stamp
            started=ready.stat().st_mtime_ns
            mode(1)
            age=(time.time_ns()-started)/1_000_000
            assert 0<=age<2500,("missed replacement acknowledgement window",age)
            print(f"::notice title=F09-15 retake::704x500 confirmed {age:.1f} ms after encoder ready")
            bar=pause(1)

            def intact():
                assert not camera_sockets() and list(directory.glob(".FlyPin-*"))==[session]
                assert list(session.glob("*.mkv"))==[first] and not candidate.exists()
                assert first.read_bytes()==original and first.stat().st_mtime_ns==stamp
                assert not chooser and not movie.exists() and len(lines("running "))==1

            intact()
            press(bar,"stop")
            wait(lambda:lines("editor ready"),"edit the original after rejected retake",18)
            editor=locate(out,"editor","retake-editor",snap,settle)
            intact()
            press(editor,"export")
            wait(lambda:lines("editor closed") and movie.exists() and "Close" in cast and not session.exists(),
                 "export original and release grant",22)
            assert chooser==["SaveFile"] and active_links(node)==0 and serial()==identity
            assert not list(directory.glob(".FlyPin-*"))
            timestamps(movie,n)
            result=verify(out,movie,n,True)
            return (f"F09-15 Weston PipeWire serial {identity}, F1 then confirmed retake, 800x500 -> 704x500 "
                    f"before RECORDING, candidate removed, original MKV bytes+mtime unchanged in editor, "
                    f"links 1/0, {result}")
        # Watch private staging, including a transient file deleted before
        # the failed attempt returns to the controller.
        libc=ct.CDLL(None,use_errno=True)
        fd=libc.inotify_init1(os.O_CLOEXEC|os.O_NONBLOCK)
        assert fd>=0,ct.get_errno()
        try:
            assert libc.inotify_add_watch(fd,os.fsencode(session),0x100|0x80)>=0,ct.get_errno()
            press(before,"continue")
            wait(camera_sockets,"second camera warm-up",7)
            second,=camera_sockets()
            assert second!=first_socket
            mode(1,second.stat().st_ctime_ns)
            bar=pause(1)
            assert not camera_sockets() and list(session.glob("*.mkv"))==[first]
            assert first.read_bytes()==original and first.stat().st_mtime_ns==stamp
            if select.select([fd],[],[],0)[0]:
                created=os.read(fd,65536)
                assert b".mkv" not in created,("unexpected staging before manual resume",created)
        finally:
            os.close(fd)
    elif not encoder:
        mode(1)
    if not camera:
        bar=stalled_pause(1) if stall else pause(1)
    first,n=sealed(0)
    if stall: assert n>=12*14,n
    if both: check_fragments(1)
    original=first.read_bytes()
    stamp=first.stat().st_mtime_ns
    if encoder:
        from PIL import Image
        check_fragments(1)
        for color in ("magenta","blue"):
            source.update(Image.new("RGB",source.size,color))
            wait(lambda:source.sent>=7,"live "+color+" while encoder paused")
        assert len(lines("running "))==1
        check_fragments(1)
        bar=locate(out,"resized","manual-continue",snap,settle)
    else:
        press(bar,"resume")
        settle(1.4)
        retry=locate(out,"resized","wrong-size-retry",snap,settle)
        if os.getenv("FLYPIN_SECONDARY_RESIZE")=="1":
            for x,y in (bar,retry):
                assert 1600<=x<=2434 and 0<=y<=528 and (x+446<=1920 or x>=2340 or y+192<=180 or y>=345), (x,y)
            print(f"::notice title=GNOME F09-15::first pause {bar}, retry {retry}, 446x192 outside (1920,180,420,165)")
        assert len(lines("running "))==1 and list(session.glob("clip-*.mkv" if both else "*.mkv"))==[first]
        if both: check_fragments(1)
        mode(2)
        settle(.7)
        bar=locate(out,"resized","waiting-for-resume",snap,settle)
        assert len(lines("running "))==1 and list(session.glob("clip-*.mkv" if both else "*.mkv"))==[first]
        if both: check_fragments(1)
    press(bar,"resume")
    wait(lambda:len(lines("running "))==2,"manual resume with original dimensions",12)
    settle(1.7)
    if not encoder:
        mode(3)
    bar=stalled_pause(2) if stall else pause(2)
    _,m=sealed(1)
    assert first.read_bytes()==original and first.stat().st_mtime_ns==stamp
    if encoder or both:
        check_fragments(2)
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
    if camera:
        # Exclude only the chroma transition around the lower-right inset
        # from the flat probes. Check every frame on both sides of the cut.
        red=np.abs(rgb[:,132:156,374:414]-[255,0,0]).max()
        def background(frames,color):
            error=np.abs(frames-color)
            return max(error[:,:112].max(),error[:,:,:352].max())
        peak=max(background(rgb[:n],[0,255,0]),background(rgb[n:],[0,0,255]),red)
        assert not np.any((rgb[:,:,:,0]>170)&(rgb[:,:,:,2]>170)),"magenta leaked during resize"
    else:
        peak=max(np.abs(rgb[:n]-[0,255,0]).max(),np.abs(rgb[n:]-[0,0,255]).max())
    assert peak<=12,(n,m,peak)
    story=("two live FFmpeg exits, intact fragments, manual resume then stop to editor" if encoder else
           "800x500 -> 704x500 retry refused -> 800x500 manually resumed -> 800x416 stop to editor")
    if both: story+=" with two concurrent FFmpeg exits"
    if os.getenv("FLYPIN_SECONDARY_RESIZE")=="1":
        story="GNOME secondary 1280x720 -> 1184x720 rejected -> 1280x720 resumed -> 1280x636 stop to editor"
    if camera: story+="; F1 then resize during camera warm-up, no new staging, red camera on all exported frames"
    if stall: story="static green over 15s, two suspended FFmpeg writers, automatic then F1 pause, manual resume and editor"
    desktop="" if os.getenv("FLYPIN_SECONDARY_RESIZE")=="1" else "Weston "
    return (f"F09-15 native PipeWire serial {identity}, {desktop}{story}. Original MKV bytes+mtime "
            f"unchanged. {n}+{m} green/blue frames 12fps, RGB peak {peak}, zero magenta, links 1/0.")

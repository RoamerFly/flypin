"""Original Wayland UI, English system chooser and packaged FFmpeg verification."""
from array import array
import hashlib
from pathlib import Path
import subprocess as sp

import wayland_gnome_input as seat


def client_origin(row,width,height):
    # Mutter reports the frame, but all target coordinates are client-relative.
    # The Avalonia Wayland title bar adds 30 px inside a one-pixel border.
    # The compact recording bar must remain undecorated.
    _,x,y,w,h,title=row
    if (w,h)==(width,height):
        return x,y
    if title in ("录制选项","剪辑录屏") and (w,h)==(width+2,height+32):
        return x+1,y+31
    raise AssertionError((row,"expected client",width,height))


def exercise(app,pulse,out,editor,state,wait,settle,stage,key,repaint):
    env=pulse.env
    tools=app/"env/bin/ffmpeg"
    scratch=app/"env/temp"

    def visible(title):
        return [w for w in state()["windows"] if w[0]==editor.pid and w[5]==title]

    def window(title,width,height):
        wait(lambda:visible(title),title,20)
        settle(.64)
        row,=visible(title)
        origin=client_origin(row,width,height)
        print("::notice title=GNOME recording client::",title,row[1:5],origin,width,height)
        return origin

    def click(origin,x,y):
        seat.drive("mousemove",origin[0]+x,origin[1]+y,"sleep",.12,"click",1)
        settle(.35)

    def pause():
        # Sharing the monitor hides the controls; reopening the real app
        # forwards its activation to the recording instance.
        assert not visible("FlyPin · 录屏")
        sp.run([app/"FlyPin.Save"],env=env,check=True,timeout=10)
        return window("FlyPin · 录屏",446,192)

    def paint(color):
        repaint(color)
        desktop=stage("paused-"+color[1:])
        # The paused bar is supposed to be visible and Mutter chooses its
        # position. Check an unobscured patch of the solid GTK background.
        # Every recorded 320x160 pixel is still checked after export below.
        _,x,y,w,h,_=visible("FlyPin · 录屏")[0]
        for left,top in ((140,100),(1100,650),(140,650),(1100,100)):
            if left+320<=x-50 or top+160<=y-50 or left>=x+w+50 or top>=y+h+50:
                block=desktop.crop((left,top,left+320,top+160))
                assert block.getcolors(2)==[(51200,tuple(bytes.fromhex(color[1:])))],(color,left,top)
                return
        raise AssertionError(("no unobscured GTK patch",x,y,w,h))

    def ff(*args):
        return sp.check_output([tools,"-v","error","-nostdin","-xerror",*args],env=env,timeout=18)

    def check_pixels(label,raw,cut):
        import numpy as np
        from PIL import Image
        frames=np.frombuffer(raw,dtype=np.uint8).reshape(-1,160,320,3)
        expected=np.zeros((len(frames),1,1,3),dtype=np.int16)
        expected[:cut,:,:,2]=255
        expected[cut:,:,:,1]=255
        error=np.abs(frames-expected).max(axis=3)
        bad=np.flatnonzero(error.max(axis=(1,2))>12)
        for index in sorted(set([*bad[:2],*bad[-2:]])):
            y,x=np.nonzero(error[index]>12)
            print("::notice title=GNOME frame::",label,int(index),len(x),
                  tuple(map(int,(x.min(),y.min(),x.max(),y.max()))),int(error[index].max()),flush=True)
            Image.fromarray(frames[index]).save(out/f"{label}-{index}.png")
        print("::notice title=GNOME film::",label,len(frames),cut,"bad",bad.tolist(),flush=True)
        return int(error.max())

    def observe_recording():
        streams=wait(pulse.recording_streams,"live audio",12)
        pid=int(streams[0]["properties"]["application.process.id"])
        assert Path(f"/proc/{pid}/exe").resolve()==app/"env/recorder/FlyPin.Recording"
        args=Path(f"/proc/{pid}/cmdline").read_bytes().split(b"\0")
        assert all(arg in args for arg in (b"--selected-audio",b"--monitor",b"--portal-window")),args
        pending,=wait(lambda:list(scratch.glob(".FlyPin-*/pending-*.part.mkv")),"live FFV1")
        settle(2.1)
        pulse.verify_route(pid)
        children=set()
        for path in Path(f"/proc/{pid}/task").glob("*/children"):
            try:
                children.update(path.read_text().split())
            except FileNotFoundError:
                pass
        assert any(Path(f"/proc/{child}/exe").resolve()==tools for child in children),children
        return pending.parent

    def inspect():
        opts=window("录制选项",455,406)
        stage("02-options")
        click(opts,44,68)               # System audio label
        click(opts,315,68)              # Default output -> selected virtual sink
        key("Down","Return")
        stage("03-selected")
        pulse.play(600)
        click(opts,360,365)
        session=observe_recording()
        stage("04-live")
        bar=pause()
        wait(lambda:list(session.glob("clip-*.mkv")),"first sealed clip")
        pulse.stop()
        settle(.5)
        stage("05-paused")
        paint("#ff00ff")
        pulse.play(2400)
        pulse.check_paused()
        paint("#00ff00")
        pulse.play(1200)
        click(bar,43,45)
        assert observe_recording()==session
        stage("06-resumed")
        bar=pause()
        click(bar,230,45)               # Stop and edit
        clip=window("剪辑录屏",680,541)
        pulse.stop()
        clips=sorted(session.glob("clip-*.mkv"))
        counts=[int(path.stem.split("-")[-1]) for path in clips]
        assert len(counts)==2 and min(counts)>=18,counts
        pulse.verify_clips(clips,counts,ff)
        clip_errors=[]
        for index,path in enumerate(clips):
            raw=ff("-i",path,"-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1")
            assert len(raw)==counts[index]*320*160*3
            clip_errors.append(check_pixels(f"clip{index+1}",raw,counts[index] if not index else 0))
        stage("07-editor")
        # The upper half of the ruler controls the playhead, not the handles.
        click(clip,300,355)
        key("Home","Right","Right","Right")
        click(clip,62,402)              # Keep from frame index 3
        click(clip,355,355)
        key("End","Left","Left","Left","Left")
        click(clip,168,402)             # Inclusive end, omit four frames
        settle(.8)
        stage("08-trimmed")
        click(clip,603,506)

        def chooser():
            info=state()
            return any(w[5]=="导出录屏" and w[:5]==info["focus"] for w in info["windows"])
        wait(chooser,"native export chooser")
        settle(.8)
        stage("09-save")
        # The fresh profile has no previous destination. Use its local
        # default directory and type the filename into the save entry.
        seat.send("key","Control_L",True)
        try:
            key("l","a")
        finally:
            seat.send("key","Control_L",False)
        key("e","d","i","t","e","d","period","m","p","4")
        stage("10-destination")
        key("Return")
        wait(lambda:not session.exists(),"export cleanup",26)
        sink,=list(Path.home().rglob("edited.mp4"))
        # The session directory is removed before Mutter drops the mapped
        # editor. Wait for the actual close, independently of file cleanup.
        wait(lambda:not visible("剪辑录屏"),"editor closed after export",5)
        frames=sum(counts)-7
        cut=counts[0]-3
        video=ff("-i",sink,"-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1")
        stride=320*160*3
        assert len(video)==frames*stride,(counts,frames,len(video)/stride)
        blue,green=video[:stride*cut],video[stride*cut:]
        peak=max(max(blue[0::3]),max(blue[1::3]),255-min(blue[2::3]),
                 max(green[0::3]),255-min(green[1::3]),max(green[2::3]))
        assert check_pixels("export",video,cut)==peak
        clip_peak=max(peak,*clip_errors)
        print("::notice title=GNOME recording pixels::",counts,frames,cut,peak,clip_errors)
        assert clip_peak<=12,(peak,clip_errors)
        pcm=array("h",ff("-i",sink,"-map","0:a:0","-ar","48000","-ac","1","-f","s16le","pipe:1"))
        assert abs(len(pcm)-frames*4000)<=1024,len(pcm)
        pulse.verify_export(pcm,cut)
        return dict(entry="--capture, Screenshot, drag, G, ScreenCast, Enter",clips=counts,trim=[3,4],frames=frames,
                    cut=cut,peak=peak,samples=len(pcm),sha256=hashlib.sha256(sink.read_bytes()).hexdigest())

    return inspect()

"""Drive the unmodified X11 portable workbench, recording controller and editor."""
from array import array
import hashlib
import os
from pathlib import Path
import re
import subprocess as sp
import time

from PIL import ImageGrab
from linux_missing_encoder import visible_window


def exercise(app,pulse,running,out):
    root=Path.cwd()
    assert root.name in {"editor","mix"} and root.parent.name.startswith("flypin-offline-")
    mixed=root.name=="mix"
    assert os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.geteuid()!=0
    assert app.resolve(strict=True)==root/"中文 空格便携版/flypin" and not (app/"env/data").exists()
    assert Path(os.environ["XDG_RUNTIME_DIR"])==root/"runtime" and not os.getenv("WAYLAND_DISPLAY")
    assert not Path("/proc/net/route").read_text().splitlines()[1:]
    env=dict(pulse.env,GSETTINGS_BACKEND="memory",GTK_USE_PORTAL="0")
    # Exercise the actual device chooser, not a value inherited from the test.
    del env["FLYPIN_RECORD_OUTPUT_ID"]
    (Path(env["PATH"])/"pacat").symlink_to("/usr/bin/pacat")
    sink=Path.home()/"edited.mp4"
    tools=app/"env/bin/ffmpeg"
    scratch=app/"env/temp"
    trace=[]
    editor=None

    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],text=True,timeout=6).strip()

    def wait(predicate,label,seconds=14):
        end=time.monotonic()+seconds
        while time.monotonic()<end:
            if editor is not None:
                assert editor.poll() is None,(label,editor.returncode)
            value=predicate()
            if value:
                return value
            time.sleep(.085)
        raise TimeoutError(label)

    def screen():
        return ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).convert("RGB")

    def stage(name):
        print("X11 editor:",name,flush=True)
        trace.append(name)
        screen().save(out/(name+".png"))

    def window(title,width,height):
        handle,=wait(lambda:visible_window(title),title,22)
        time.sleep(.55)
        # Absolute client origin, excluding the WM frame and title bar.
        detail=sp.check_output(["xwininfo","-id",handle],text=True,timeout=3)
        def field(key):
            return int(re.search(key+r":\s+(-?\d+)",detail)[1])
        x,y=field("Absolute upper-left X"),field("Absolute upper-left Y")
        actual=field("Width"),field("Height")
        print(title,handle,x,y,actual,flush=True)
        assert actual==(width,height),(title,actual)
        return x,y

    def click(origin,x,y):
        xd("mousemove",origin[0]+x,origin[1]+y,"sleep",".12","click","1")
        time.sleep(.3)

    def key(*keys):
        xd("key","--clearmodifiers","--delay",110,*keys)
        time.sleep(.35)

    def paint(color):
        sp.run(["xsetroot","-solid",color],check=True,timeout=4)
        time.sleep(.35)
        block=screen().crop((140,100,460,260))
        assert block.getcolors(2)==[(320*160,tuple(bytes.fromhex(color[1:])))],(color,block.getcolors(2))

    def ff(*args):
        return sp.check_output([tools,"-v","error","-nostdin","-xerror",*args],env=env,timeout=18)

    def observe_recording():
        streams=wait(pulse.recording_streams,"live audio",12)
        pid=int(streams[0]["properties"]["application.process.id"])
        assert Path(f"/proc/{pid}/exe").resolve()==app/"env/recorder/FlyPin.Recording"
        args=Path(f"/proc/{pid}/cmdline").read_bytes().split(b"\0")
        assert all(arg in args for arg in (b"--selected-audio",b"--mix" if mixed else b"--monitor",b"--x11")),args
        pending,=wait(lambda:list(scratch.glob(".FlyPin-*/pending-*.part.mkv")),"live FFV1")
        time.sleep(2.1)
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
        if mixed:
            click(opts,44,111)          # Microphone label
            click(opts,315,111)
            key("Down","Return")
        stage("03-selected")
        pulse.play(600)
        click(opts,360,365)
        bar=window("FlyPin · 录屏",446,192)
        session=observe_recording()
        stage("04-live")
        click(bar,43,45)
        wait(lambda:list(session.glob("clip-*.mkv")),"first sealed clip")
        pulse.stop()
        time.sleep(.5)
        stage("05-paused")
        paint("#ff00ff")
        pulse.play(2400)
        pulse.check_paused()
        paint("#00ff00")
        pulse.play(1200)
        click(bar,43,45)
        assert observe_recording()==session
        stage("06-resumed")
        click(bar,230,45)               # Stop and edit
        clip=window("剪辑录屏",680,541)
        pulse.stop()
        clips=sorted(session.glob("clip-*.mkv"))
        counts=[int(path.stem.split("-")[-1]) for path in clips]
        assert len(counts)==2 and min(counts)>=18,counts
        pulse.verify_clips(clips,counts,ff)
        stage("07-editor")
        # The upper half of the ruler controls the playhead, not the handles.
        click(clip,300,355)
        key("Home","Right","Right","Right")
        click(clip,62,402)              # Keep from frame index 3
        click(clip,355,355)
        key("End","Left","Left","Left","Left")
        click(clip,168,402)             # Inclusive end, omit four frames
        time.sleep(.8)
        stage("08-trimmed")
        click(clip,603,506)
        wait(lambda:"导出录屏" in sp.check_output(["xwininfo","-root","-tree"],text=True,timeout=3),
             "native save chooser")
        time.sleep(.8)
        stage("09-save")
        key("ctrl+l")
        key("ctrl+a")
        xd("type","--clearmodifiers","--delay",14,str(sink))
        time.sleep(.65)
        stage("10-destination")
        key("Return")
        wait(lambda:sink.is_file() and not session.exists(),"export and cleanup",25)
        assert not visible_window("剪辑录屏")
        frames=sum(counts)-7
        cut=counts[0]-3
        video=ff("-i",sink,"-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1")
        stride=320*160*3
        assert len(video)==frames*stride,(counts,frames,len(video)/stride)
        blue,green=video[:stride*cut],video[stride*cut:]
        peak=max(max(blue[0::3]),max(blue[1::3]),255-min(blue[2::3]),
                 max(green[0::3]),255-min(green[1::3]),max(green[2::3]))
        assert peak<=12,peak
        pcm=array("h",ff("-i",sink,"-map","0:a:0","-ar","48000","-ac","1","-f","s16le","pipe:1"))
        assert abs(len(pcm)-frames*4000)<=1024,len(pcm)
        pulse.verify_export(pcm,cut)
        return dict(entry="--capture, drag, G",stages=trace,clips=counts,trim=[3,4],frames=frames,
                    cut=cut,peak=peak,samples=len(pcm),sha256=hashlib.sha256(sink.read_bytes()).hexdigest())

    with running(["openbox","--sm-disable"]) as wm:
        wait(lambda:"window id #" in sp.check_output(["xprop","-root","_NET_SUPPORTING_WM_CHECK"],text=True),
             "private Openbox")
        assert wm.poll() is None
        time.sleep(.4)
        paint("#0000ff")
        with running([app/"FlyPin.Save","--capture"],env=env) as editor:
            try:
                picker,=wait(lambda:visible_window("选择截图区域"),"screenshot picker",22)
                time.sleep(.85)
                xd("windowfocus",picker,"mousemove","140","100","sleep",".2","mousedown","1",
                   "sleep",".15","mousemove","300","180","sleep",".15","mousemove","460","260",
                   "sleep",".15","mouseup","1")
                time.sleep(.55)
                stage("01-drag")
                key("g")
                return inspect()
            except Exception:
                stage("editor-failure")
                (out/"editor-windows.txt").write_bytes(sp.check_output(["xwininfo","-root","-tree"]))
                print("Session files:",[p.name for p in scratch.rglob("*")][:15],flush=True)
                raise

"""Check the real shared-screen pause command in the private Weston test seat."""
from pathlib import Path
import subprocess
from PIL import Image
import numpy as np
from wayland_ink_input import save_portal,locate


def check_monitor(source,out,bus,root,cast,origin,actions,cx,cy,move,key,click,wait,settle,snap,observed,xd=None):
    hint, = [s for s in observed() if s.startswith("monitor hint ")]
    assert "重新打开 FlyPin" in hint and "截图快捷键" not in hint,hint
    reopen=hasattr(origin,"unbind_capture")
    if reopen:
        assert not xd and Path.cwd()==Path.home()/"FlyPin"
        origin.unbind_capture()
        settle(.4)
    movie=Path.home()/"monitor.mp4"
    chooser=save_portal(bus,root,movie)
    click(cx,cy-52)
    click(cx+143,cy)
    wait(lambda:chooser,"quick destination")
    assert chooser==["SaveFile"]
    if xd:
        from wayland_monitor_ink import Overlay
        overlay=Overlay(out,origin,move,xd,click,wait,settle,snap,observed)
    for n in (1,2):
        move(1380,830)
        wait(lambda:any(s.startswith(f"monitor hidden {n} ") for s in observed()),"hidden with pause bound",18)
        if xd and n==1 and overlay.secondary:
            overlay.place_receiver()
        wait(lambda:origin.is_active(),"GTK can receive F1")
        settle(1.35)
        if xd:
            overlay.hidden()
        assert "Close" not in cast and not movie.exists()
        if reopen:
            assert not any(s.startswith(f"monitor paused {n} ") for s in observed())
            subprocess.run(["./FlyPin.Save"],timeout=9,check=True)
        else:
            key("F1")
        wait(lambda:any(s.startswith((f"monitor paused {n} ","monitor error ")) for s in observed()),"paused after reopen" if reopen else "paused after F1",12)
        assert not any(s.startswith("monitor error ") for s in observed()),observed()[-6:]
        assert actions.count("F1")==(1 if reopen else n+1),actions
        left,top=locate(out,"bar","pause"+str(n),snap,settle)
        if xd:
            overlay.toolbar(n,(left,top))
        if n==1:
            source.update(Image.new("RGB",source.size,"magenta"))
            wait(lambda:source.sent>=6,"magenta while paused")
            if xd:
                left,top=overlay.draw()
            source.update(Image.new("RGB",source.size,"blue"))
            wait(lambda:source.sent>=6,"second clip source")
        button="pause" if n==1 else "save"
        point=[s.split()[3:5] for s in observed() if s.startswith("monitor action "+button+" ")]
        assert len(point)==n,point
        click(left+int(point[-1][0]),top+int(point[-1][1]))
    wait(lambda:movie.exists() and "Close" in cast,"MP4 and grant release",23)
    raw=subprocess.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",movie,"-an",
                                 "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    frames=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
    if xd:
        return overlay.verify(movie,frames)
    green=np.abs(frames.astype(np.int16)-[0,255,0]).max(axis=(1,2,3))
    blue=np.abs(frames.astype(np.int16)-[0,0,255]).max(axis=(1,2,3))
    cut=int((green<=12).sum())
    peak=int(np.minimum(green,blue).max())
    assert cut>=6 and len(frames)-cut>=6 and np.all(green[:cut]<=12) and np.all(blue[cut:]<=12),(
        "unexpected colors",green.tolist(),blue.tolist())
    method="second launch x2 after unbinding capture" if reopen else "GTK F1 x2"
    return (f"F09-09 private monitor grant, hidden twice, {method} restores 446x192 toolbar, "
            f"MP4 green {cut} + blue {len(frames)-cut} frames, RGB peak={peak}, no paused magenta, released")

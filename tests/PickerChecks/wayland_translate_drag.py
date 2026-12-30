"""Real Wayland translation input on disposable nested Weston plus offline replies."""
from pathlib import Path
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time


def interact(case,out,win):
    import cv2
    import numpy as np
    cv2.setNumThreads(1)
    work = out/"work"

    def xd(*args):
        return sp.check_output(["xdotool",*map(str,args)],text=True,timeout=4).strip()

    g = dict(s.split("=") for s in xd("getwindowgeometry","--shell",win).splitlines())
    x,y,w,h = (int(g[k]) for k in ("X","Y","WIDTH","HEIGHT"))
    assert (w,h)==(1600,1000)
    xd("windowfocus","--sync",win)

    def away():
        xd("mousemove",x+w-5,y+h-5)
        time.sleep(.16)

    def snap(name):
        temp = out/"frame.png"
        sp.run(["scrot","-o",temp],check=True,timeout=3)
        frame = cv2.imread(str(temp))[y:y+h,x:x+w]
        assert frame.shape[:2]==(h,w)
        cv2.imwrite(str(out/(name+".png")),frame)
        return frame

    def locate(step,label):
        # Compare the application's own visual to the real compositor frame.
        # Remove translucent shadows, preserve the text, icons and background.
        ref = cv2.imread(str(work/("reference-"+step+".png")))
        height,width = ref.shape[:2]
        pad = 14 if step=="drag" else 2
        patch = ref[pad:height-pad,pad:width-pad]
        assert patch.std()>2 and width<=w and height<=h,(step,width,height,patch.std())
        for _ in range(8):
            screen = snap(label)
            heat = cv2.matchTemplate(screen,patch,cv2.TM_CCOEFF_NORMED)
            _,score,_,(px,py) = cv2.minMaxLoc(heat)
            seen = screen[py:py+patch.shape[0],px:px+patch.shape[1]]
            agreement = np.mean(cv2.absdiff(patch,seen).max(axis=2)<=8)
            if score>.72 and agreement>.78:
                print(label,px-pad,py-pad,width,height,round(score,3),round(agreement,3),flush=True)
                return px-pad,py-pad,width,height
            time.sleep(.12)
        raise AssertionError((label,"not visible",width,height,px-pad,py-pad,score,agreement))

    def move_pin(box,cx,cy):
        left,top,width,height = box
        sx = 1 if left+width+80<w else -1
        sy = 1 if top+height+50<h else -1
        xx,yy = x+left+cx,y+top+cy
        xd("mousemove",xx,yy,"sleep",".12","mousedown",1)
        try:
            time.sleep(.15)
            for i in range(1,7):
                xd("mousemove",xx+sx*i*12,yy+sy*i*7)
                time.sleep(.07)
        finally:
            xd("mouseup",1)
        away()
        after = locate("drag","moved")
        dx,dy = after[0]-left,after[1]-top
        assert 48<=sx*dx<=74 and 28<=sy*dy<=44 and after[2:]==box[2:],(box,after,dx,dy)
        xd("mousemove",x+15,y+45)
        time.sleep(.38)
        assert locate("drag","released")==after,"translation moved after button release"
        return f"native drag ({left},{top}) moved by ({dx},{dy}), stable after release"

    # This process alone sees Xvfb. The selection, progress and pin under
    # test are normal Avalonia.Wayland windows with no DISPLAY.
    away()
    env = dict(os.environ,WAYLAND_DISPLAY="flypin-check")
    env.pop("DISPLAY")
    app = sp.Popen(["./FlyPin.Save",work],env=env)
    detail = "cancel while pending"
    try:
        for step in (["translate","cancel"] if case=="cancel" else ["translate","progress","drag"]):
            until = time.monotonic()+10
            req = work/("request-"+step)
            while not req.is_file():
                assert app.poll() is None and time.monotonic()<until,("waiting for",step,app.poll())
                time.sleep(.03)
            cx,cy = map(int,req.read_text().split())
            away()
            box = locate(step,step)
            left,top,width,height = box
            if step!="progress":
                assert 0<cx<width and 0<cy<height,(step,box,cx,cy)
                if step=="drag":
                    detail = move_pin(box,cx,cy)
                else:
                    xd("mousemove",x+left+cx,y+top+cy,"sleep",".15","mousedown",1,"sleep",".12","mouseup",1)
                    time.sleep(.18)
            (work/("done-"+step)).touch()
        assert app.wait(timeout=9)==0,"translation assertions failed"
        assert (work/"checks.txt").read_text(encoding="utf-8").endswith("PASS\n")
        (out/"result.txt").write_text(detail+"\n")
    finally:
        if app.poll() is None:
            app.terminate()
            app.wait(timeout=4)


def seat(case,out):
    home = Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-translate-")
    assert Path.cwd()==home/"FlyPin" and "xvfb-run." in os.environ["XAUTHORITY"]
    cmd = ["weston","--backend=x11-backend.so","--width=1600","--height=1000",
           "--socket=flypin-check","--no-config","--idle-time=0"]
    with (out/"weston.log").open("wb") as log:
        compositor = sp.Popen(cmd,stdout=log,stderr=sp.STDOUT)
        try:
            for _ in range(90):
                assert compositor.poll() is None,"Weston exited"
                tree = sp.check_output(["xwininfo","-root","-tree"],timeout=3,text=True)
                win = re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
                if win and (home/"flypin-check").is_socket():
                    break
                time.sleep(.1)
            else:
                raise RuntimeError("Weston not ready")
            time.sleep(.5)
            interact(case,out,win[0])
        finally:
            if compositor.poll() is None:
                compositor.terminate()
                compositor.wait(timeout=5)


def run(binary,cases):
    assert binary.name=="FlyPin.Save" and cases and len(cases)==len(set(cases)) and set(cases)<={"move","cancel"}
    failed = []
    for case in cases:
        out = Path("artifacts/parity/wayland/translate-drag",case).resolve()
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-translate-",dir=os.environ["RUNNER_TEMP"]) as temp:
            app = Path(temp)/"FlyPin"
            shutil.copytree(binary.parent,app,ignore=shutil.ignore_patterns("env"))
            env = dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                       XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",GTK_USE_PORTAL="0",
                       NO_AT_BRIDGE="1",XDG_SESSION_TYPE="wayland",LIBGL_ALWAYS_SOFTWARE="1",
                       FLYPIN_TRANSLATE_DRAG=case,FLYPIN_CHECK_INCREMENT="translate-drag")
            for key in ("DISPLAY","WAYLAND_DISPLAY","WAYLAND_SOCKET","DBUS_SESSION_BUS_ADDRESS","XDG_CURRENT_DESKTOP"):
                env.pop(key,None)
            cmd = ["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                   "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",case,out]
            with (out/"seat.log").open("wb") as log:
                try:
                    code = sp.run(cmd,env=env,cwd=app,stdout=log,stderr=sp.STDOUT,timeout=55).returncode
                except sp.TimeoutExpired:
                    code = "timeout"
            if code:
                failed.append(case)
                lines = (out/"seat.log").read_text(errors="replace").splitlines()
                errors = [s for s in lines if "Exception" in s or "Error:" in s or
                          s.startswith(("translate ","progress ","cancel ","drag ","moved ","released "))]
                checks = out/"work/checks.txt"
                if checks.exists():
                    errors.extend(s for s in checks.read_text().splitlines() if "target=" in s)
                print(f"::error title=Wayland translate::{case} exit {code} "+" / ".join(errors+lines[-3:])[:1050])
            else:
                detail = (out/"result.txt").read_text().strip()
                checks = (out/"work/checks.txt").read_text(encoding="utf-8").splitlines()
                print(f"::notice title=Wayland translate::{case} {detail} "+" / ".join(checks))
    return bool(failed)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"):
        sys.exit("Requires a private GitHub-hosted Linux desktop")
    if sys.argv[1]=="--seat":
        assert sys.argv[2] in ("move","cancel")
        seat(sys.argv[2],Path(sys.argv[3]))
    else:
        sys.exit(run(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:]))

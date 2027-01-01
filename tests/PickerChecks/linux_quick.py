"""F03-20: click the actual short-lived notice and read Thunar's selection."""
import ast
import os
import shutil
import subprocess as sp
import time

import cv2
import gi
gi.require_version("Atspi","2.0")
from gi.repository import Atspi, GLib
from PIL import Image
import wayland_gnome_input as shell


def exercise_quick(backend,home,out,wait):
    os.environ["AT_SPI_BUS_ADDRESS"],=ast.literal_eval(sp.check_output(
        ["gdbus","call","--session","--dest","org.a11y.Bus","--object-path","/org/a11y/bus",
         "--method","org.a11y.Bus.GetAddress"],text=True,timeout=6))
    assert os.environ["AT_SPI_BUS_ADDRESS"].startswith("unix:")
    Atspi.init()
    app=home/"原 目录"
    folder=home/"Pictures"
    folder.mkdir(exist_ok=True)
    target=folder/"中文, 目标.png"
    other=folder/"中文, 目标2.png"
    Image.new("RGB",(48,48),"red").save(other)
    cv2.setNumThreads(2)
    def screen(name):
        path=out/(name+".png")
        if backend=="wayland":
            shell.send("screen")
            shot=home/"weston-frame.png"
            shutil.copyfile(shot,path)
            shot.unlink()
        else:
            sp.run(["import","-window","root",path],timeout=4,check=True)
        return cv2.imread(str(path),cv2.IMREAD_GRAYSCALE)

    def children(node):
        for i in range(node.get_child_count()):
            child=node.get_child_at_index(i)
            if child is not None: yield child

    def selection(pid):
        while GLib.MainContext.default().iteration(False): pass
        pending=[a for a in children(Atspi.get_desktop(0)) if a.get_process_id()==pid]
        items=[]
        while pending:
            n=pending.pop()
            assert len(items)<2000
            state=n.get_state_set()
            label=n.get_name() or ""
            if label and state.contains(Atspi.StateType.SHOWING):
                items.append((n.get_role_name(),label,state.contains(Atspi.StateType.SELECTED)))
            pending.extend(children(n))
        (out/"thunar.txt").write_text(repr(items))
        correct=any(role=="frame" and folder.name in s for role,s,_ in items)
        labels=[s for role,s,selected in items if selected and s.endswith(".png")]
        # Thunar's icon view can be inaccessible. Its selection summary still
        # identifies a single selected file by name and size in that case.
        status=[s for role,s,_ in items if role in ("status bar","label") and
                target.name in s and len(s)>len(target.name)+5 and ("byte" in s or "KiB" in s)]
        if correct and (labels==[target.name] or (not labels and status)):
            return labels or status

    with (out/"thunar.log").open("wb") as log:
        manager=sp.Popen(["thunar","--daemon"],stdout=log,stderr=sp.STDOUT)
        client=None
        try:
            time.sleep(.9)
            def owns():
                assert manager.poll() is None,"Thunar not running"
                response=sp.check_output(["gdbus","call","--session","--dest","org.freedesktop.DBus",
                    "--object-path","/org/freedesktop/DBus","--method","org.freedesktop.DBus.GetConnectionUnixProcessID",
                    "org.freedesktop.FileManager1"],timeout=4,text=True)
                return response.strip()==f"(uint32 {manager.pid},)"
            assert owns(),"wrong FileManager1 owner"
            client=sp.Popen([app/"FlyPin.Save","quick"],cwd=app)
            def alive():
                assert client.poll() is None,("client failed",client.returncode)
                return True
            wait(lambda:alive() and (app/"retry.done").exists(),"retry",19)
            with Image.open(folder/"retry.png") as img:
                assert img.size==(204,110) and img.convert("RGB").getcolors()==[(22440,(0,128,0))]
            print(f"::notice title=F03-20 {backend}::retry used 22440 original green pixels after document changed, silent, editor hidden")
            screen("silent")
            assert not target.exists()
            (app/"begin").touch()
            wait(lambda:alive() and (app/"ready").exists(),"notice",6)
            assert (app/"ready").read_text()==str(target)
            needle=cv2.imread(str(app/"quick.png"),cv2.IMREAD_GRAYSCALE)
            h,w=needle.shape
            start=time.monotonic()
            while True:
                frame=screen("notice")
                score=cv2.matchTemplate(frame,needle[7:-7,7:-7],cv2.TM_CCOEFF_NORMED)
                _,peak,_,(x,y)=cv2.minMaxLoc(score)
                if peak>.76: break
                assert time.monotonic()-start<1.75,("popup match",peak)
                time.sleep(.04)
            x,y=x-7+w//2,y-7+h//2
            print("popup match",peak,x,y)
            if backend=="wayland":
                shell.drive("mousemove",x,y,"sleep",.12,"click",1)
            else:
                sp.run(["xdotool","mousemove",str(x),str(y),"sleep",".12","click","1"],timeout=3,check=True)
            time.sleep(1)
            selected=wait_for_selection(selection,manager.pid,out,alive)
            screen("selected")
            (app/"selected").touch()
            assert client.wait(timeout=6)==0 and (app/"done").exists()
            with Image.open(target) as img:
                assert img.size==(224,112) and img.convert("RGB").getcolors()==[(25088,(255,215,0))]
            print(f"::notice title=F03-20 {backend}::PASS popup match {peak:.3f}, one real click, Thunar selected {selected}, host hidden")
        finally:
            for p in (client,manager):
                if p and p.poll() is None:
                    p.terminate()
                    try: p.wait(timeout=3)
                    except sp.TimeoutExpired:
                        p.kill()
                        p.wait(timeout=4)


def wait_for_selection(read,pid,out,alive):
    end=time.monotonic()+6
    while time.monotonic()<end:
        alive()
        selected=read(pid)
        if selected: return selected
        time.sleep(.35)
    names=(out/"thunar.txt").read_text()
    raise AssertionError(("selection missing",names[:140],names[-430:]))

"""F05-18 hosted Windows source and same-title peer with independent resolution restoration."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess as sp
import sys
import time

sys.path.insert(0,str(Path(__file__).resolve().parent))
from windows_record_layout import u,require,preflight,change,restore

app=Path(os.environ["RUNNER_TEMP"])/"flypin-review"
exe=app/"FlyPin.Save.exe"


def exercise():
    import tkinter as tk
    original,expanded=preflight()
    require(exe.is_file() and not (app/"reviews").exists(),"Fresh hosted review build required")
    root=tk.Tk()
    peer=tk.Toplevel(root)
    for window in (root,peer):
        window.title("FlyPin test target")
        window.overrideredirect(True)
    root.geometry("320x220+100+120")
    root.configure(bg="#194da1")
    spot=tk.Frame(root,bg="#e63d23",borderwidth=0,highlightthickness=0)
    spot.place(x=51,y=41,width=37,height=25)
    peer.geometry("320x220+520+280")
    peer.configure(bg="#d807dc")
    u.GetAncestor.restype=c.c_void_p
    u.GetForegroundWindow.restype=c.c_void_p
    u.WindowFromPoint.restype=c.c_void_p

    def check_front(x,y,expected):
        # Tk child handles differ over the colored patch. Check their actual
        # native top-level owner before allowing the GDI request to proceed.
        for dx,dy in ((0,0),(189,0),(0,79),(189,79),(45,18),(95,40)):
            hit=u.WindowFromPoint(w.POINT(x+dx,y+dy))
            top=u.GetAncestor(c.c_void_p(hit),2)
            require(top==expected,f"Unexpected crop owner at {x+dx},{y+dy}: {top} expected {expected}")

    def raise_pair():
        # These two disposable HWNDs must be contiguous in front of the
        # runner shell. Leave the peer above the source even when they overlap.
        for hwnd in (source,other):
            require(u.SetWindowPos(c.c_void_p(hwnd),c.c_void_p(-1),0,0,0,0,0x13),
                    "Could not order fixture windows")
        settle(.15)

    def settle(seconds):
        deadline=time.monotonic()+seconds
        while time.monotonic()<deadline:
            root.update()
            time.sleep(.01)

    def handle(win):
        return u.GetAncestor(c.c_void_p(win.winfo_id()),2)

    def focus(x,y):
        peer.geometry(f"320x220+{x}+{y}")
        peer.lift()
        peer.focus_force()
        settle(.25)
        raise_pair()
        require(u.GetForegroundWindow()==other and handle(root)==source and handle(peer)==other,
                "Unexpected identity or foreground")

    settle(.45)
    source,other=handle(root),handle(peer)
    require(source and other and source!=other,"Expected two source windows")
    raise_pair()
    check_front(120,150,source)
    child=sp.Popen([exe,str(source),str(other)],cwd=app)
    try:
        deadline=time.monotonic()+55
        for cmd in ("move","cover","minimize","layout","restore"):
            request=app/(cmd+".request")
            while not request.exists() and child.poll() is None:
                require(time.monotonic()<deadline,"timeout awaiting "+cmd)
                settle(.025)
            if not request.exists():
                break
            if cmd=="move":
                root.configure(bg="#169c5b")
                root.geometry("320x220+520+280")
            if cmd=="minimize":
                u.ShowWindow(c.c_void_p(source),6)
                settle(.4)
                require(u.IsIconic(c.c_void_p(source)),"Fixture did not minimize")
            if cmd=="layout":
                u.ShowWindow(c.c_void_p(source),9)
                settle(.35)
                require(not u.IsIconic(c.c_void_p(source)),"Fixture did not restore")
                change(expanded)
            if cmd=="restore":
                restore(original)
                root.geometry("320x220+520+280")
            focus(520 if cmd=="cover" else 100,280 if cmd=="cover" else 120)
            if cmd in ("move","restore","cover"):
                check_front(540,310,other if cmd=="cover" else source)
            if cmd=="move":
                check_front(120,150,other)
            (app/(cmd+".done")).touch()
        while child.poll() is None:
            require(time.monotonic()<deadline,"timeout completing review")
            settle(.02)
        if (app/"results.txt").exists():
            for line in (app/"results.txt").read_text(encoding="utf8").splitlines():
                print("::notice title=Windows retake::"+line,flush=True)
        if (app/"failure.txt").exists():
            message=(app/"failure.txt").read_text(encoding="utf8").replace("\n"," / ")[:850]
            print("::error title=Windows retake::"+message,flush=True)
        require(child.returncode==0 and (app/"restore.done").exists(),f"Retake exit {child.returncode}")
    finally:
        if child.poll() is None:
            child.kill()
            child.wait(timeout=5)
        root.destroy()


if __name__=="__main__":
    if sys.argv[1:]==["--exercise"]:
        exercise()
    else:
        original,_=preflight()
        try:
            sp.run([sys.executable,"-I","-B","-X","utf8",str(Path(__file__).resolve()),"--exercise"],
                   check=True,timeout=75)
        finally:
            restore(original)
            print("::notice title=Windows review desktop::original display mode verified",original,flush=True)

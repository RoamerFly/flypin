"""GTK list and a nonresponsive GTK process on a private X11 desktop."""
import os
from pathlib import Path
import subprocess as sp
import sys
import time

from x11_scroll_pointer import tray


def main():
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert Path.cwd()==Path.home()/"FlyPin" and Path.home().parent==Path(os.environ["RUNNER_TEMP"])
    assert "xvfb-run." in os.environ["XAUTHORITY"] and not os.getenv("WAYLAND_DISPLAY")
    import gi
    gi.require_version("Gtk","3.0")
    from gi.repository import Gtk,GLib
    slow=len(sys.argv)>1
    rowlist=Gtk.ListBox()
    rows=[]
    for i in range(5):
        row=Gtk.ListBoxRow()
        row.set_size_request(440,76)
        row.add(Gtk.Label(label=f"Sample {i}"))
        rowlist.add(row)
        rows.append(row)
    win=Gtk.Window()
    win.set_decorated(False)
    win.move(1100 if slow else 150,180)
    win.add(rowlist)
    win.show_all()
    if slow:
        def block():
            if Path("block").exists():
                Path("blocked").touch()
                time.sleep(6)
                return False
            return True
        GLib.timeout_add(20,block)
        Gtk.main()
        return
    bus,icons=tray()
    log=Path("scroll-state.txt")
    def state():
        return (log.read_text().splitlines() or ["-"])[-1] if log.exists() else "-"
    def wait(predicate,label,duration=12):
        end=time.monotonic()+duration
        while True:
            while GLib.MainContext.default().iteration(False): pass
            if predicate(): return
            assert time.monotonic()<end,(label,state())
            time.sleep(.015)
    def settle(t):
        end=time.monotonic()+t
        wait(lambda:time.monotonic()>end,"settle")
    def xd(*args):
        sp.run(["xdotool",*map(str,args)],check=True,timeout=5)
    def hover(i):
        y=180+i*76
        xd("mousemove",220,y+35)
        wait(lambda:state().startswith(f"hover 150 {y} 440 76 元素吸附") and "native=0" not in state(),"row "+str(i))
    helper=sp.Popen([sys.executable,__file__,"slow"])
    app=sp.Popen(["./FlyPin.Save"])
    try:
        wait(lambda:icons and state()=="resident","tray")
        settle(.8)
        assert win.get_position()==(150,180) and win.get_size()==(440,380),(win.get_position(),win.get_size())
        xd("mousemove",830,620,"key","F1")
        wait(lambda:state()!="resident","picker")
        settle(.45)
        hover(1)
        print("::notice title=AT-SPI list::"+state())
        Path("block").touch()
        wait(Path("blocked").exists,"unresponsive window")
        xd("mousemove",1170,218)
        wait(lambda:state().startswith("hover 1100 ") and "pending=-1" not in state(),"pending query",2)
        settle(.17)
        xd("mousemove",220,290,"sleep",.03,"mousemove",1170,380,"sleep",.035,"mousemove",220,445)
        hover(3)
        xd("key","F2")
        wait(lambda:state().startswith("hover 150 180 440 380 整窗"),"F2 window",2)
        xd("key","F2")
        hover(3)
        settle(1.8)
        assert state().startswith("hover 150 408 440 76 元素吸附"),state()
        xd("mousemove",1170,330,"sleep",.15,"key","Escape")
        wait(lambda:state()=="resident","cancel",1.2)
        print("::notice title=F01-38::AT-SPI list, blocked process, rapid crossings, F2 round trip, stale replies excluded and Escape.")
        settle(4.4)
        xd("mousemove",830,620,"key","F1")
        wait(lambda:state()!="resident","second picker")
        settle(.5)
        hover(2)
        xd("click",1)
        wait(lambda:state()=="toolbar 150 332 440 76","row click")
        print("::notice title=F01-06::Native list row 440x76 highlight and click exact")
    finally:
        if log.exists():
            (Path(os.environ["FLYPIN_DUAL_OUTPUT"])/"snap.txt").write_bytes(log.read_bytes())
            print("::notice title=Snap trace::"+" / ".join(log.read_text().splitlines())[-1200:])
        for process in [helper,app]:
            if process.poll() is None: process.terminate()
            process.wait(timeout=5)


if __name__=="__main__":
    try: main()
    except Exception as e:
        print("::error title=Native list::"+repr(e)[:400])
        raise

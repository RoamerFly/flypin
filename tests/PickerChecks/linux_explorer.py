"""F10-21. A real Thunar menu on an isolated X11 or GNOME Wayland desktop."""
import ast
from contextlib import ExitStack
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

import gi
gi.require_version("Atspi","2.0")
from gi.repository import Atspi, GLib, Gio
from PIL import Image
import wayland_gnome_input as shell

name="中文 置顶 100%.png"
label="FlyPin · 置顶图片"
entry="app.flypin.desktop.open-image.desktop"
script=Path(__file__).resolve()

def note(text,level="notice"):
    text=str(text).replace("%","%25").replace("\n"," / ").replace("\r"," ")[:810]
    print(f"::{level} title=F10-21 {backend}::{text}",flush=True)

def supervise(binary):
    out=Path.cwd()/"artifacts/parity"/backend/"file-action"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-weston-",dir=os.environ["RUNNER_TEMP"]) as temp:
        home=Path(temp)
        app=home/"FlyPin"
        shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
        (home/"data").mkdir()
        env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                 XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",GDK_BACKEND=backend,
                 XDG_SESSION_TYPE=backend,GTK_USE_PORTAL="0",LIBGL_ALWAYS_SOFTWARE="1",
                 LANG="C.UTF-8",LC_ALL="C.UTF-8",GSETTINGS_BACKEND="memory")
        for k in list(env):
            if k.startswith(("WAYLAND_","DBUS_","AT_SPI_")) or k in ("DISPLAY","NO_AT_BRIDGE","XDG_CURRENT_DESKTOP"):
                env.pop(k)
        if backend=="legacy":
            sp.run([app/"FlyPin.Save","--check-old-action"],env=env,cwd=app,timeout=15,check=True)
            note("PASS old editor %f and %F preserved, dedicated --pin-file withdraws independently, custom conflict refused")
            return
        args=["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
              "dbus-run-session","--",sys.executable,"-Bu",script,"--seat",backend,out]
        with (out/"seat.log").open("wb") as log:
            code=sp.run(args,cwd=app,env=env,stdout=log,stderr=sp.STDOUT,timeout=100).returncode
        print((out/"seat.log").read_text(errors="replace"),flush=True)
        if code:
            if (out/"gnome.log").exists():
                shell.report(out,"file-action")
            for f in ("thunar.log","events.txt"):
                if (out/f).exists():
                    note(f+" "+(out/f).read_text(errors="replace")[-670:])
            raise RuntimeError(f"seat exit {code}")

def run(stack,out):
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-weston-")
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and Path.cwd()==home/"FlyPin"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DBUS_SESSION_BUS_ADDRESS"]
    events=Path.cwd()/"events.txt"
    source=home/"Pictures"/name
    source.parent.mkdir()
    image=Image.new("RGB",(316,178))
    for i,rgb in enumerate(((38,93,152),(204,84,48),(65,167,119),(227,184,61))):
        x,y=i%2*158,i//2*89
        image.paste(rgb,(x,y,x+158,y+89))
    image.save(source)
    original=source.read_bytes()

    def launch(log,args,env=None):
        stream=stack.enter_context((out/(log+".log")).open("ab"))
        proc=sp.Popen(args,env=env,stdout=stream,stderr=sp.STDOUT)
        def stop():
            if proc.poll() is None:
                proc.terminate()
                try: proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=4)
        stack.callback(stop)
        return proc

    def wait(test,desc,timeout=12):
        end=time.monotonic()+timeout
        while time.monotonic()<end:
            while GLib.MainContext.default().iteration(False):
                pass
            result=test()
            if result: return result
            time.sleep(.16)
        raise TimeoutError(desc)

    if backend=="wayland":
        host=shell.profile(dict(os.environ),out)
        observer=home/"data/gnome-shell/extensions/capture-observer@flypin/extension.js"
        text=observer.read_text()
        assert "'F1','F6'" in text
        observer.write_text(text.replace("'F1','F6'","'Menu','F1','F6'"))
        gnome=launch("gnome",["gnome-shell","--headless","--virtual-monitor=1600x1000@60","--wayland",
                              "--no-x11","--wayland-display=flypin-test"],host)
        wait(lambda:gnome.poll() is None and (home/"flypin-test").is_socket() and
             (out/"shell-ready").is_file(),"GNOME not ready",22)
        del os.environ["DISPLAY"]
        os.environ["WAYLAND_DISPLAY"]="flypin-test"
    else:
        launch("openbox",["openbox","--sm-disable"])
        time.sleep(.7)
    os.environ["AT_SPI_BUS_ADDRESS"],=ast.literal_eval(sp.check_output(
        ["gdbus","call","--session","--dest","org.a11y.Bus","--object-path","/org/a11y/bus",
         "--method","org.a11y.Bus.GetAddress"],text=True,timeout=6))
    assert os.environ["AT_SPI_BUS_ADDRESS"].startswith("unix:")
    Atspi.init()
    path=home/"data/applications"/entry
    executable=Path.cwd()/"FlyPin.Save"
    expectedBackend="Avalonia.Wayland" if backend=="wayland" else "Avalonia.X11"
    def set_entry(enabled):
        sp.run([executable,"--enable" if enabled else "--disable"],check=True,timeout=10)
        assert path.exists()==enabled
        if enabled:
            sp.run(["desktop-file-validate",path],check=True)
            assert "--pin-file %F" in path.read_text()
            shutil.copyfile(path,out/"association.txt")
        def offered():
            return [a.get_name() for a in Gio.AppInfo.get_all_for_type("image/png") if a.get_id()==entry]
        wait(lambda:offered()==([label] if enabled else []),"GIO registration")
        note(f"owned desktop action enabled={enabled}, GIO image/png {offered()}")

    def menu(enabled):
        assert list(source.parent.iterdir())==[source]
        proc=launch("thunar",["thunar",source.parent])
        def roots():
            desktop=Atspi.get_desktop(0)
            return [a for a in children(desktop) if a.get_process_id()==proc.pid]
        def children(n):
            for i in range(n.get_child_count()):
                child=n.get_child_at_index(i)
                if child is not None: yield child
        def scan():
            pending=roots()
            items=[]
            while pending:
                node=pending.pop()
                assert len(items)<2000
                items.append(node)
                pending.extend(children(node))
            return items
        def active():
            assert proc.poll() is None,("Thunar exited",proc.returncode)
            return roots()
        wait(active,"Thunar accessibility tree")
        time.sleep(1.4)
        def visible(n):
            states=n.get_state_set()
            return states.contains(Atspi.StateType.SHOWING) and states.contains(Atspi.StateType.VISIBLE)
        def labels(nodes):
            return [item.get_name() for item in nodes if visible(item) and item.get_name()]
        frames=[w for w in scan() if w.get_role()==Atspi.Role.FRAME and visible(w)]
        assert len(frames)==1 and "Pictures" in frames[0].get_name(),str(labels(frames))
        if backend=="x11":
            def xd(*args):
                return sp.check_output(["xdotool",*map(str,args)],timeout=5,text=True).strip()
            wid,=xd("search","--all","--onlyvisible","--pid",proc.pid,"--name","Pictures").splitlines()
            xd("windowactivate","--sync",wid)
            time.sleep(.45)
            assert xd("getwindowpid",xd("getactivewindow"))==str(proc.pid)
            xd("key","--clearmodifiers","ctrl+a")
            time.sleep(.45)
            before=labels(scan())
            note("selected "+str([s for s in before if name in s or "634 bytes" in s]))
            assert any(name in s for s in before), "expected selected Chinese image"
            xd("key","--clearmodifiers","shift+F10")
        else:
            shell.drive("key","--delay",100,"Home")
            time.sleep(.3)
            shell.drive("key","--delay",100,"Menu")
        time.sleep(.85)
        nodes=scan()
        names=labels(nodes)
        (out/f"menu-{enabled}.txt").write_text("\n".join(names))
        menuitems=[n for n in nodes if n.get_role() in (Atspi.Role.MENU,Atspi.Role.MENU_ITEM)
                   and n.get_name() and visible(n)]
        note(f"Thunar enabled={enabled}, menu "+str([n.get_name() for n in menuitems][:28]))
        assert any("Open" in n.get_name() for n in menuitems), "missing file menu"
        hits=[n for n in nodes if label in (n.get_name() or "")]
        assert bool(hits)==enabled,("Thunar action mismatch",[(n.get_name(),visible(n)) for n in hits])
        if enabled:
            def activate(n):
                assert n.get_process_id()==proc.pid and visible(n) and n.get_state_set().contains(Atspi.StateType.ENABLED)
                a=n.get_action_iface()
                assert a and a.get_n_actions()==1 and a.do_action(0), "Thunar action failed"
            if not any(visible(n) for n in hits):
                sub,=[n for n in menuitems if n.get_name()=="Open With"]
                activate(sub)
                time.sleep(.55)
            item,=[n for n in scan() if visible(n) and label in (n.get_name() or "")]
            activate(item)
            note("AT-SPI activated unique visible Thunar image pin command")
        else:
            assert not hits
        return proc

    set_entry(True)
    try:
        proc=menu(True)
        def lines():
            return events.read_text().splitlines() if events.is_file() else []
        expected=f"pinned 56248 hidden=True empty=True documents=0 default=False backend={expectedBackend}"
        wait(lambda:any(v.startswith("pinned") for v in lines()),"one topmost pin")
        time.sleep(.45)
        before=lines()
        assert len(before)==3 and before[0].startswith("launch ") and before[1:]==["pin",expected],before
        note(expected)
        Path("open-internal").touch()
        wait(lambda:any(v.startswith("opened") for v in lines()),"internal image open")
        assert lines()==before+["workbench","opened 56248 pins=1 documents=0"],lines()
        assert original==source.read_bytes()
        note("internal OpenImageAsync matched all 56248 pixels, one pin retained, 0 extra documents")
        proc.terminate()
        proc.wait(timeout=4)
    finally:
        if events.exists(): shutil.copyfile(events,out/"events.txt")
        set_entry(False)
    menu(False)
    note("PASS real Thunar menu action removed, ordinary open unchanged, private profile")

if __name__=="__main__":
    assert __debug__ and sys.platform=="linux" and os.geteuid()!=0
    assert os.environ["GITHUB_ACTIONS"]=="true" and os.environ["RUNNER_ENVIRONMENT"]=="github-hosted"
    backend=sys.argv[2]
    assert backend in ("x11","wayland","legacy")
    try:
        if sys.argv[1]=="--seat":
            with ExitStack() as stack:
                run(stack,Path(sys.argv[3]))
        else:
            supervise(Path(sys.argv[1]).resolve(strict=True))
    except Exception as e:
        note(f"{type(e).__name__} {e}","error")
        raise

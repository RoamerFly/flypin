"""F04-34. Real Mutter RecordWindow stream, one private ScreenCast grant."""
from contextlib import ExitStack
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def launch(binary,modes):
    assert modes and set(modes)<={"minimize","replace"}
    failed=[]
    for mode in modes:
        out=Path.cwd()/"artifacts/parity/wayland-input"/("mutter-"+mode)
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-mutter-",dir=os.environ["RUNNER_TEMP"]) as tmp:
            home=Path(tmp)
            app=home/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            (app/"env/bin").mkdir(parents=True)
            shutil.copy2(binary/"libflypin-portal.so",app/"env/bin")
            env=dict(os.environ,HOME=tmp,XDG_RUNTIME_DIR=tmp,XDG_CONFIG_HOME=tmp+"/config",
                XDG_DATA_HOME=tmp+"/data",XDG_CACHE_HOME=tmp+"/cache",LIBGL_ALWAYS_SOFTWARE="1",
                LANG="C.UTF-8",XDG_SESSION_TYPE="wayland",GTK_USE_PORTAL="0",NO_AT_BRIDGE="1",
                GSETTINGS_BACKEND="memory")
            for k in list(env):
                if k.startswith(("DBUS_","PIPEWIRE_","WAYLAND_","PULSE_")) or k in ("DISPLAY","XAUTHORITY","XDG_CURRENT_DESKTOP"):
                    env.pop(k)
            run=sp.run(["dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),
                        "--seat",mode,out],cwd=app,env=env,timeout=103)
            if run.returncode:
                failed.append(mode)
    if failed: raise RuntimeError("GNOME live "+str(failed))


def seat(stack,mode,out):
    home=Path.home()
    assert home==Path(os.environ["XDG_RUNTIME_DIR"]) and home.parent==Path(os.environ["RUNNER_TEMP"])
    assert home.name.startswith("flypin-mutter-") and Path.cwd()==home/"FlyPin" and "DISPLAY" not in os.environ
    ext=home/"data/gnome-shell/extensions/observer@flypin"
    ext.mkdir(parents=True)
    shutil.copy2(Path(__file__).with_suffix(".js"),ext/"extension.js")
    (ext/"metadata.json").write_text('{"uuid":"observer@flypin","name":"Private live observer","description":"Private GTK","shell-version":["46"]}')
    schema=home/"schemas"
    shutil.copytree("/usr/share/glib-2.0/schemas",schema)
    (schema/"99_live.gschema.override").write_text("""[org.gnome.shell]
enabled-extensions=['observer@flypin']
disable-user-extensions=false
welcome-dialog-last-shown-version='99.0'
[org.gnome.desktop.interface]
enable-animations=false
[org.gnome.desktop.screensaver]
lock-enabled=false
""")
    sp.run(["glib-compile-schemas",schema],check=True)
    def start(label,args,env=None):
        log=stack.enter_context((out/(label+".log")).open("wb"))
        p=sp.Popen(args,stdout=log,stderr=sp.STDOUT,env=env)
        def close():
            if p.poll() is None:
                p.terminate()
                try: p.wait(timeout=4)
                except sp.TimeoutExpired: p.kill(); p.wait()
        stack.callback(close)
        return p
    from gi.repository import GLib,Gio
    from wayland_scroll_pointer import grant
    from wayland_record_input import pipewire_snapshot
    from PIL import Image
    app=None
    calls=[]
    def wait(check,what,seconds=9):
        end=time.monotonic()+seconds
        while True:
            for _ in range(30):
                if not GLib.MainContext.default().iteration(False): break
            if check(): return
            assert time.monotonic()<end and (app is None or app.poll() is None),(what,calls)
            time.sleep(.025)
    start("pipewire",["pipewire"])
    wait((home/"pipewire-0").is_socket,"private PipeWire")
    start("wireplumber",["wireplumber"])
    bus=Gio.bus_get_sync(Gio.BusType.SESSION)
    V=GLib.Variant
    db="org.freedesktop.DBus"
    assert bus.call_sync(db,"/org/freedesktop/DBus",db,"RequestName",V("(su)",("org.freedesktop.portal.Desktop",4)),
                         None,0,2500,None).unpack()==(1,)
    start("gnome",["gnome-shell","--headless","--virtual-monitor=1600x1000@60","--wayland",
        "--no-x11","--wayland-display=flypin-mutter"],dict(os.environ,GSETTINGS_SCHEMA_DIR=str(schema),
        FLYPIN_PEER_PID=str(os.getpid()),XDG_CURRENT_DESKTOP="GNOME"))
    wait(lambda:(home/"ready").is_file() and (home/"flypin-mutter").is_socket(),"private GNOME",24)
    os.environ.update(GDK_BACKEND="wayland",WAYLAND_DISPLAY="flypin-mutter")
    import gi
    gi.require_version("Gtk","3.0")
    from gi.repository import Gtk
    color=[0,1,0]
    def show(title,rgb):
        w=Gtk.Window(title="FlyPin GTK "+title)
        w.set_decorated(False)
        w.set_default_size(320,200)
        def paint(_,cr):
            cr.set_source_rgb(*rgb)
            cr.paint()
            return True
        w.connect("draw",paint)
        w.show_all()
        return w
    src=show("live",color)
    def obs():
        try: return json.loads((home/"observed").read_text())
        except FileNotFoundError: return {}
    def at(name,x,y): return obs().get(name,[])[1:]==[x,y,320,200,False]
    wait(lambda:at("source",60,120),"source mapping")
    wid=obs()["source"][0]
    print("::notice title=Mutter source::"+str(obs()))
    service="org.gnome.Mutter.ScreenCast"
    def call(path,suffix,method,args):
        return bus.call_sync(service,path,service+suffix,method,args,None,0,4500,None).unpack()
    session,=call("/org/gnome/Mutter/ScreenCast","","CreateSession",V("(a{sv})",({},)))
    stream,=call(session,".Session","RecordWindow",V("(a{sv})",({"window-id":V("t",wid),"cursor-mode":V("u",0)},)))
    ids=[]
    bus.signal_subscribe(service,service+".Stream","PipeWireStreamAdded",stream,None,0,
        lambda *a:ids.append(a[5].unpack()[0]))
    call(session,".Session","Start",None)
    wait(lambda:ids,"Mutter node")
    node,=ids
    info,=[n for n in pipewire_snapshot() if n["type"]=="PipeWire:Interface:Node" and n["id"]==node]
    serial=int(info["info"]["props"]["object.serial"])
    def linked():
        return any(n["type"]=="PipeWire:Interface:Link" and int(n["info"]["output-node-id"])==node
                   for n in pipewire_snapshot())
    grant(bus,node,serial,calls,"pin-gnome")
    source=out/"original.png"
    Image.new("RGB",(160,120),"navy").save(source)
    result=out/"result"
    app=start("app",["./FlyPin.Save","--cast-scroll-smoke",source,result],dict(os.environ,FLYPIN_SCROLL_CURSOR=mode))
    wait((result/"initial").is_file,"green frame",20)
    print("::notice title=Mutter picker extent::"+(result/"size").read_text())
    expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]
    assert calls==expected and linked()
    (home/"move").touch()
    wait(lambda:at("source",1120,680),"Mutter move")
    color[:]=[1,0,0]
    src.queue_draw()
    wait((result/"moved").is_file,"red frame")
    top=show("cover",[1,0,1])
    wait(lambda:at("cover",1120,680) and at("source",1120,680) and obs()["overlap"],"Mutter stacking")
    color[:]=[0,0,1]
    src.queue_draw()
    wait((result/"covered").is_file,"blue behind magenta")
    assert linked() and obs()["overlap"] and obs()["source"][0]==wid
    print("::notice title=Mutter covered::"+str(obs())+" serial="+str(serial))
    top.destroy()
    if mode=="minimize":
        # Observe the granted stream without sending Session.Closed or an app
        # command. Keep the static control as long as the minimized control.
        def pump(seconds):
            until=time.monotonic()+seconds
            while time.monotonic()<until and app.poll() is None:
                for _ in range(30):
                    if not GLib.MainContext.default().iteration(False): break
                time.sleep(.02)
        def snapshot():
            rows=pipewire_snapshot()
            item=next((n["info"] for n in rows if n["id"]==node and n["type"]=="PipeWire:Interface:Node"),{})
            links=[n["info"]["state"] for n in rows if n["type"]=="PipeWire:Interface:Link" and
                   int(n["info"]["output-node-id"])==node]
            return {"state":item.get("state"),"links":links,"props":item.get("props",{}),
                    "params":item.get("params",{})}
        def mark(): return time.monotonic_ns()//1_000_000
        def changes(before,after):
            return {k:after.get(k) for k in before.keys()|after.keys() if before.get(k)!=after.get(k)}
        pump(.4)
        before=snapshot()
        assert before["links"] and calls==expected
        try:
            values,=bus.call_sync(service,stream,"org.freedesktop.DBus.Properties","GetAll",
                V("(s)",(service+".Stream",)),None,0,1500,None).unpack()
            print("::notice title=Mutter Stream::"+str(values)[:500])
        except GLib.Error as e:
            print("::notice title=Mutter Stream::"+str(e)[:200])
        start_static=mark()
        pump(1.25)
        assert app.poll() is None and linked() and not obs()["source"][-1]
        started=mark()
        src.iconify()
        wait(lambda:obs().get("source",[False])[-1] is True,"real minimize")
        pump(1.25)
        after=snapshot()
        print(f"::notice title=Mutter node::serial={serial} state={before['state']}->{after['state']} "
              f"links={before['links']}->{after['links']} changed props={changes(before['props'],after['props'])} "
              f"params={list(changes(before['params'],after['params']))}"[:700])
        print("::notice title=Mutter node keys::"+str(sorted(before["props"]))[:700])
        repaint=mark()
        if app.poll() is None:
            color[:]=[1,1,0]
            src.queue_draw()
            pump(1.25)
            assert obs()["source"][-1]
        records=[]
        for line in (out/"app.log").read_text(errors="replace").splitlines():
            if line.startswith("PWPROBE "):
                _,stamp,event=line.split(" ",2)
                records.append((int(stamp),event))
        if records:
            from collections import Counter
            for label,lo,hi in [("covered",0,start_static),("static",start_static,started),
                                ("minimize",started,repaint),("repaint",repaint,mark()+1)]:
                counts=Counter(event for t,event in records if lo<=t<hi)
                print(f"::notice title=Mutter SPA {label}::"+str(dict(counts))[:750])
    else:
        src.destroy()
        new=show("live",[1,1,0])
        wait(lambda:at("source",1120,680) and obs()["source"][0]!=wid,"same name replacement")
    print("::notice title=Mutter "+mode+"::"+str(obs()))
    try:
        wait(lambda:app.poll() is not None,"automatic release after "+mode,10)
    finally:
        print(f"::notice title=Mutter release {mode}::linked={linked()} calls={calls} app={app.poll()}")
    assert app.returncode==0 and calls==expected+["Close"] and not linked(),calls
    print(f"::notice title=F04-34 {mode}::Mutter window {wid}, PipeWire serial {serial}, moved + covered, "
          "3 x 21120 pixels exact, stopped and detached, "+(result/"passed").read_text())


if __name__=="__main__":
    assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.environ["GITHUB_ACTIONS"]=="true"
    if sys.argv[1]=="--seat":
        path=Path(sys.argv[3])
        try:
            with ExitStack() as stack: seat(stack,sys.argv[2],path)
        except Exception as e:
            logs=" / ".join(p.read_text(errors="replace")[:480] if p.name=="failure.txt" else p.read_text(errors="replace")[-350:] for p in (
                Path.home()/"observed",path/"result/size",path/"app.log",path/"result/failure.txt",path/"gnome.log") if p.exists())
            print(f"::error title=Mutter {sys.argv[2]}::{e} {logs}".replace("\n"," / ")[:1500])
            raise
    else:
        launch(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:])

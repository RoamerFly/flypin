"""F10-04: Mutter closes, native SNI menu events and a private shortcut portal.

Each case runs in its own Xvfb and session bus. Only the compositor and
driver see Xvfb. This verifies portal protocol and application lifetime,
not grants by an installed GNOME desktop.
"""
from pathlib import Path
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time


CASES = {"dialogs","optout","exit","scroll"}
IDS = ("capture","pin-clipboard","capture-custom","restore-pin","close-pins","capture-copy")


def exercise(case,out,win,outer):
    from gi.repository import Gio, GLib
    V = GLib.Variant
    home = Path.home()
    work = home/"work"
    bus = Gio.bus_get_sync(Gio.BusType.SESSION)
    dbus = "org.freedesktop.DBus"
    watcher = "org.kde.StatusNotifierWatcher"
    root = "/org/freedesktop/portal/desktop"
    events,icons,clients = [],[],[]
    active = None
    offered = {}
    observed = set()
    xml = Gio.DBusNodeInfo.new_for_xml(f"""<node>
      <interface name="{watcher}">
        <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
        <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
        <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
        <property name="ProtocolVersion" type="i" access="read"/>
      </interface>
      <interface name="org.freedesktop.portal.GlobalShortcuts">
        <method name="CreateSession"><arg type="a{{sv}}" direction="in"/><arg type="o" direction="out"/></method>
        <method name="BindShortcuts">
          <arg type="o" direction="in"/><arg type="a(sa{{sv}})" direction="in"/>
          <arg type="s" direction="in"/><arg type="a{{sv}}" direction="in"/><arg type="o" direction="out"/>
        </method>
      </interface>
      <interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
    </node>""")

    def call(dest,path,iface,method,args):
        return bus.call_sync(dest,path,iface,method,args,None,0,3500,None).unpack()

    def daemon(method,args):
        return call(dbus,"/org/freedesktop/DBus",dbus,method,args)

    def prop(conn,sender,path,iface,key):
        observed.add(key)
        return {"IsStatusNotifierHostRegistered":V("b",True), "ProtocolVersion":V("i",0),
                "RegisteredStatusNotifierItems":V("as",[uid+obj for uid,obj in icons])}[key]

    def receive(conn,sender,path,iface,method,args,reply):
        nonlocal active
        try:
            assert daemon("GetConnectionUnixProcessID",V("(s)",(sender,)))==(app.pid,),sender
            if method=="RegisterStatusNotifierItem":
                item, = args.unpack()
                icons.append((sender,item) if item.startswith("/") else (item,"/StatusNotifierItem"))
                (work/"sni-ready").touch()
                reply.return_value(V("()",()))
                return
            assert case=="exit",method
            if method=="Close":
                assert active==(sender,path) and len(offered)==6, (active,sender,path)
                assert "exit-menu" in steps,("session closed before tray exit",steps)
                offered.clear()
                active = None
                events.append("Close")
                (work/("released-"+str(len(clients)))).touch()
                reply.return_value(V("()",()))
                return
            prefix = sender[1:].replace(".","_")+"/"
            values = args.unpack()
            opts = values[-1]
            request = root+"/request/"+prefix+opts["handle_token"]
            if method=="CreateSession":
                assert not offered and active is None and sender not in clients, (clients,active)
                clients.append(sender)
                session = root+"/session/"+prefix+opts["session_handle_token"]
                active = sender,session
                conn.register_object(session,xml.interfaces[2],receive)
                result = {"session_handle":V("s",session)}
            else:
                session,commands,_,_ = values
                assert method=="BindShortcuts" and active==(sender,session) and not offered
                offered.update((key,info.get("preferred_trigger")) for key,info in commands)
                assert len(commands)==6 and offered=={key:"CTRL+ALT+SHIFT+"+str(i+1)
                                                    for i,key in enumerate(IDS)},offered
                result = {"shortcuts":V("a(sa{sv})",[(key,{"description":V("s",info["description"]),
                             "trigger_description":V("s",offered[key])}) for key,info in commands])}
            events.append(method)
            reply.return_value(V("(o)",(request,)))
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(0,result)))
        except Exception as error:
            events.append("Error "+repr(error))
            reply.return_dbus_error("org.freedesktop.portal.Error.InvalidArgument",repr(error))

    for service in (watcher,"org.freedesktop.portal.Desktop"):
        assert daemon("RequestName",V("(su)",(service,4)))==(1,)
    bus.register_object("/StatusNotifierWatcher",xml.interfaces[0],receive,prop)
    bus.register_object(root,xml.interfaces[1],receive)

    def command(label):
        (uid,obj), = icons
        props, = call(uid,obj,"org.freedesktop.DBus.Properties","GetAll",V("(s)",("org.kde.StatusNotifierItem",)))
        menu,iface = props["Menu"],"com.canonical.dbusmenu"
        _,layout = call(uid,menu,iface,"GetLayout",V("(iias)",(0,1,["label","enabled"])))
        action, = [ident for ident,info,_ in layout[2] if info.get("label")==label and info.get("enabled",True)]
        call(uid,menu,iface,"Event",V("(isvu)",(action,"clicked",V("s",""),0)))

    steps = []
    expected = {"scroll":["close-scroll"],"dialogs":["close-save","close-question"],"optout":["close-workbench"],
                "exit":["focus-menu","close-workbench","open-menu","exit-menu"]}[case]
    assert "DISPLAY" not in os.environ
    app = sp.Popen(["./FlyPin.Save",work])
    try:
        end = time.monotonic()+35
        while app.poll() is None:
            for _ in range(40):
                if not GLib.MainContext.default().iteration(False):
                    break
            assert time.monotonic()<end,("timed out",steps,events)
            if len(steps)<len(expected):
                step = expected[len(steps)]
                if (work/step).exists():
                    steps.append(step)
                    print(step,events,flush=True)
                    if step=="close-scroll":
                        assert (work/step).read_text(encoding="utf-8")=="保存图片"
                    if step.startswith("close-"):
                        # The marker is emitted only for a mapped, enabled,
                        # active window. Use the compositor's close shortcut.
                        time.sleep(.24)
                        sp.run(["scrot","-o",out/(step+".png")],env=outer,timeout=3,check=True)
                        sp.run(["xdotool","windowfocus","--sync",win,"key","--delay","75","alt+F4"],
                               env=outer,timeout=4,check=True)
                    else:
                        assert len(offered)==6 and len(clients)==1 and active, (events,offered)
                        command("退出 FlyPin" if step=="exit-menu" else "打开工作台")
            time.sleep(.015)
        for filename in ("checks.txt","error.txt"):
            source = work/filename
            if source.exists():
                shutil.copyfile(source,out/filename)
        assert app.returncode==0 and steps==expected and len(icons)==int(case!="scroll"), (app.returncode,steps,icons,events)
        if case!="scroll":
            assert "IsStatusNotifierHostRegistered" in observed,observed
        assert not offered and active is None and events==(
            ["CreateSession","BindShortcuts","Close"]*2 if case=="exit" else []),events
        assert (out/"checks.txt").read_text(encoding="utf-8").endswith("PASS\n")
        (out/"session.txt").write_text(f"SNI={icons} commands={steps} portal={events} clients={clients}\n")
    finally:
        print("events",events,"steps",steps,"icons",icons,flush=True)
        if app.poll() is None:
            app.terminate()
            app.wait(timeout=4)


def seat(case,out):
    home = Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-residence-")
    assert Path.cwd()==home/"FlyPin" and "xvfb-run." in os.environ["XAUTHORITY"]
    socket = "flypin-residence"
    outer = dict(os.environ)
    cmd = ["mutter","--nested","--wayland","--no-x11","--sm-disable","--wayland-display="+socket]
    with (out/"mutter.log").open("wb") as log:
        compositor = sp.Popen(cmd,env=dict(outer,MUTTER_DEBUG_DUMMY_MODE_SPECS="1600x1000",
                              GSETTINGS_BACKEND="memory"),stdout=log,stderr=sp.STDOUT)
        try:
            for _ in range(85):
                assert compositor.poll() is None,"Mutter exited"
                tree = sp.check_output(["xwininfo","-root","-tree"],timeout=3,text=True)
                win = re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
                if win and (home/socket).is_socket():
                    break
                time.sleep(.1)
            else:
                raise RuntimeError("Missing Mutter surface")
            time.sleep(.5)
            sp.run(["xdotool","windowfocus","--sync",win[0]],check=True,timeout=4)
            os.environ.pop("DISPLAY")
            os.environ["WAYLAND_DISPLAY"] = socket
            exercise(case,out,win[0],outer)
        finally:
            if compositor.poll() is None:
                compositor.terminate()
                compositor.wait(timeout=6)


def run(binary,cases):
    assert binary.name=="FlyPin.Save" and cases and set(cases)<=CASES and len(cases)==len(set(cases))
    failed = []
    for case in cases:
        out = Path("artifacts/parity/wayland-residence",case).resolve()
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-residence-",dir=os.environ["RUNNER_TEMP"]) as temp:
            app = Path(temp)/"FlyPin"
            shutil.copytree(binary.parent,app,ignore=shutil.ignore_patterns("env"))
            env = dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                       XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",GTK_USE_PORTAL="0",
                       NO_AT_BRIDGE="1",XDG_SESSION_TYPE="wayland",LIBGL_ALWAYS_SOFTWARE="1",
                       FLYPIN_TRAY_RESIDENCE=case,FLYPIN_CHECK_INCREMENT="scroll-owner" if case=="scroll" else "tray-residence")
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
                reasons = [s for s in lines if "Exception" in s or "Error:" in s or s.startswith(("events ","focus "))]
                print(f"::error title=Wayland residence::{case} {code} "+" / ".join(reasons+lines[-3:])[:1050])
            else:
                checks = (out/"checks.txt").read_text(encoding="utf-8").splitlines()
                print(f"::notice title=Wayland residence::{case} "+" / ".join(checks))
    return bool(failed)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"):
        sys.exit("Requires a private GitHub-hosted Linux desktop")
    if sys.argv[1]=="--seat":
        case = sys.argv[2]
        assert case in CASES
        seat(case,Path(sys.argv[3]))
    else:
        sys.exit(run(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:]))

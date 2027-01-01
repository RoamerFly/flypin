"""Private GNOME desktop. The system portal owns the request and the grant."""
from pathlib import Path
import os
import subprocess as sp


def run(name,out,origin,registrations,events,call,key,wait,settle,snap):
    import gi
    gi.require_version("Atspi","2.0")
    from gi.repository import Atspi,GLib
    home=Path.home()
    assert name=="resident-keys" and os.environ["WAYLAND_DISPLAY"]=="flypin-test" and not os.getenv("DISPLAY")
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and Path.cwd()==home/"FlyPin"
    assert Path(os.environ["XDG_DATA_HOME"])==home/"data" and os.environ["GSETTINGS_BACKEND"]=="memory"
    desktop=home/"data/applications/flypin.desktop"
    desktop.parent.mkdir(exist_ok=True)
    desktop.write_text(f'[Desktop Entry]\nType=Application\nName=FlyPin\nExec="{Path.cwd()}/FlyPin.Save"\n')
    data=Path("env/data")
    data.mkdir(parents=True)
    legacy=b"<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F1</CaptureKey><PinKey/><DelayKey/><RestoreKey/><ClosePinsKey/><CopyKey/><PauseFullscreen>true</PauseFullscreen></Preferences>"
    (data/"settings.xml").write_bytes(legacy)
    dbus="org.freedesktop.DBus"
    V=GLib.Variant
    root="/org/freedesktop/portal/desktop"
    portal="org.freedesktop.portal.Desktop"
    sni="org.kde.StatusNotifierItem"
    iface="com.canonical.dbusmenu"
    label="禁用全局快捷键"
    def note(msg):
        print(f"::notice title=GNOME keys::{str(msg).replace(chr(10),' / ')[:730]}",flush=True)
    def pid(bus):
        return call(dbus,"/org/freedesktop/DBus",dbus,"GetConnectionUnixProcessID",V("(s)",(bus,)))[0]
    def menu():
        (uid,obj),=registrations
        assert pid(uid)==app.pid
        properties,=call(uid,obj,dbus+".Properties","GetAll",V("(s)",(sni,)))
        path=properties["Menu"]
        _,layout=call(uid,path,iface,"GetLayout",V("(iias)",(0,1,["label","enabled","visible","toggle-state"])))
        entries={p["label"]:(i,p) for i,p,_ in layout[2] if "label" in p and p.get("visible",True)}
        return uid,path,entries
    def click(text):
        uid,path,entries=menu()
        action,p=entries[text]
        assert p.get("enabled",True),p
        call(uid,path,iface,"Event",V("(isvu)",(action,"clicked",V("s",""),0)))
    def disabled():
        return menu()[2][label][1].get("toggle-state")==1
    def states():
        return [s.split(" resident=")[1] for s in (out/"shell-state.txt").read_text().splitlines() if " resident=" in s]
    def children(node):
        for i in range(node.get_child_count()):
            child=node.get_child_at_index(i)
            if child is not None: yield child
    def allow():
        for top in children(Atspi.get_desktop(0)):
            exe=Path(f"/proc/{top.get_process_id()}/exe").resolve().name
            if exe!="gnome-control-center-global-shortcuts-provider": continue
            nodes=[top]
            for node in nodes:
                assert len(nodes)<700
                nodes.extend(children(node))
            names=[n.get_name() for n in nodes if n.get_name()]
            # This GNOME dialog names the action rather than its application.
            # Only accept the isolated FlyPin request for one specific chord.
            if not {"Add Keyboard Shortcuts","截图","F1"}.issubset(names): continue
            trace=log.read_text(errors="replace")
            assert 'string "flypin"' in trace and 'string "capture"' in trace and 'string "F1"' in trace
            buttons=[n for n in nodes if n.get_name()=="Add" and
                     n.get_role()==Atspi.Role.PUSH_BUTTON and n.get_state_set().contains(Atspi.StateType.SHOWING)]
            for button in buttons:
                action=button.get_action_iface()
                if action and action.get_n_actions() and action.do_action(0): return True
            raise AssertionError("GNOME Add not actionable")
        return False
    Atspi.init()
    log=out/"portal.log"
    with log.open("wb") as f:
        monitor=sp.Popen(["dbus-monitor","--session",
            "interface='org.freedesktop.host.portal.Registry'",
            "interface='org.freedesktop.portal.GlobalShortcuts'",
            "interface='org.freedesktop.impl.portal.GlobalShortcuts'",
            "interface='org.freedesktop.portal.Request'",
            "interface='org.freedesktop.portal.Screenshot'"],stdout=f,stderr=sp.STDOUT)
    app=None
    try:
        desc=sp.check_output(["gdbus","introspect","--session","--dest",portal,"--object-path",root],timeout=24,text=True)
        (out/"interfaces.txt").write_text(desc)
        options=Path("/usr/share/xdg-desktop-portal/portals/gnome.portal").read_text()
        assert "GlobalShortcuts" in options and "host.portal.Registry" in desc
        assert Path(f"/proc/{pid(portal)}/exe").resolve().name=="xdg-desktop-portal"
        if "org.freedesktop.portal.GlobalShortcuts" not in desc:
            backend=sp.run(["gdbus","introspect","--session","--dest","org.freedesktop.impl.portal.desktop.gnome",
                            "--object-path",root],capture_output=True,text=True,timeout=15)
            note(("gnome backend",backend.returncode, "GlobalShortcuts" in backend.stdout,backend.stderr[:200]))
        assert "org.freedesktop.portal.GlobalShortcuts" in desc,"No GlobalShortcuts portal"
        settle(.5)
        before=snap("before").crop((120,198,1470,902))
        app=sp.Popen(["./FlyPin.Save"])
        (home/"resident-owner").write_text(str(app.pid))
        wait(lambda:registrations and states() and states()[-1]=="-","legacy background",14)
        settle(.7)
        assert origin.is_active() and disabled() and set(states())=={"-"}
        assert before.tobytes()==snap("legacy").crop((120,198,1470,902)).tobytes()
        assert not menu()[2]["全屏时暂停快捷键"][1].get("enabled",True)
        click(label)
        settle(4)
        snap("request")
        if disabled() and allow(): settle(1)
        wait(lambda:not disabled(),"system grant",7)
        assert "截图    Press F1" in menu()[2]
        assert "member=BindShortcuts" in log.read_text(errors="replace")
        settle(.6)
        wait(origin.is_active,"foreground after grant")
        events.clear()
        key("F1")
        settle(2)
        trace=log.read_text(errors="replace")
        activations=trace.count("interface=org.freedesktop.portal.GlobalShortcuts; member=Activated")
        captures=trace.count("interface=org.freedesktop.portal.Screenshot; member=Screenshot")
        snap("activated")
        if captures==1 and "picker" not in states()[-1]:
            # Interactive screenshot consent belongs to GNOME. Complete it
            # before changing any tray option. It can retain GTK focus.
            key("Return")
            settle(1.7)
            snap("approved")
        note(("F1",activations,captures,events,states()[-5:]))
        if not origin.is_active() or states()[-1]!="-": key("Escape")
        settle(.8)
        if "412x" in states()[-1]:
            # Screenshot error dialog may have a 1x1 owner in front on Mutter.
            import wayland_gnome_input as shell
            shell.drive("mousemove",795,490,"click",1)
            settle(.35)
            key("Return")
        wait(lambda:states()[-1]=="-" and origin.is_active(),"capture finished",5)
        click(label)
        wait(disabled,"tray release")
        settle(1)
        if not origin.is_active():
            import wayland_gnome_input as shell
            shell.drive("mousemove",130,200,"click",1)
        wait(origin.is_active,"GTK refocus")
        events.clear()
        key("F1")
        assert events==["F1"],events
        assert activations==captures==1,"one native F1 must yield a single portal request"
        assert not (data/"wayland-shortcuts-on-start").exists() and (data/"settings.xml").read_bytes()==legacy
        click("退出 FlyPin")
        wait(lambda:app.poll() is not None,"resident exit")
        assert app.returncode==0 and len(registrations)==1
        note("tray release returned F1 to GTK, legacy unchanged")
        assert any("picker" in s for s in states()),"no actual selection surface"
        return "legacy cold start, installed GNOME GlobalShortcuts grant via SNI, one F1 capture, disable returns F1 to GTK, XML unchanged"
    finally:
        for proc in (app,monitor):
            if proc and proc.poll() is None:
                proc.terminate()
                proc.wait(timeout=5)
        trace=log.read_text(errors="replace")
        if "method call" in trace:
            note([s.split("member=")[-1] for s in trace.splitlines() if "member=" in s or "uint32" in s][-22:])
        failures=[s for s in (out/"seat.log").read_text(errors="replace").splitlines()
                  if "portal" in s.lower() or "shortcut" in s.lower()]
        important=[s for s in failures if "shortcut" in s.lower() or "portal-gnome" in s or "failed" in s.lower()]
        if not any("picker" in s for s in states()):
            note(" / ".join((important or failures)[-8:])[-660:])

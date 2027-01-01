"""Private GNOME desktop. The system portal owns the request and the grant."""
from pathlib import Path
import os
import subprocess as sp


def run(name,out,origin,registrations,events,call,key,wait,settle,snap):
    import gi
    gi.require_version("Atspi","2.0")
    from gi.repository import Atspi,GLib
    home=Path.home()
    assert name in ("resident-keys","resident-fresh","resident-rebind","resident-conflict") and os.environ["WAYLAND_DISPLAY"]=="flypin-test" and not os.getenv("DISPLAY")
    conflict=name=="resident-conflict"
    pause=os.getenv("FLYPIN_GNOME_PAUSE")=="1" and name=="resident-fresh"
    rebind=name=="resident-rebind"
    fresh=name in ("resident-fresh","resident-rebind")
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and Path.cwd()==home/"FlyPin"
    assert Path(os.environ["XDG_DATA_HOME"])==home/"data" and os.environ["GSETTINGS_BACKEND"]=="memory"
    desktop=home/"data/applications/flypin.desktop"
    desktop.parent.mkdir(exist_ok=True)
    desktop.write_text(f'[Desktop Entry]\nType=Application\nName=FlyPin\nExec="{Path.cwd()}/FlyPin.Save"\n')
    data=Path("env/data")
    assert not Path("env").exists()
    legacy=b"<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F1</CaptureKey><PinKey/><DelayKey/><RestoreKey/><ClosePinsKey/><CopyKey/><PauseFullscreen>true</PauseFullscreen></Preferences>"
    if not fresh:
        data.mkdir(parents=True)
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
            # Only accept the isolated FlyPin request containing screenshot F1.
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
            "interface='org.freedesktop.portal.Session',member='Close'",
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
        wait(lambda:registrations and states() and states()[-1]=="-","background",14)
        settle(.7)
        assert origin.is_active() and disabled() and set(states())=={"-"}
        assert before.tobytes()==snap("fresh" if fresh else "legacy").crop((120,198,1470,902)).tobytes()
        if not pause:
            assert not menu()[2]["全屏时暂停快捷键"][1].get("enabled",True)
        if conflict:
            key("F1")
            wait((out/"owner-hits").exists,"foreign F1 before grant")
            assert (out/"owner-hits").read_text()=="1" and not events
        click(label)
        settle(4)
        snap("request")
        if disabled() and allow(): settle(1)
        if conflict:
            settle(1)
            wait(origin.is_active,"previous owner after grant")
            hint="系统已授权，1 个按键待验证。若无响应，请检查冲突后重新注册。"
            advertised=not disabled() and "截图    Press F1" in menu()[2]
            key("F1")
            settle(.6)
            assert (out/"owner-hits").read_text()=="2" and not events
            assert "member=Screenshot" not in log.read_text(errors="replace") and states()[-1]=="-"
            entries=menu()[2]
            note(("F1 retained by existing GNOME command, no FlyPin capture", "advertised",advertised,list(entries)[:4]))
            assert advertised and hint in entries and not entries[hint][1].get("enabled",True),list(entries)[:5]
            assert entries["重新注册快捷键"][1].get("enabled",True)
            (out/"release-f1").touch()
            wait((out/"released").exists,"release conflicting owner")
            click("重新注册快捷键")
            settle(4)
            if disabled() and allow(): settle(1)
            assert hint in menu()[2],"pending grant was not reset on retry"
        wait(lambda:not disabled(),"system grant",7)
        assert "截图    Press F1" in menu()[2]
        assert "member=BindShortcuts" in log.read_text(errors="replace")
        if pause:
            from wayland_pause import exercise
            return exercise(app,origin,events,menu,click,states,key,wait,settle,snap,log,data,disabled,note,allow)
        settle(.6)
        wait(origin.is_active,"foreground after grant")
        if not rebind:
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
            wait(lambda:states()[-1]=="-" and origin.is_active(),"capture finished",5)
            if conflict:
                assert hint not in menu()[2] and "截图    Press F1" in menu()[2],"grant not confirmed after activation"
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
            if conflict:
                assert (out/"owner-hits").read_text()=="2"
                note("exclusive F1 recovered after releasing owner and retrying, exactly one capture")
                assert hint not in menu()[2] and "截图    Press F1" not in menu()[2],"disabled session retained grant"
            assert any("picker" in s for s in states()),"no actual selection surface"
            assert not (data/"wayland-shortcuts-on-start").exists()
            if fresh:
                assert not any("workbench" in s or "save" in s for s in states())
                assert not (data/"settings.xml").exists() and not (data/"shortcuts.json").exists()
                note("F10-01 clean start, GTK pixels and focus intact, one SNI, one actual F1 frame, picker without workbench, disable returns F1")
            else:
                assert (data/"settings.xml").read_bytes()==legacy
        else:
            click(label)
            wait(disabled,"release before rebind")
            settle(.7)
            click("重新注册快捷键")
            settle(4)
            snap("rebind")
            if disabled() and allow(): settle(1)
            wait(lambda:not disabled(),"renewed grant",7)
            renewed=list(menu()[2])
            note(("renewed",renewed[:10]))
            assert "截图    Press F1" in renewed
            wait(origin.is_active,"keyboard returned by provider")
            events.clear()
            key("F1")
            settle(2)
            again=log.read_text(errors="replace")
            for interface,method in (("GlobalShortcuts","CreateSession"),("GlobalShortcuts","BindShortcuts"),
                                    ("GlobalShortcuts","Activated"),("Screenshot","Screenshot")):
                assert again.count(f"interface=org.freedesktop.portal.{interface}; member={method}")==(1 if method in ("Activated","Screenshot") else 2),method
            assert not events and "interface=org.freedesktop.portal.Session; member=Close" in again
            key("Escape")
            wait(lambda:"uint32 2" in log.read_text(errors="replace").split("member=Screenshot")[-1],
                 "no GNOME error response",6)
            wait(lambda:states()[-1].startswith("unexpected*:412x"),"active screenshot warning",5)
            settle(.7)
            snap("warning")
            assert states()[-1].startswith("unexpected*:412x") and not origin.is_active(),states()
            assert not any("1x1" in s or "," in s or "picker" in s or "workbench" in s for s in states()),states()
            key("Escape")
            wait(lambda:states()[-1]=="-" and origin.is_active(),"warning dismissed and focus returned",5)
            key("F6")
            assert events==["F6"],events
            assert not (data/"wayland-shortcuts-on-start").exists()
            note(("one Escape closed active warning, no 1x1 owner, GTK F6",states()[-5:]))
        click("退出 FlyPin")
        wait(lambda:app.poll() is not None,"resident exit")
        assert app.returncode==0 and len(registrations)==1
        if rebind: return "GNOME re-registered all bindings, one F1, native Esc returned 2, warning closed by Esc, GTK refocused"
        if conflict: return "GNOME conflict respected, shortcut restored after release and manual registration"
        if fresh: return "clean no-args startup, actual GNOME grant, one picker, F1 released to GTK"
        note("tray release returned F1 to GTK, legacy unchanged")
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
        if not rebind and not any("picker" in s for s in states()):
            note(" / ".join((important or failures)[-8:])[-660:])

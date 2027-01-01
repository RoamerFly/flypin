"""F10-08. Isolated GNOME only. Verify release at the receiving GTK window."""
import os
from gi.repository import Gdk


def exercise(app,origin,events,menu,click,states,key,wait,settle,snap,log,data,disabled,note,allow):
    assert os.getenv("FLYPIN_GNOME_PAUSE")=="1" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert os.getenv("WAYLAND_DISPLAY")=="flypin-test" and not os.getenv("DISPLAY")
    label="全屏时暂停快捷键"
    path=data/"pause-fullscreen"
    releases=[]
    origin.connect("key-release-event",lambda _,e: releases.append(Gdk.keyval_name(e.keyval)))
    def count(method):
        iface={"Close":"Session","Screenshot":"Screenshot"}.get(method,"GlobalShortcuts")
        return log.read_text(errors="replace").count(f"interface=org.freedesktop.portal.{iface}; member={method}")
    def checked():
        return menu()[2][label][1].get("toggle-state")==1
    def toggle(value):
        click(label)
        wait(lambda:checked()==value and path.is_file() and path.read_text()==str(int(value)),"tray sync")
    def active(full):
        return origin.is_active() and bool(origin.get_window().get_state() & Gdk.WindowState.FULLSCREEN)==full
    wait(lambda:active(False),"GTK after authorization")
    note(("initial",list(menu()[2])[:12],menu()[2][label]))
    wait(lambda:menu()[2][label][1].get("enabled",True),"opt-in GNOME extension connected")
    assert not checked() and not path.exists()
    original={k for k in menu()[2] if "    " in k}
    assert "截图    Press F1" in original
    toggle(True)
    assert not disabled() and states()[-1]=="-"
    origin.maximize()
    wait(lambda:active(False) and origin.get_window().get_state() & Gdk.WindowState.MAXIMIZED,"maximized")
    settle(.8)
    assert count("Close")==0 and not disabled()
    origin.fullscreen()
    wait(lambda:active(True),"real fullscreen")
    wait(lambda:count("Close")==1,"portal session release",6)
    settle(.6)
    events.clear()
    releases.clear()
    key("F1")
    settle(.5)
    note(("fullscreen GTK",events,releases,count("Close"),states()[-2:]))
    assert events==releases==["F1"] and active(True) and checked() and not disabled()
    assert count("Activated")==count("Screenshot")==0 and states()[-1]=="-"
    origin.unfullscreen()
    wait(lambda:not bool(origin.get_window().get_state() & Gdk.WindowState.FULLSCREEN),"leave fullscreen")
    wait(lambda:count("BindShortcuts")==2,"automatic rebind",8)
    settle(2)
    if allow():
        note("provider required a second explicit approval")
        settle(1)
    wait(lambda:active(False) and not disabled() and menu()[2]["重新注册快捷键"][1].get("enabled",True),
         "restored active binding",8)
    restored={k for k in menu()[2] if "    " in k}
    note(("restored",sorted(restored)))
    assert original==restored and checked() and count("CreateSession")==2 and count("Close")==1
    events.clear()
    releases.clear()
    key("F1")
    wait(lambda:count("Screenshot")==1,"capture after resume",8)
    settle(.8)
    trace=log.read_text(errors="replace")
    assert trace.count("interface=org.freedesktop.portal.GlobalShortcuts; member=Activated")==1 and not events
    note("GTK got F1 down/up while full, one FlyPin activation after return to maximized")
    key("Escape")
    settle(1)
    if states()[-1]!="-": key("Escape")
    wait(lambda:states()[-1]=="-" and origin.is_active(),"return after screenshot",6)
    toggle(False)
    assert not disabled() and count("Screenshot")==1 and not (data/"wayland-shortcuts-on-start").exists()
    assert not any("workbench" in s for s in states())
    click("退出 FlyPin")
    wait(lambda:app.poll() is not None,"exit")
    assert app.returncode==0
    return "F10-08 GNOME opt-in: tray pause, full GTK F1 down/up, maximized resume original set, exactly one capture"

"""F10-02. Real same-directory launches, no screenshot or shortcut service."""
from pathlib import Path
import os
import subprocess as sp


def run(name,out,origin,registrations,events,call,key,wait,settle,snap):
    from gi.repository import GLib, Gdk
    from PIL import Image
    assert os.environ["WAYLAND_DISPLAY"]=="flypin-test" and "DISPLAY" not in os.environ
    assert Path.home().parent==Path(os.environ["RUNNER_TEMP"]) and Path.cwd()==Path.home()/"FlyPin"
    assert not Path("env").exists()
    role,args = {"resident-duplicate":("notice",[]),"resident-delay":("delay",["--capture-custom"]),
                 "resident-image":("pin",["--pin-file",Path.home()/"中文 单图.png"])}[name]
    if role=="pin":
        fixture = Image.new("RGB",(204,122),(82,213,105))
        fixture.paste((35,61,178),(103,8,179,75))
        fixture.paste((248,183,20),(4,66,81,118))
        fixture.save(args[-1])
        original = args[-1].read_bytes()

    def states():
        return [s.split(" resident=")[1] for s in (out/"shell-state.txt").read_text().splitlines()
                if " resident=" in s]

    def current():
        return (states() or [""])[-1]

    def tray():
        assert app.poll() is None and len(registrations)==1, (app.poll(),len(registrations))
        (uid,obj), = registrations
        service = "org.freedesktop.DBus"
        v = GLib.Variant
        assert call(service,"/org/freedesktop/DBus",service,"GetConnectionUnixProcessID",
                    v("(s)",(uid,)))==(app.pid,), "wrong SNI owner"
        props, = call(uid,obj,service+".Properties","GetAll",v("(s)",("org.kde.StatusNotifierItem",)))
        menu,iface = props["Menu"],"com.canonical.dbusmenu"
        _,layout = call(uid,menu,iface,"GetLayout",v("(iias)",(0,1,["label","enabled","visible","toggle-state"])))
        visible = [(i,p) for i,p,_ in layout[2] if p.get("visible",True)]
        labels = [p.get("label") for _,p in visible]
        assert labels.count("截图")==1 and labels.count("自定义 / 延时截图")==1,labels
        disabled, = [p for _,p in visible if p.get("label")=="禁用全局快捷键"]
        assert disabled.get("toggle-state")==1,disabled
        exit_id, = [i for i,p in visible if p.get("label")=="退出 FlyPin" and p.get("enabled",True)]
        return uid,menu,iface,exit_id

    lost = []
    released = []
    origin.connect("notify::is-active",lambda w,_:lost.append(not w.is_active()))
    origin.connect("key-release-event",lambda _,e:released.append(Gdk.keyval_name(e.keyval)))
    settle(.5)
    crop = (120,198,1470,902)
    before = snap("origin").crop(crop)
    app = sp.Popen(["./FlyPin.Save"])
    try:
        (Path.home()/"resident-owner").write_text(str(app.pid))
        wait(lambda:registrations and current()=="-","sole background tray",14)
        settle(.7)
        first = tray()
        assert origin.is_active() and not any(lost) and set(states())=={"-"},(lost,states())
        if role=="notice":
            # With an untouched default profile F1 belongs to GTK. This is
            # explicitly not an assertion that a desktop grant was obtained.
            key("F1")
            settle(.32)
            assert events==["F1"] and current()=="-" and origin.is_active(),(events,states())
        assert snap("resident").crop(crop).tobytes()==before.tobytes(),"cold start changed foreground"
        events.clear()
        released.clear()
        other = sp.Popen(["./FlyPin.Save",*args])
        try:
            wait(lambda:other.poll() is not None,"second process exited",12)
            assert other.returncode==0,other.returncode
        finally:
            if other.poll() is None:
                other.terminate()
                other.wait(timeout=5)
        wait(lambda:current().startswith(role+"*:") and not origin.is_active(),"resident owns "+role,12)
        settle(.72)
        mapped = current()
        frame = snap(role)
        assert mapped.startswith(role+"*:") and tray()[:3]==first[:3],(mapped,states())
        extra = ""
        if role=="pin":
            import numpy as np
            screen = np.asarray(frame)
            body = np.all(screen==(82,213,105),axis=2)
            ys,xs = np.where(body)
            assert len(xs)>0,"missing forwarded image"
            x,y = int(xs.min()),int(ys.min())
            actual = frame.crop((x,y,x+204,y+122))
            assert actual.tobytes()==fixture.tobytes() and args[-1].read_bytes()==original,(
                "wrong forwarded image",x,y,len(xs))
            extra = "204x122 exact 24888 RGB pixels, original PNG retained"
        else:
            import wayland_gnome_input as gnome
            gnome.drive("keydown","Escape")
            try:
                settle(.35)
                assert current()==mapped and not origin.is_active(),("released too early",states())
            finally:
                gnome.drive("keyup","Escape")
            wait(lambda:current()=="-" and origin.is_active(),"Esc returned keyboard to GTK")
            key("F6")
            assert events==released==["F6"],("unexpected GTK keys",events,released)
            extra = "held Esc restored GTK on release, only F6 down/up"
        assert all(s=="-" or s.split(":")[0].rstrip("*")==role and "," not in s for s in states()),states()
        assert not Path("env/data/wayland-shortcuts-on-start").exists()
        uid,menu,iface,exit_id = tray()
        call(uid,menu,iface,"Event",GLib.Variant("(isvu)",(exit_id,"clicked",GLib.Variant("s",""),0)))
        wait(lambda:app.poll() is not None,"tray exit",12)
        assert app.returncode==0 and len(registrations)==1,(app.returncode,registrations)
        return (f"F10-02 GNOME 46 fresh resident + second process exited 0, {mapped} same PID, "
                f"{extra}, one SNI menu/exit, no workbench/save, no shortcut grant")
    finally:
        if app.poll() is None:
            app.terminate()
            app.wait(timeout=5)

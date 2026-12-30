"""Run production FlyPin and a separate GTK client on a private Weston seat.

Only Weston sees the host Xvfb. The screenshot portal returns a generated
frame, and the tray host uses StatusNotifierItem. This does not test grants
from a real user's desktop or claim access to an actual display.
"""
import io
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time


SCENARIOS = ("tray-escape", "color-copy", "enter", "copy", "direct", "save-cancel", "alt-guides")
SIZE = (1600, 1000)
BOX = (250,170,1090,500)
SOURCE = (56,74,98)


def run_cases():
    binary = Path(sys.argv[1]).resolve(strict=True)
    cases = sys.argv[2:]
    assert (binary/"FlyPin.Save").is_file() and cases and len(set(cases)) == len(cases)
    assert set(cases) <= set(SCENARIOS)
    failed = []
    for name in cases:
        out = Path("artifacts/parity/wayland-input", name).resolve()
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-weston-", dir=os.environ["RUNNER_TEMP"]) as temp:
            home = Path(temp)
            app = home/"FlyPin"
            shutil.copytree(binary, app, ignore=shutil.ignore_patterns("env"))
            env = dict(os.environ, HOME=temp, XDG_RUNTIME_DIR=temp, XDG_CONFIG_HOME=temp+"/config",
                       XDG_DATA_HOME=temp+"/data", XDG_CACHE_HOME=temp+"/cache", GDK_BACKEND="wayland",
                       XDG_SESSION_TYPE="wayland", GTK_USE_PORTAL="0", NO_AT_BRIDGE="1",
                       LIBGL_ALWAYS_SOFTWARE="1", LANG="C.UTF-8")
            for key in ("DISPLAY", "WAYLAND_DISPLAY", "WAYLAND_SOCKET", "DBUS_SESSION_BUS_ADDRESS"):
                env.pop(key, None)
            command = ["xvfb-run", "-a", "-s", "-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                       "dbus-run-session", "--", sys.executable, "-Bu", Path(__file__).resolve(),
                       "--seat", name, out]
            result = sp.run(command, env=env, cwd=app, timeout=65, stdout=sp.PIPE, stderr=sp.STDOUT)
            (out/"seat.log").write_bytes(result.stdout)
            log = result.stdout.decode(errors="replace")
            print(log,end="")
            if result.returncode:
                if "::error title=wayland " not in log:
                    details = " / ".join(log.strip().splitlines()[-8:])[-820:]
                    print(f"::error title=wayland {name} seat::exit={result.returncode} {details}")
                failed.append(name)
    if failed:
        raise SystemExit("Failed Wayland cases: " + " ".join(failed))


def seat(name, out):
    assert name in SCENARIOS and Path.cwd() == Path.home()/"FlyPin"
    assert Path.home().name.startswith("flypin-weston-") and Path.home().parent == Path(os.environ["RUNNER_TEMP"])
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")
    host = dict(os.environ)
    socket = "flypin-test"
    weston = sp.Popen(["weston", "--backend=x11-backend.so", "--width=1600", "--height=1000",
                       "--socket="+socket, "--idle-time=0", "--no-config", "--log="+str(out/"weston.log")])
    try:
        for _ in range(85):
            assert weston.poll() is None, "Weston stopped"
            tree = sp.check_output(["xwininfo","-root","-tree"],timeout=3,text=True)
            win = re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
            if win and (Path.home()/socket).is_socket():
                break
            time.sleep(.1)
        else:
            raise RuntimeError(("Missing Weston X11 window or socket",tree[-400:]))
        (out/"host.txt").write_text(tree,encoding="utf-8")
        time.sleep(.5)
        os.environ.pop("DISPLAY")
        os.environ["WAYLAND_DISPLAY"] = socket
        exercise(name, out, host, win[0])
    finally:
        if weston.poll() is None:
            weston.terminate()
            weston.wait(timeout=6)


def exercise(name, out, host, win):
    import gi
    gi.require_version("Gdk", "3.0")
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gio, Gdk, GLib, Gtk
    from PIL import Image

    def xd(*args):
        return sp.check_output(["xdotool", *map(str,args)], env=host, text=True, timeout=4).strip()

    geo = dict(line.split("=") for line in xd("getwindowgeometry", "--shell", win).splitlines())
    assert (int(geo["WIDTH"]),int(geo["HEIGHT"])) == SIZE, geo
    x, y = int(geo["X"]), int(geo["Y"])
    xd("windowfocus", win, "mousemove", x+1250, y+855, "click", 1)
    assert "DISPLAY" not in os.environ and "Wayland" in Gdk.Display.get_default().__gtype__.name
    reference = Image.new("RGB", SIZE, SOURCE)
    reference.paste("#17c778", (316,218,428,405))
    reference.paste("#f7cb4b", (825,305,988,484))
    image_file = out/"portal.png"
    reference.save(image_file)
    exports = Path.home()/"Export"
    if name == "save-cancel":
        exports.mkdir()
        history = Path("env/data/image-save.xml")
        history.parent.mkdir(parents=True)
        history.write_text(f"<ImageSaveHistory><LastFolder>{exports}</LastFolder>"
                           "<LastFormat>.png</LastFormat></ImageSaveHistory>",encoding="utf-8")
        original_history = history.read_bytes()
    initial_images = set(Path.home().rglob("*.png"))
    requested = []
    registrations = []
    V = GLib.Variant
    root = "/org/freedesktop/portal/desktop"
    watcher = "org.kde.StatusNotifierWatcher"
    sni = "org.kde.StatusNotifierItem"
    dbus = "org.freedesktop.DBus"
    bus = Gio.bus_get_sync(Gio.BusType.SESSION)
    xml = Gio.DBusNodeInfo.new_for_xml("""<node>
    <interface name="org.freedesktop.portal.Screenshot"><method name="Screenshot">
    <arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/>
    </method></interface>
    <interface name="org.kde.StatusNotifierWatcher">
    <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
    <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
    <property name="ProtocolVersion" type="i" access="read"/>
    <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
    </interface></node>""")

    def call(dest, path, interface, method, args):
        return bus.call_sync(dest,path,interface,method,args,None,0,4000,None).unpack()

    def receive(conn, sender, obj, interface, method, args, reply):
        if method == "RegisterStatusNotifierItem":
            item, = args.unpack()
            registrations.append((sender,item) if item.startswith("/") else (item,"/StatusNotifierItem"))
            reply.return_value(V("()", ()))
            return
        _, opts = args.unpack()
        requested.append(opts["interactive"])
        request = root+"/request/"+sender[1:].replace(".","_")+"/"+opts["handle_token"]
        reply.return_value(V("(o)", (request,)))
        conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",
                         V("(ua{sv})",(0,{"uri":V("s",image_file.as_uri())})))

    def prop(conn, sender, path, interface, key):
        return {"IsStatusNotifierHostRegistered":V("b",True), "ProtocolVersion":V("i",0),
                "RegisteredStatusNotifierItems":V("as",[s+p for s,p in registrations])}[key]

    for service in ("org.freedesktop.portal.Desktop", watcher):
        assert call(dbus,"/org/freedesktop/DBus",dbus,"RequestName",V("(su)",(service,4))) == (1,)
    bus.register_object(root,xml.interfaces[0],receive)
    bus.register_object("/StatusNotifierWatcher",xml.interfaces[1],receive,prop)
    origin = Gtk.Window(title="FlyPin isolated input receiver")
    origin.set_default_size(1090,700)
    events = []
    origin.connect("key-press-event",lambda _,e: events.append(Gdk.keyval_name(e.keyval)))
    origin.show_all()
    clip = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    app = None

    def snap(label=None):
        # Ubuntu builds of PIL need not include the optional XCB extension.
        capture = Path.home()/"weston-frame.png"
        sp.run(["scrot","-o",str(capture)],env=host,timeout=4,check=True)
        with Image.open(capture) as desktop:
            screen = desktop.crop((x,y,x+1600,y+1000)).convert("RGB")
        capture.unlink()
        if label:
            screen.save(out/(label+".png"))
        return screen

    def wait(check, label, timeout=9):
        stop = time.monotonic()+timeout
        while True:
            for _ in range(24):
                if not GLib.MainContext.default().iteration(False):
                    break
            if app is not None and app.poll() is not None:
                raise RuntimeError((label,"FlyPin exited",app.returncode))
            if check():
                return
            if time.monotonic() > stop:
                raise TimeoutError((label,origin.is_active(),requested,registrations,events))
            time.sleep(.035)

    def settle(duration):
        end = time.monotonic()+duration
        wait(lambda:time.monotonic() >= end, "settle")

    def key(k):
        xd("key","--delay",85,k)
        settle(.15)

    def open_picker(step):
        assert origin.is_active()
        if name == "direct":
            data, = call(uid,path,"org.freedesktop.DBus.Properties","GetAll",V("(s)",(sni,)))
            menu = data["Menu"]
            iface = "com.canonical.dbusmenu"
            _, layout = call(uid,menu,iface,"GetLayout",V("(iias)",(0,-1,["label"])))
            action, = [i for i,p,_ in layout[2] if p.get("label","").startswith("截图并复制")]
            call(uid,menu,iface,"Event",V("(isvu)",(action,"clicked",V("s",""),0)))
        else:
            call(uid,path,sni,"Activate",V("(ii)",(80,80)))
        wait(lambda:len(requested) == step and not origin.is_active(),"tray → portal → picker",14)
        settle(.8)
        assert requested == [True]*step
        snap("picker-"+str(step))

    def verify_focus():
        wait(origin.is_active,"original GTK window focus")
        settle(.35)
        assert origin.is_active()
        before = len(events)
        key("F6")
        wait(lambda:len(events)>before,"source receives next key")
        assert events[before:] == ["F6"], events

    def drag():
        xd("mousemove", x+250, y+170, "sleep", ".1", "mousedown",1, "sleep", ".18",
           "mousemove",x+670,y+330,"sleep",".1","mousemove",x+1090,y+500,"sleep",".12","mouseup",1)
        settle(.6)
        if name != "direct":
            frame = snap("drag")
            visible = sum(min(px)>185 for px in frame.crop((426,517,1082,540)).getdata())
            assert not origin.is_active() and visible > 5000, ("missing toolbar",visible)
            for p in ((367,297),(640,245),(925,442)):
                assert frame.getpixel(p) == reference.getpixel(p), (p,frame.getpixel(p))
            assert frame.getpixel((1180,315)) != SOURCE, "missing shade"

    def check_alt_guides(phase):
        # Keep the pointer off the toolbar. At (850,404) the 113px lens
        # samples solid gold, while its 11px centre border is theme mint.
        xd("mousemove",x+850,y+404)
        settle(.4)
        base = snap(phase+"-base")
        bands = [(410,402,780,407), (866,281,983,399)]
        limits = [100,300]
        if phase == "after":
            # Dashed vertical centre and right edge beyond the selection.
            bands.extend([(668,200,673,310), (1088,565,1093,770)])
            limits.extend([25,50])
        before = [base.crop(box).getdata() for box in bands]

        def observe(label, held):
            stop = time.monotonic()+4
            while True:
                settle(.16)
                frame = snap()
                counts = [sum(a!=b for a,b in zip(original,frame.crop(box).getdata()))
                          for box,original in zip(bands,before)]
                visible = all(n>limit for n,limit in zip(counts,limits))
                if (held and visible) or (not held and not any(counts)):
                    break
                if time.monotonic()>stop:
                    frame.save(out/(phase+"-"+label+".png"))
                    raise TimeoutError((phase,label,counts,"origin active",origin.is_active()))
            frame.save(out/(phase+"-"+label+".png"))
            if held:
                assert frame.getpixel((924,339)) == (247,203,75), (phase,label,"lens colour")
                mint = frame.getpixel((919,339))
                assert mint in ((20,104,79),(124,238,192)), (phase,label,"lens border",mint)
                assert all(frame.getpixel(p)==mint for p in ((929,339),(924,334),(924,344))), "11x lens"
            return counts

        for mode in ("release","switch"):
            other = None
            xd("keydown","Alt_L")
            try:
                counts = observe(mode+"-held",True)
                if mode == "switch":
                    # Weston grants focus to a newly mapped toplevel. Use a
                    # small undecorated GTK window to keep the picker visible.
                    other = Gtk.Window(title="FlyPin Alt focus receiver")
                    other.set_decorated(False)
                    other.set_default_size(4,4)
                    received = []
                    other.connect("key-press-event",lambda _,event: received.append(
                        (Gdk.keyval_name(event.keyval),bool(event.state & Gdk.ModifierType.MOD1_MASK))))
                    other.show_all()
                    wait(other.is_active,phase+" GTK focus while holding Alt")
                    key("j")
                    wait(lambda:received,phase+" GTK receives key with Alt held")
                    assert received == [("j",True)], (phase,received)
                    observe("away",False)
                    assert other.is_active(), "lost GTK focus before Alt release"
            finally:
                xd("keyup","Alt_L")
                if other is not None:
                    settle(.15)
                    other.destroy()
            settle(.3)
            observe(mode+"-cleared",False)
            assert not origin.is_active(), (phase,mode,"picker lost focus")
            print(f"::notice title=wayland Alt {phase} {mode}::changed pixels={counts}, cleared to baseline")

    def check_save_cancel():
        # The picker can disappear before the cold save dialog and preview
        # finish rendering. Observe the same key press until both are visible.
        # Never resend Ctrl+S: the next press could save an actual file.
        started = time.monotonic()
        key("ctrl+s")
        samples = []
        while True:
            settle(.24)
            frame = snap()
            colors = {rgb:n for n,rgb in frame.getcolors(frame.width*frame.height)}
            accent = max(colors.get((20,104,79),0), colors.get((124,238,192),0))
            preview = colors.get(SOURCE,0)
            patches = (colors.get((23,199,120),0), colors.get((247,203,75),0))
            elapsed = time.monotonic()-started
            state = (round(elapsed,2),accent,preview,*patches,origin.is_active())
            samples.append(state)
            print("save elapsed, button, preview, green, yellow, GTK active", *state)
            if accent > 5000 and preview > 25000 and min(patches) > 1000 and not origin.is_active():
                frame.save(out/"save.png")
                break
            if elapsed > 12:
                top = sorted(colors, key=colors.get, reverse=True)[:4]
                archives = len(list(Path("env/data/history").glob("*.flypin")))
                raise TimeoutError(("save never rendered",samples[0],state,top,"archives",archives,events))
        key("Escape")
        verify_focus()
        assert history.read_bytes() == original_history, "cancel changed the remembered export destination"
        assert not list(exports.iterdir()) and set(Path.home().rglob("*.png")) == initial_images, "unexpected export"
        print(f"::notice title=wayland save appearance::first={samples[0]} ready={samples[-1]}")

    try:
        wait(origin.is_active,"GTK focus before startup")
        app = sp.Popen(["./FlyPin.Save"])
        wait(lambda:registrations,"Wayland tray registration",14)
        uid,path = registrations[-1]
        assert call(dbus,"/org/freedesktop/DBus",dbus,"GetConnectionUnixProcessID",V("(s)",(uid,))) == (app.pid,)
        settle(.7)
        assert origin.is_active() and not requested
        if name == "color-copy":
            for step,(command,text) in enumerate((("c","#384A62"),("shift+c","rgb(56, 74, 98)")),1):
                open_picker(step)
                xd("mousemove",x+570,y+330,"sleep",".1","mousemove",x+680,y+335)
                settle(.3)
                key(command)
                verify_focus()
                actual = clip.wait_for_text()
                assert actual == text, (command,actual,text)
        else:
            open_picker(1)
            if name == "alt-guides":
                check_alt_guides("before")
            drag()
            if name == "save-cancel":
                check_save_cancel()
            else:
                if name == "alt-guides":
                    check_alt_guides("after")
                    key("ctrl+c")
                elif name != "direct":
                    key({"tray-escape":"Escape","enter":"Return","copy":"ctrl+c"}[name])
                verify_focus()
            if name in ("tray-escape","save-cancel"):
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
            else:
                pixels = clip.wait_for_image()
                assert pixels, "GTK did not receive an image"
                result = Image.open(io.BytesIO(pixels.save_to_bufferv("png",[],[])[1])).convert("RGB")
                result.save(out/"clipboard.png")
                assert result.size == (840,330) and result.tobytes() == reference.crop(BOX).tobytes(), result.size
        assert requested == [True]*(2 if name == "color-copy" else 1)
        snap("returned")
        detail = {"tray-escape":"F10-05 visible toolbar, one Escape, clipboard untouched",
                  "color-copy":"F01-13 GTK read #384A62 and rgb(56, 74, 98)",
                  "direct":"F01-02 tray direct release, GTK 840x330 all pixels",
                  "copy":"F01-25 Ctrl+C, GTK 840x330 all pixels",
                  "enter":"F01-25 Enter, GTK 840x330 all pixels",
                  "alt-guides":"F01-15 Alt release and GTK focus switch before and after drag, GTK 277200 clean pixels",
                  "save-cancel":"Ctrl+S preview and button, Escape, no PNG or clipboard changes"}[name]
        detail += ", original GTK focus and F6 restored, private portal and tray"
        (out/"checks.txt").write_text(detail+"\nPASS\n",encoding="utf-8")
        print(f"::notice title=wayland {name}::PASS {detail}")
    except Exception as exc:
        print(f"::error title=wayland {name}::{str(exc)[:350]}")
        snap("failure")
        raise
    finally:
        if app is not None and app.poll() is None:
            app.terminate()
            app.wait(timeout=5)
        origin.destroy()


if __name__ == "__main__":
    if not (os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
            and os.geteuid() and __debug__):
        sys.exit("Only for disposable GitHub-hosted Linux desktops")
    if sys.argv[1] == "--seat":
        seat(sys.argv[2],Path(sys.argv[3]))
    else:
        run_cases()

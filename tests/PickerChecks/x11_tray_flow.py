"""CI-only end-to-end checks for the portable Linux application on an empty Xvfb desktop."""
import ctypes as c
import io
import os
from pathlib import Path
import subprocess as sp
import sys
import time
import tkinter as tk
from gi.repository import Gio, GLib
from PIL import Image

if not (os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("FLYPIN_XVFB") == "1" and os.getenv("DISPLAY") and not os.getenv("WAYLAND_DISPLAY")):
    raise RuntimeError("Dedicated CI Xvfb desktop required")

binary = Path(sys.argv[1]).resolve(strict=True)
scenario = sys.argv[2] if len(sys.argv) == 3 else "tray-host"
assert scenario in ("tray-host", "fullscreen", "maximized", "fullscreen-keys", "classic-save")
out = Path("artifacts/parity/x11", scenario).resolve()
out.mkdir(parents=True)
os.environ.update({k: str(out / "profile" / k) for k in ("HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME")})
Path(os.environ["HOME"]).mkdir(parents=True)

bus = Gio.bus_get_sync(Gio.BusType.SESSION)
watcher = "org.kde.StatusNotifierWatcher"
item = "org.kde.StatusNotifierItem"
dbus = "org.freedesktop.DBus"
dbus_path = "/org/freedesktop/DBus"
V = GLib.Variant
registered = []
queried = set()
node = Gio.DBusNodeInfo.new_for_xml("""<node>
<interface name="org.kde.StatusNotifierWatcher">
<method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
<property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
<property name="ProtocolVersion" type="i" access="read"/>
<property name="RegisteredStatusNotifierItems" type="as" access="read"/>
</interface></node>""")


def call(name, path, interface, method, args=None):
    return bus.call_sync(name, path, interface, method, args, None, 0, 4000, None).unpack()


def receive(conn, sender, path, interface, method, args, reply):
    value, = args.unpack()
    registered.append((sender, value) if value.startswith("/") else (value, "/StatusNotifierItem"))
    reply.return_value(V("()", ()))


def prop(conn, sender, path, interface, key):
    queried.add(key)
    return {"IsStatusNotifierHostRegistered": V("b", True), "ProtocolVersion": V("i", 0),
            "RegisteredStatusNotifierItems": V("as", [s+p for s,p in registered])}[key]


def xd(*args):
    return sp.check_output(["xdotool", *map(str, args)], timeout=4, text=True).strip()


def tree():
    return sp.check_output(["xwininfo", "-root", "-tree"], timeout=3).decode(errors="replace")


def visible_window(title):
    # Read UTF-8 titles, including _NET_WM_NAME on clients without a legacy WM_NAME.
    for line in tree().splitlines():
        if f'"{title}"' in line and '"FlyPin.Save"' in line:
            state = sp.run(["xwininfo","-id",line.split()[0]], capture_output=True, timeout=3)
            if b"IsViewable" in state.stdout:
                return line.strip()
    return ""


def selector():
    return visible_window("选择截图区域")


def wait(check, label, timeout=8):
    start = time.monotonic()
    while not check():
        if proc.poll() is not None or time.monotonic() - start > timeout:
            titles = [s.strip() for s in tree().splitlines() if '"' in s and "isolated tray origin" not in s]
            (out/"windows.txt").write_text(tree(), encoding="utf-8")
            focus = sp.run(["xdotool","getactivewindow"],capture_output=True,text=True,timeout=3)
            raise RuntimeError((label, proc.poll(), registered, focus.stdout.strip(), titles[:6]))
        GLib.MainContext.default().iteration(False)
        window.update()
        time.sleep(.02)


def settle(seconds):
    start = time.monotonic()
    wait(lambda: time.monotonic()-start > seconds, "settle")


def clipboard(size):
    def copied():
        data = sp.run(["xclip", "-selection", "clipboard", "-o", "-t", "image/png"], capture_output=True, timeout=3)
        if data.returncode:
            return False
        im = Image.open(io.BytesIO(data.stdout))
        if im.size == size:
            images.append(im.convert("RGB"))
            return True
        return False
    images = []
    wait(copied, f"PNG {size}")
    return images[-1]


def drag(x, y, x2, y2):
    xd("mousemove", x, y, "mousedown", "1", "sleep", "0.08", "mousemove", x2, y2, "sleep", "0.08", "mouseup", "1")
    settle(.2)


def cursor_pixels():
    class Cursor(c.Structure):
        _fields_ = [("x", c.c_short), ("y", c.c_short), ("w", c.c_ushort), ("h", c.c_ushort),
                    ("hx", c.c_ushort), ("hy", c.c_ushort), ("serial", c.c_ulong),
                    ("pixels", c.POINTER(c.c_ulong))]
    x11 = c.CDLL("libX11.so.6")
    fixes = c.CDLL("libXfixes.so.3")
    x11.XOpenDisplay.restype = c.c_void_p
    display = c.c_void_p(x11.XOpenDisplay(None))
    assert display.value
    fixes.XFixesGetCursorImage.restype = c.POINTER(Cursor)
    pointer = fixes.XFixesGetCursorImage(display)
    try:
        cur = pointer.contents
        assert 0 < cur.w <= 512 and 0 < cur.h <= 512
        result = {}
        for i in range(cur.w * cur.h):
            pixel = cur.pixels[i]
            if (pixel >> 24) & 255 == 255:
                result[cur.x-cur.hx+i%cur.w, cur.y-cur.hy+i//cur.w] = tuple((pixel>>n)&255 for n in (16,8,0))
        return result
    finally:
        x11.XFree(pointer)
        x11.XCloseDisplay(display)


def fullscreen_keys(state):
    # Only the two commands on our own empty Tk fixture. Never inspect text input.
    events = []
    for key in ("Escape", "Return"):
        for edge in ("KeyPress", "KeyRelease"):
            window.bind(f"<{edge}-{key}>", lambda _, k=key, e=edge: events.append((k,e)))

    def focused(stage):
        active = xd("getactivewindow")
        with (out/"focus.txt").open("a") as evidence:
            print(stage, "active", active, "origin", origin, "selector", selector(), "fixture", events, file=evidence)
        assert active == origin and "_NET_WM_STATE_FULLSCREEN" in state(), stage

    def no_copy():
        result = sp.run(["xclip", "-selection", "clipboard", "-o", "-t", "image/png"],
                        stdout=sp.PIPE, stderr=sp.DEVNULL, timeout=3)
        assert not result.stdout, "copied before Return release"

    for key in ("Escape", "Return"):
        events.clear()
        focused("before "+key)
        xd("key","F1")
        wait(selector, "fullscreen F1 before "+key, 14)
        settle(.42)
        drag(250,170,1090,500)
        selected = selector()
        assert selected, key+" selection missing"
        focused("selected "+key)
        xd("keydown",key)
        try:
            # Hold through the server repeat delay. A repeat is not a release.
            settle(.92)
            focused("held "+key)
            assert selector() == selected and not events, ("early action or leak", key, events)
            no_copy()
        finally:
            xd("keyup",key)
        wait(lambda: not selector(),key+" release closes selection")
        settle(.18)
        focused("released "+key)
        assert not events, ("selection command reached origin",key,events)
        if key == "Escape":
            no_copy()
        else:
            image = clipboard((840,330))
            assert image.getcolors(2) == [(840*330,background)], "selection included marks, controls or unrelated pixels"
            image.save(out/"confirmed.png")
        # Same key now belongs entirely to the source, before a new F1.
        xd("key",key)
        wait(lambda: len(events)>=2, key+" command released back to fixture")
        assert events == [(key,"KeyPress"), (key,"KeyRelease")], events
        focused("returned "+key)
        with (out/"checks.txt").open("a") as checks:
            print("F01-36",key,"held, release, source retains focus and receives next command",file=checks)
    with (out/"checks.txt").open("a") as checks:
        print("F01-36 Escape cancels without copying; second F1 Enter yields clean 840x330 PNG\nPASS",file=checks)
    print("::notice title=x11 fullscreen-keys::PASS Escape and Return only on release, focus retained, plain PNG and commands returned")


def source_focus(mode):
    # Inspect only events sent to this empty fixture on the isolated virtual desktop.
    full = mode in ("fullscreen", "fullscreen-keys")
    flags = "fullscreen" if full else "maximized_vert,maximized_horz"
    sp.run(["wmctrl","-i","-r",hex(int(origin)),"-b","add,"+flags], check=True, timeout=4)
    def state():
        return sp.check_output(["xprop","-id",origin,"_NET_WM_STATE"], timeout=3, text=True)
    wait(lambda: all(("_NET_WM_STATE_"+x.upper()) in state() for x in flags.split(",")), "origin "+mode)
    settle(.35)
    assert ("_NET_WM_STATE_FULLSCREEN" in state()) == full
    if mode == "fullscreen-keys":
        fullscreen_keys(state)
        return
    events = []
    window.bind("<Button-5>", lambda e: events.append("wheel"))
    window.bind("<KeyPress-F6>", lambda e: events.append("F6"))
    window.bind("<KeyPress-Escape>", lambda e: events.append("Escape"))
    def sample(mark):
        active = xd("getactivewindow")
        with (out/"focus.txt").open("a") as evidence:
            print(mark, "active", active, "origin", origin, "selector", selector(), "fixture", events, file=evidence)
        return active
    for i in (1, 2):
        assert sample("before") == origin
        xd("key","F1")
        wait(selector, f"{mode} F1 {i}", 14)
        settle(.42)
        xid = str(int(selector().split()[0], 16))
        drag(250,170,1090,500)
        active = sample("after drag")
        assert selector(), f"{mode}: no selection after drag"
        if i == 1:
            screenshot = out/"drag.png"
            sp.run(["scrot",str(screenshot)],check=True,timeout=4)
            with Image.open(screenshot) as frame:
                # Distinguish a visible floating toolbar from one buried below the origin.
                light = sum(min(rgb)>185 for rgb in frame.convert("RGB").crop((426,517,1082,540)).getdata())
                assert light > 5000, ("toolbar not visible",light,active,origin,xid)
            assert active == (origin if full else xid), ("drag focus",active,origin,xid)
            xd("mousemove",540,365,"click",5,"key","F6")
            settle(.2)
            sample("during")
            assert events == (["F6"] if full else []), ("input owner",events)
        if full: xd("mousemove",480,345,"click",3)
        else: xd("key","Escape")
        wait(lambda: not selector(),f"cancel {mode} {i}")
        wait(lambda: xd("getactivewindow")==origin, f"restore {mode} {i}")
        settle(.18)
        assert "Escape" not in events
        assert ("_NET_WM_STATE_FULLSCREEN" in state()) == full
    xd("mousemove",550,370,"click",5)
    wait(lambda:"wheel" in events,"wheel back at origin")
    sample("closed")
    print(f"::notice title=x11 focus {mode}::PASS two global F1 selections, toolbar pixels, F6, wheel, "
          + ("right click" if full else "Escape") + ", original focus")
    (out/"checks.txt").write_text(mode+" source focus, cancel, repeat and wheel\nPASS\n")
def classic_save():
    # Use the production executable, physical X events and a private HOME.
    # Verify the file itself. A save window opening is not sufficient.
    def saving():
        line = visible_window("保存图片")
        return str(int(line.split()[0], 16)) if line else ""
    def screen(name):
        sp.run(["scrot",str(out/name)],check=True,timeout=5)

    xd("key","F1")
    wait(selector,"global F1",15)
    settle(.5)
    drag(250,170,1090,500)
    settle(.35)
    selected = selector()
    assert selected and not saving(), "release must not open save"
    for key in ("p","o","t","q","shift+l"):
        xd("key",key)
        settle(.12)
        assert selector()==selected and not saving(), ("unexpected selection command",key)
    xd("mousemove",479,531,"click","1")
    settle(.18)
    drag(860,325,480,325)
    xd("mousemove",1200,700)
    settle(.4)
    screen("annotate.png")
    sample = Image.open(out/"annotate.png").convert("RGB").getpixel((670,325))
    assert sample!=background, ("arrow missing",sample)
    xd("key","ctrl+s")
    wait(saving,"explicit save",12)
    wait(lambda: not selector(), "selection closed on Save")
    wait(lambda: xd("getactivewindow") == saving(), "save filename receives focus")
    settle(.7)
    screen("save.png")
    xd("key","ctrl+a","type","--delay","32","FlyPinProof")
    settle(.3)
    xd("key","Return")
    home=Path(os.environ["HOME"])
    def exports():
        return [p for p in home.rglob("FlyPinProof.*") if p.suffix.lower()==".png"]
    wait(exports, "exported PNG",12)
    wait(lambda: not saving(),"save window closed")
    file,=exports()
    with Image.open(file) as result:
        png=result.convert("RGB")
        assert png.size==(840,330) and png.getpixel((50,50))==background
        assert png.getpixel((420,155))==sample, ("export differs from ink",sample,png.getpixel((420,155)))
    (out/"checks.txt").write_text("F01-04 F01-21 F02 F03 F10-05 F1, actual pointer selection, ignored keys, arrow and explicit Ctrl+S file pixels\nPASS\n")
    print("::notice title=x11 classic-save::PASS production F1, real drag, five inert shortcuts, arrow, Ctrl+S and saved PNG")


assert call(dbus, dbus_path, dbus, "RequestName", V("(su)", (watcher, 4))) == (1,)
bus.register_object("/StatusNotifierWatcher", node.interfaces[0], receive, prop)
window = tk.Tk()
window.title("FlyPin isolated tray origin")
window.geometry("1400x860+30+32")
window.configure(bg="#384a62")
window.update()
origin = xd("search", "--onlyvisible", "--name", "^FlyPin isolated tray origin$")
xd("windowactivate", origin)
background = (56,74,98)
stage = "startup"
try:
    with sp.Popen([str(binary)], cwd=binary.parent) as proc:
        try:
            wait(lambda: registered and call(dbus, dbus_path, dbus, "NameHasOwner",
                V("(s)", (registered[-1][0],)))[0], stage, 15)
            uid, path = registered[-1]
            assert call(dbus, dbus_path, dbus, "GetConnectionUnixProcessID", V("(s)", (uid,))) == (proc.pid,)
            wait(lambda: "IsStatusNotifierHostRegistered" in queried, "tray host query")
            wait(lambda: xd("getactivewindow")==origin, "foreground at launch")
            settle(.5)
            values, = call(uid, path, "org.freedesktop.DBus.Properties", "GetAll", V("(s)", (item,)))
            assert values["Status"] == "Active"
            menu = values["Menu"]
            menu_interface = "com.canonical.dbusmenu"
            if scenario == "classic-save":
                stage = scenario
                classic_save()
                sys.exit(0)
            if scenario != "tray-host":
                stage = scenario
                source_focus(scenario)
                sys.exit(0)
            stage = "tray primary action"
            call(uid,path,item,"Activate",V("(ii)",(80,80)))
            wait(selector,stage,15)
            settle(.4)
            drag(250,170,1090,500)
            assert selector(), "primary drag must leave toolbar"
            # 840 px selection. 1.0.1 places the 669 px strip against its right edge.
            xd("mousemove",479,531,"click","1")
            settle(.12)
            drag(860,325,480,325)
            xd("mousemove",810,531)
            settle(.55)
            sp.run(["scrot", str(out/"before.png")], check=True, timeout=5)
            before = Image.open(out/"before.png").convert("RGB")
            assert before.getpixel((670,325)) != background, ("no arrow", before.size, before.getpixel((670,325)))
            samples = cursor_pixels()
            stage = "nested F1"
            xd("key","F1")
            wait(lambda: "第 1 层" in selector(),stage)
            settle(.22)
            xd("key","ctrl+a","sleep","0.12","key","Return")
            wait(lambda: not selector(), "nested return")
            image = clipboard(before.size)
            image.save(out/"nested.png")
            wait(lambda: xd("getactivewindow")==origin,"focus after nested copy")
            stage = "tray direct copy"
            _, layout = call(uid, menu, menu_interface, "GetLayout", V("(iias)", (0, -1, ["label","enabled"])))
            def click(text):
                action, = [index for index,props,_ in layout[2] if props.get("label","").startswith(text)]
                call(uid, menu, menu_interface, "Event", V("(isvu)", (action, "clicked", V("s",""), 0)))

            click("截图并复制")
            wait(selector,stage)
            settle(.25)
            drag(260,185,600,405)
            wait(lambda:not selector(),"direct drag closes picker")
            direct = clipboard((340,220))
            wait(lambda:xd("getactivewindow")==origin,"focus after immediate copy")
            assert direct.getcolors(2) == [(340*220,background)], direct.getcolors(2)
            print("::notice title=x11 F01-02::PASS portable tray Activate retains picker, menu direct PNG and source focus")
            stage = "second layer contents"
            def same(box, minimum):
                xs,ys,xe,ye=box
                coordinates=[(x,y) for x in range(xs,xe) for y in range(ys,ye)]
                ratio=sum(before.getpixel(q)==image.getpixel(q) for q in coordinates)/len(coordinates)
                print(box,ratio)
                assert ratio>=minimum,(box,ratio)
            same((540,318,790,332),.97)
            same((430,515,768,545),.9)
            same((770,561,847,578),.85)
            assert image.getpixel((670,325))!=background and image.getpixel((670,325))==before.getpixel((670,325))
            assert any(min(image.getpixel((x,569)))>190 for x in range(776,843)), "missing hover tip"
            changed={p:rgb for p,rgb in samples.items() if before.getpixel(p)!=rgb}
            hits=sum(image.getpixel(p)==rgb for p,rgb in changed.items())
            assert len(changed)>8 and hits>=.90*len(changed),(hits,len(changed))
            print(f"::notice title=x11 F01-33::PASS actual F1, marked pixels, toolbar, hover tip, {hits}/{len(changed)} cursor pixels")
        finally:
            if proc.poll() is None:
                proc.terminate()
                proc.wait(timeout=5)
except Exception as error:
    print(f"::error title=x11 tray {stage}::{str(error)[:380]}")
    raise
finally:
    window.destroy()

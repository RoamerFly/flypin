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
from PIL import Image, ImageChops

if not (os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("FLYPIN_XVFB") == "1" and os.getenv("DISPLAY") and not os.getenv("WAYLAND_DISPLAY")):
    raise RuntimeError("Dedicated CI Xvfb desktop required")

binary = Path(sys.argv[1]).resolve(strict=True)
scenario = sys.argv[2] if len(sys.argv) == 3 else "tray-host"
question_scenarios = ("question-web", "question-chat", "question-fullscreen", "question-transition")
picker_scenarios = ("tray-escape", "color-copy", "cursor-125", "cursor-200", "cursor-125-right",
                    "frozen-pointer", "refresh-source", "alt-guides",
                    "startup-conflict", "legacy-conflict", "repeat-launch", "repeat-delay", "tray-switches")
assert scenario in ("tray-host", "fullscreen", "maximized", "fullscreen-keys", "classic-save", *picker_scenarios, *question_scenarios)
out = Path("artifacts/parity/x11", scenario).resolve()
out.mkdir(parents=True)
os.environ.update({k: str(out / "profile" / k) for k in ("HOME", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "XDG_DATA_HOME")})
Path(os.environ["HOME"]).mkdir(parents=True)
if scenario.startswith("cursor-"):
    scale = int(scenario.split("-")[1])/100
    os.environ["AVALONIA_SCREEN_SCALE_FACTORS"] = str(scale)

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


def observe(*args):
    # A native dialog can vanish between XQueryTree and XGetWindowAttributes.
    # Openbox can also briefly have no _NET_ACTIVE_WINDOW during this handoff.
    # Repeat the observation only. Never repeat input or accept a failed read
    # as evidence that a dialog disappeared or focus returned.
    for attempt in range(8):
        result = sp.run(args, capture_output=True, timeout=3)
        if result.returncode == 0 and result.stdout.strip():
            return result.stdout.decode(errors="replace")
        detail = result.stderr.decode(errors="replace").strip().replace("\n"," ")[:170]
        with (out/"observations.txt").open("a", encoding="utf-8") as log:
            print(*args, "attempt", attempt+1, "exit", result.returncode, detail, file=log)
        time.sleep(.035)
    raise RuntimeError(("X11 read failed",args,result.returncode,detail))


def xd(*args):
    if args == ("getactivewindow",):
        return observe("xdotool","getactivewindow").strip()
    return sp.check_output(["xdotool", *map(str, args)], timeout=4, text=True).strip()


def tree():
    return observe("xwininfo", "-root", "-tree")


def visible_window(title):
    # Read UTF-8 titles, including _NET_WM_NAME on clients without a legacy WM_NAME.
    for line in tree().splitlines():
        if f'"{title}"' in line and '"FlyPin.Save"' in line:
            state = sp.run(["xwininfo","-id",line.split()[0]], capture_output=True, timeout=3)
            if state.returncode:
                if line.strip() in tree():
                    raise RuntimeError(("Cannot determine selector visibility",state.stderr[:150]))
                continue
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


def log_step(*values):
    with (out/"checks.txt").open("a", encoding="utf-8") as evidence:
        print(*values, file=evidence)
    print(*values, flush=True)


def screenshot(name):
    path = out/(name+".png")
    sp.run(["scrot", str(path)], check=True, timeout=5)
    with Image.open(path) as im:
        return im.convert("RGB")


def start_picker(tray=False):
    wait(lambda: xd("getactivewindow") == origin, "focus at start")
    if tray:
        call(uid, path, item, "Activate", V("(ii)", (80, 80)))
    else:
        xd("key", "F1")
    wait(selector, "tray activation" if tray else "global F1", 15)
    xid = str(int(selector().split()[0], 16))
    wait(lambda: xd("getactivewindow") == xid, "picker focus")
    settle(.42)
    return xid


def finish_picker():
    wait(lambda: not selector(), "picker closed")
    wait(lambda: xd("getactivewindow") == origin, "original window active")
    assert not visible_window("保存图片")
    settle(.15)


def tray_labels():
    _, layout = call(uid, menu, menu_interface, "GetLayout", V("(iias)", (0, -1, ["label","visible"])))
    return [p["label"] for _,p,_ in layout[2] if p.get("visible",True) and p.get("label")]


def tray_click(label):
    _, layout = call(uid, menu, menu_interface, "GetLayout", V("(iias)", (0, -1, ["label","enabled"])))
    action, = [i for i,p,_ in layout[2] if p.get("label") == label and p.get("enabled",True)]
    call(uid, menu, menu_interface, "Event", V("(isvu)", (action, "clicked", V("s",""), 0)))
    settle(.35)


def tray_switches():
    keys = []
    window.bind("<KeyPress-F1>", lambda _:keys.append("F1"))
    disable = "禁用全局快捷键"
    pause = "全屏时暂停快捷键"
    data = binary.parent/"env/data"
    prefs = "FlyPin 设置"
    def normal_key():
        keys.clear()
        assert xd("getactivewindow") == origin
        xd("key","F1")
        wait(lambda:keys,"ordinary F1 reaches external application")
        settle(.65)
        assert keys == ["F1"] and not selector() and not visible_window("FlyPin · 截图与复拍")
    def stored(global_state,pause_state):
        assert (data/"global-f1").read_bytes() == global_state
        assert (data/"pause-fullscreen").read_bytes() == pause_state
    tray_click(disable)
    tray_click(pause)
    stored(b"0",b"1")
    normal_key()
    log_step("F10-08 disabled and paused via tray while hidden, F1 reached source")
    tray_click("配置…")
    wait(lambda:visible_window(prefs),"preferences dialog")
    xid = visible_window(prefs).split()[0]
    # Seventh navigation button, 38 DIP stride below the title.
    xd("mousemove","--window",xid,86,306,"sleep",".1","click",1,"mousemove",50,100)
    settle(.4)

    def rails(label):
        # Both switches are 54x27. Count their actual green/neutral fills
        # independently from persisted state and from the tray checkboxes.
        snap = screenshot(label)
        geo = observe("xwininfo","-id",xid)
        def coordinate(axis):
            return int(next(line.split(":")[1] for line in geo.splitlines()
                            if "Absolute upper-left "+axis in line))
        x,y = coordinate("X"),coordinate("Y")
        state = []
        for dy in (126,192):
            pixels = list(snap.crop((x+711,y+dy-20,x+802,y+dy+20)).getdata())
            off = pixels.count((69,99,92))
            on = max(pixels.count((20,104,79)),pixels.count((124,238,192)))
            assert max(off,on)>530 and min(off,on)<100, (label,dy,off,on,x,y)
            state.append(on>off)
        log_step("F10-08 settings",label,state)
        return state

    assert rails("paused") == [False,True]
    tray_click(disable)
    assert rails("enabled") == [True,True]
    tray_click(pause)
    assert rails("unpaused") == [True,False]
    tray_click(pause)
    assert rails("restored") == [True,True]
    xd("key","Escape")
    wait(lambda:not visible_window(prefs),"cancel settings")
    stored(b"1",b"1")
    xd("windowactivate",origin)
    def fullscreen(enable):
        sp.run(["wmctrl","-i","-r",hex(int(origin)),"-b",("add" if enable else "remove")+",fullscreen"],
               check=True, timeout=4)
        wait(lambda:("_NET_WM_STATE_FULLSCREEN" in observe("xprop","-id",origin,"_NET_WM_STATE")) == enable,
             "external fullscreen state")
        settle(.85)
    fullscreen(True)
    normal_key()
    fullscreen(False)
    start_picker()
    xd("key","Escape")
    finish_picker()
    assert keys == ["F1"]
    stored(b"1",b"1")
    log_step("F10-08 fullscreen F1 at source, normal F1 resumed after fullscreen, choices retained")


def reserve_f1():
    # Own exactly one unmapped chord on the disposable Xvfb before FlyPin
    # starts. Closing the X connection releases the conflict atomically.
    x11 = c.CDLL("libX11.so.6")
    x11.XOpenDisplay.restype = c.c_void_p
    display = c.c_void_p(x11.XOpenDisplay(None))
    assert display.value
    code = x11.XKeysymToKeycode(display, 0xffbe)
    assert code
    x11.XGrabKey(display, code, 0, x11.XDefaultRootWindow(display), 0, 1, 1)
    x11.XSync(display,0)
    return lambda:x11.XCloseDisplay(display)


def startup_conflict():
    labels = tray_labels()
    log_step("F01-01 startup menu", labels[:5])
    def warning(values):
        return any("F1" in value and "已被占用" in value for value in values)
    assert warning(labels), labels[:5]
    assert any(s.startswith("截图 ") and s.endswith("F1") for s in labels)
    delay = "Ctrl+Shift+F10" if scenario == "legacy-conflict" else "Alt+1"
    assert any(s.startswith("自定义 / 延时截图") and s.endswith(delay) for s in labels), labels[:5]
    assert not visible_window("FlyPin · 截图与复拍") and not visible_window("保存图片")
    ready = screenshot("resident")
    assert ImageChops.difference(before_launch,ready).getbbox() is None, "cold launch changed the desktop"
    release_conflict()
    wait(lambda:not warning(tray_labels()), "automatic F1 rebind", 7)
    assert any(s.startswith("截图 ") and s.endswith("F1") for s in tray_labels())
    start_picker()
    assert "第 " not in selector() and not visible_window("FlyPin · 截图与复拍")
    drag(250,170,1090,500)
    snap = screenshot("after-rebind")
    assert snap.getpixel((410,270)) == background and snap.getpixel((1140,340)) != background
    xd("key","Escape")
    finish_picker()
    assert len(set(registered)) == 1
    if scenario == "legacy-conflict":
        assert settings.read_bytes() == legacy
    log_step("F01-01 F10-01",scenario, "tray F1 and", delay, "cold desktop unchanged,",
             "conflict visible then automatically cleared, one F1 and one Escape")


def repeat_launch():
    def forward(*args):
        with sp.Popen([binary,*args],cwd=binary.parent) as other:
            try:
                wait(lambda:other.poll() is not None, "forward "+str(args))
                assert other.returncode == 0, (args,other.returncode)
            finally:
                if other.poll() is None:
                    other.terminate()

    def only_resident(title):
        wait(lambda:visible_window(title), title)
        settle(.3)
        assert len(set(registered)) == 1 and proc.poll() is None
        assert not visible_window("保存图片") and not visible_window("FlyPin · 截图与复拍")
        handle = visible_window(title).split()[0]
        assert int(xd("getwindowpid",handle)) == proc.pid, ("wrong window owner",title)

    if scenario == "repeat-launch":
        forward()
        only_resident("FlyPin")
        screenshot("already-running")
        source = out/"中文 单图.png"
        rgb = (82,213,105)
        Image.new("RGB",(204,122),rgb).save(source)
        forward("--pin-file",source)
        only_resident("FlyPin 贴图")
        assert not visible_window("FlyPin"), "launch notice survived handoff"
        pin = screenshot("image-pin")
        assert sum(pixel == rgb for pixel in pin.getdata()) == 204*122, "forwarded image differs"
        log_step("F10-02 same resident",proc.pid,"received plain launch notice, then 204x122 image pin")
    forward("--capture-custom")
    only_resident("自定义截图")
    screenshot("delay")
    target = str(int(visible_window("自定义截图").split()[0],16))
    log_step("F10-02 delay owner",proc.pid,"target",target,"active",xd("getactivewindow"))
    wait(lambda:xd("getactivewindow") == target,"forwarded delay has focus")
    xd("key","Escape")
    wait(lambda:not visible_window("自定义截图"),"delay cancelled")
    xd("windowactivate",origin)
    start_picker()
    xd("key","Escape")
    finish_picker()
    assert len(set(registered)) == 1
    if scenario == "repeat-launch":
        assert visible_window("FlyPin 贴图")
    log_step("F10-02 forwarded delay, no save, one tray item and single F1 release")


def tray_escape():
    events = []
    window.bind("<KeyPress-Escape>", lambda e: events.append("Escape"))
    window.bind("<KeyPress-F6>", lambda e: events.append("F6"))
    xid = start_picker(tray=True)
    drag(250, 170, 1090, 500)
    settle(.3)
    selected = screenshot("tray-drag")
    light = sum(min(px) > 185 for px in selected.crop((426,517,1082,540)).getdata())
    assert light > 5000 and xd("getactivewindow") == xid, ("no toolbar or focus", light)
    assert selected.getpixel((670,325)) == background and selected.getpixel((1150,325)) != background
    xd("key", "Escape")
    finish_picker()
    xd("key", "F6")
    wait(lambda: events, "next key at source")
    assert events == ["F6"], events
    clip = sp.run(["xclip", "-selection", "clipboard", "-o", "-t", "TARGETS"],
                  capture_output=True, timeout=3)
    assert not clip.stdout, "Escape updated clipboard"
    log_step("F10-05 StatusNotifierItem.Activate, toolbar pixels", light,
             "one Escape, origin", origin, "received only F6, no clipboard output")


def copy_color(key, expected):
    xd("key", key)
    finish_picker()
    actual = sp.check_output(["xclip", "-selection", "clipboard", "-o", "-t", "UTF8_STRING"], timeout=3)
    assert actual == expected.encode("ascii"), (key, actual, expected)
    return expected


def color_copy():
    for key, text in (("c", "#384A62"), ("shift+c", "rgb(56, 74, 98)")):
        start_picker()
        xd("mousemove", 460, 360, "sleep", ".1", "mousemove", 650, 420)
        settle(.25)
        screenshot(key)
        log_step("F01-13", key, "at 650 420", copy_color(key, text), "closed, restored", origin)


def cursor_steps():
    # Distinguish every neighbour from the origin and any off-by-one result.
    x, y = 660, 460
    dots = tk.PhotoImage(width=13, height=13)
    for i in range(13):
        for j in range(13):
            dots.put(f"#{17*i:02x}{19*j:02x}e3", (i,j))
    tk.Label(window, image=dots, bd=0, highlightthickness=0, padx=0, pady=0).place(
        x=x-6-window.winfo_rootx(), y=y-6-window.winfo_rooty())
    settle(.2)
    source = screenshot("source")
    assert source.getpixel((x,y)) == (102,114,227)
    for key, dx, dy in (("w",0,-1), ("a",-1,0), ("s",0,1), ("d",1,0)):
        if scenario == "cursor-125-right" and key != "d":
            continue
        start_picker()
        xd("mousemove", x-35, y-20, "sleep", ".1", "mousemove", x, y)
        settle(.16)
        xd("key", key)
        settle(.2)
        px, py = x+dx, y+dy
        location = dict(line.split("=") for line in xd("getmouselocation","--shell").splitlines())
        actual = int(location["X"]), int(location["Y"])
        log_step("F01-14", scale, key, "X pointer", actual, "expected", (px,py))
        assert actual == (px,py)
        # The lens is 113 DIPs across. Check the live rendering so a scale
        # override silently ignored by the backend cannot count as a pass.
        before = screenshot(key+"-off")
        xd("key", "m")
        settle(.2)
        lens = screenshot(key+"-on")
        box = (px+6, py-270, px+290, py-4)
        rect = ImageChops.difference(before.crop(box), lens.crop(box)).getbbox()
        assert rect and all(abs(n-113*scale) <= 4 for n in (rect[2]-rect[0],rect[3]-rect[1])), (scale, rect)
        color = source.getpixel(actual)
        center = lens.getpixel((px+round(74*scale), py-round(65*scale)))
        assert center == color, (key,"lens",center,"source",color)
        text = copy_color("c", "#%02X%02X%02X" % color)
        log_step("F01-14", scale, key, "magnifier", rect, "pixel and clipboard", text)


def frozen_pointer():
    window.configure(cursor="crosshair")
    xd("mousemove", 570, 300)
    settle(.3)
    samples = cursor_pixels()
    changed = {p:rgb for p,rgb in samples.items() if rgb != background}
    assert len(changed) > 8
    start_picker()
    drag(250, 170, 1090, 500)
    xd("mousemove", 920, 355)
    settle(.3)
    off = screenshot("before-toggle")
    assert all(off.getpixel(p) == background for p in changed)
    xd("key", "grave")
    settle(.3)
    on = screenshot("with-original")
    xd("key", "Return")
    finish_picker()
    result = clipboard((840,330))
    result.save(out/"confirmed.png")
    for (x,y), rgb in changed.items():
        assert on.getpixel((x,y)) == result.getpixel((x-250,y-170)) == rgb, (x, y, rgb)
    outside = result.copy()
    outside.paste(background, (570-250-32,300-170-32,570-250+33,300-170+33))
    assert outside.getcolors(2) == [(840*330,background)], "unexpected pixels away from the original pointer"
    log_step("F01-17",len(changed),"original crosshair pixels at (570,300) in preview and PNG,",
             "no pointer at (920,355) or elsewhere")


def alt_guides():
    xid = start_picker()
    for phase in ("before", "after"):
        if phase == "after":
            drag(250,170,1090,500)
        xd("mousemove", 850, 404)
        settle(.45)
        base = screenshot(phase+"-base")
        # A strip through the pointer, away from the hint, key panel and lens.
        band = (410,402,780,407)
        def changes(frame, box=band):
            return sum(a != b for a,b in zip(base.crop(box).getdata(),frame.crop(box).getdata()))
        for mode in ("release","switch"):
            xd("keydown", "Alt_L")
            try:
                settle(.2)
                held = screenshot(phase+"-"+mode+"-held")
                count = changes(held)
                assert count > 100 and changes(held,(866,281,983,399)) > 100, (phase,mode,count)
                if phase == "after":
                    assert changes(held,(668,200,673,310)) > 25, "missing center"
                    assert changes(held,(1088,540,1093,770)) > 25, "missing extended edge"
                if mode == "switch":
                    xd("windowactivate", origin)
                    wait(lambda: xd("getactivewindow") == origin, "switch while Alt down")
                    settle(.25)
                    away = screenshot(phase+"-away")
                    assert selector() and changes(away) == 0, ("stale guide on deactivation",phase)
            finally:
                xd("keyup", "Alt_L")
            if mode == "switch":
                xd("windowactivate", xid)
                wait(lambda: xd("getactivewindow") == xid, "return to picker")
            settle(.25)
            cleared = screenshot(phase+"-"+mode+"-cleared")
            assert changes(cleared) == 0 and changes(cleared,(866,281,983,399)) == 0, (phase,mode)
            log_step("F01-15",phase,mode,"crosshair pixels",count,"cleared")
    xd("key","ctrl+c")
    finish_picker()
    image = clipboard((840,330))
    image.save(out/"confirmed.png")
    assert image.getcolors(2) == [(840*330,background)]
    log_step("F01-15 all 277200 exported pixels clean")


def refresh_source():
    # Scroll a real backing canvas while the picker owns focus.
    canvas = tk.Canvas(window, bd=0, highlightthickness=0, scrollregion=(0,0,1400,1720))
    canvas.pack(fill="both", expand=True)
    canvas.create_rectangle(0,0,1400,860,fill="#384a62",outline="")
    canvas.create_rectangle(0,860,1400,1720,fill="#2abd74",outline="")
    settle(.3)
    start_picker()
    drag(250,170,1090,500)
    xd("mousemove",479,531,"click",1)
    settle(.2)
    drag(860,325,480,325)
    xd("mousemove",1200,700)
    settle(.3)
    previous = screenshot("annotated")
    ink = previous.getpixel((670,325))
    assert ink != background and previous.getpixel((325,230)) == background
    new = (42,189,116)
    for cancel in (True,False):
        canvas.yview_moveto(0)
        settle(.1)
        xd("keydown", "F5")
        try:
            settle(.22)
            canvas.yview_moveto(.5)
            settle(.3)
            step = "cancel" if cancel else "refresh"
            live = screenshot(step+"-live")
            assert live.getpixel((325,230)) == new and live.getpixel((670,325)) == new, (
                "underlay not visible during F5",live.getpixel((325,230)),live.getpixel((670,325)))
            if cancel:
                xd("key", "Escape")
                settle(.15)
        finally:
            xd("keyup", "F5")
        settle(.9)
        assert selector()
        frozen = screenshot(step+"-frozen")
        expected = background if cancel else new
        assert frozen.getpixel((325,230)) == expected and frozen.getpixel((670,325)) == ink, (
            step, frozen.getpixel((325,230)), frozen.getpixel((670,325)), expected, ink)
        log_step("F01-18", step, "backing pixels",expected,"arrow",ink)
    xd("key","ctrl+c")
    finish_picker()
    image = clipboard((840,330))
    image.save(out/"confirmed.png")
    assert image.getpixel((75,60)) == new and image.getpixel((420,155)) == ink
    log_step("F01-18 copied 840x330 refreshed frame with original annotation")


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
compositor = None
try:
    if scenario in ("startup-conflict","legacy-conflict"):
        settings = binary.parent/"env/data/settings.xml"
        assert not settings.exists() and not (settings.parent/"shortcuts.json").exists()
        if scenario == "legacy-conflict":
            legacy = (b"<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F1</CaptureKey>"
                      b"<DelayKey>Ctrl+Shift+F10</DelayKey></Preferences>")
            settings.parent.mkdir(parents=True,exist_ok=True)
            settings.write_bytes(legacy)
        release_conflict = reserve_f1()
        window.update()
        time.sleep(.35)
        before_launch = screenshot("before-launch")
    if scenario == "refresh-source":
        compositor = sp.Popen(["xcompmgr","-n"])
        time.sleep(.35)
        assert compositor.poll() is None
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
            if scenario in question_scenarios:
                import x11_question_input
                stage = scenario
                x11_question_input.run(sys.modules[__name__])
                log_step("PASS")
                print(f"::notice title=x11 {scenario}::" + "%0A".join(
                    (out/"checks.txt").read_text(encoding="utf-8").splitlines()))
                sys.exit(0)
            if scenario in picker_scenarios:
                stage = scenario
                test = {"tray-escape":tray_escape, "color-copy":color_copy,
                        "cursor-125":cursor_steps, "cursor-200":cursor_steps, "cursor-125-right":cursor_steps,
                        "frozen-pointer":frozen_pointer, "alt-guides":alt_guides,
                        "startup-conflict":startup_conflict, "legacy-conflict":startup_conflict,
                        "repeat-launch":repeat_launch, "repeat-delay":repeat_launch, "tray-switches":tray_switches,
                        "refresh-source":refresh_source}[scenario]
                test()
                log_step("PASS")
                summary = (out/"checks.txt").read_text(encoding="utf-8").splitlines()
                print(f"::notice title=x11 {scenario}::" + "%0A".join(summary))
                sys.exit(0)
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
    proof = out/"checks.txt"
    recent = proof.read_text(encoding="utf-8").splitlines()[-2:] if proof.exists() else []
    print(f"::error title=x11 tray {stage}::{str(error)[:380]} recent={recent}")
    raise
finally:
    if compositor and compositor.poll() is None:
        compositor.terminate()
        compositor.wait(timeout=4)
    window.destroy()

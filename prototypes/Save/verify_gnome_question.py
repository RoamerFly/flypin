"""Exercise native FlyPin questions under an isolated nested GNOME Shell 48.

Run in a disposable Linux container with Xvfb, PipeWire, GNOME portals,
D-Bus, xdotool, fonts-noto-cjk and Pillow. No external model required.
"""

import base64
import io
import json
import os
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path

from PIL import Image, ImageGrab

if not __debug__:
    sys.exit("Assertions must be enabled")
if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory(prefix="flypin-gnome-") as tmp:
        home = Path(tmp)
        app = home / "portable"
        shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("env"))
        (app / "env/data").mkdir(parents=True)
        env = dict(
            os.environ,
            TMPDIR=tmp,
            HOME=tmp,
            XDG_RUNTIME_DIR=tmp,
            XDG_CONFIG_HOME=tmp + "/config",
            XDG_DATA_HOME=tmp + "/data",
            XDG_CACHE_HOME=tmp + "/cache",
            XDG_CURRENT_DESKTOP="GNOME",
            XDG_SESSION_TYPE="wayland",
            WAYLAND_DISPLAY="private-gnome",
            LIBGL_ALWAYS_SOFTWARE="1",
            GSETTINGS_BACKEND="keyfile",
            MUTTER_DEBUG_DUMMY_MODE_SPECS="1440x1000",
            GSK_RENDERER="cairo",
            PYTHONPATH=str(Path(Image.__file__).parents[1]),
        )
        for key in (
            "DBUS_STARTER_ADDRESS",
            "DISPLAY",
            "WAYLAND_SOCKET",
            "DBUS_SESSION_BUS_ADDRESS",
            "DBUS_SYSTEM_BUS_ADDRESS",
        ):
            env.pop(key, None)
        sp.run(
            [
                "xvfb-run",
                "-a",
                "-s",
                "-screen 0 1440x1000x24 -nolisten tcp",
                "bash",
                "-c",
                'export OUTER_SCREEN="$DISPLAY"; unset DISPLAY; exec dbus-run-session -- "$@"',
                "private",
                sys.executable,
                "-Bu",
                str(Path(__file__).resolve()),
                "--child",
                tmp,
            ],
            env=env,
            cwd=app,
            timeout=105 if env.get('FLYPIN_GNOME_IME') == '1' else 75,
            check=True,
        )
    sys.exit()
home = Path(sys.argv[2])
assert (
    sys.argv[1] == "--child"
    and home.name.startswith("flypin-gnome-")
    and Path.cwd() == home / "portable"
)
outer = dict(os.environ, DISPLAY=os.environ["OUTER_SCREEN"])
outer.pop("WAYLAND_DISPLAY")


def event(*args):
    sp.run(["xdotool", *map(str, args)], env=outer, check=True, timeout=5)
    time.sleep(0.5)


def screen():
    return ImageGrab.grab(xdisplay=outer["DISPLAY"]).convert("RGB")


def run(*args):
    return sp.check_output(args, text=True, timeout=6).strip()


def question(attached):
    image = screen()
    assert image.getpixel((460, 620)) == (0, 128, 128)
    assert image.getpixel((570, 620)) == (
        (222, 75, 37) if attached else (255, 255, 255)
    )
    return image.crop((427, 712, 495, 738)).tobytes()


def click(x, y):
    import ctypes as c

    xlib, xtest = c.CDLL("libX11.so.6"), c.CDLL("libXtst.so.6")
    xlib.XOpenDisplay.restype = c.c_void_p
    display = c.c_void_p(xlib.XOpenDisplay(outer["DISPLAY"].encode()))
    assert display
    try:
        assert xtest.XTestFakeMotionEvent(display, 0, x, y, 0)
        xlib.XSync(display, 0)
    finally:
        xlib.XCloseDisplay(display)
    time.sleep(0.4)
    event("click", 1)


def picker_test():
    import xml.etree.ElementTree as ET

    data = Path("env/data")
    xml = data / "image-save.xml"
    old = data / "before"
    target = data / "new location"
    old.mkdir()
    target.mkdir()
    original = b"<ImageSaveHistory><LastFolder>env/data/before</LastFolder><LastFormat>.jpg</LastFormat><Favorites><string>env/data/before</string></Favorites></ImageSaveHistory>"
    xml.write_bytes(original)
    trace = home / "bus.log"

    def responses():
        return re.findall(r"member=Response\s+uint32 (\d+)", trace.read_text())

    def choose(action, initial):
        before = xml.read_bytes()
        current = len(responses())
        offset = protocol.stat().st_size
        log_start = len(trace.read_text())
        click(1175, 322)
        time.sleep(1.5)
        run("gdbus", "wait", "--session", "--timeout", "3", "org.gnome.Nautilus")
        request = trace.read_text()[log_start:]
        assert request.count("member=OpenFile\n") == 1 and 'string "wayland:' in request
        assert 'string "current_folder"' in request
        assert f'array of bytes "{initial.resolve()}" + \\0' in request
        event("key", "ctrl+alt+Right")
        time.sleep(0.8)
        assert screen().getpixel((460, 620)) == (222, 75, 37)
        event("key", "ctrl+alt+Left")
        time.sleep(0.8)
        assert len(responses()) == current
        if action == "cancel":
            event("key", "Escape")
        elif action == "change":
            event("key", "ctrl+l", "ctrl+a")
            event("type", "--delay", 25, str(target.resolve()))
            event("key", "Return")
            time.sleep(0.8)
            if len(responses()) == current:
                event("key", "Return")
        else:
            # Accept the location Nautilus actually opened, without navigating.
            click(1090, 755)
        time.sleep(0.8)
        assert len(responses()) == current + 1 and responses()[-1] == (
            "1" if action == "cancel" else "0"
        ), responses()
        if action != "cancel":
            assert target.resolve().as_uri() in trace.read_text()[log_start:]
        assert xml.read_bytes() == before
        with protocol.open("rb") as events:
            events.seek(offset)
            section = events.read().decode(errors="replace")
        ((exported, owner),) = re.findall(
            r"export_toplevel\(new id (zxdg_exported_v2#\d+), (wl_surface#\d+)\)",
            section,
        )
        (child,) = set(
            re.findall(
                r"zxdg_imported_v[12]#\d+\.set_parent_of\((wl_surface#\d+)\)", section
            )
        )
        focus = re.findall(r"wl_keyboard#\d+\.enter\(\d+, (wl_surface#\d+),", section)
        assert (
            focus.count(child) >= 2
            and focus[-1] == owner
            and exported + ".destroy()" in section
        ), focus
        print("PASS GNOME picker", action, initial.name, "workspace and focus", focus)

    for i in range(2):
        with sp.Popen(["./FlyPin.Save", home / "sample.png"]) as app:
            try:
                time.sleep(2)
                if i == 0:
                    choose("cancel", old)
                    choose("change", old)
                else:
                    choose("confirm", target)
                click(1060, 820)
                time.sleep(0.6)
                doc = ET.parse(xml)
                assert doc.findtext("LastFolder") == "env/data/new location"
                assert doc.findtext("Favorites/string") == "env/data/before"
                assert not list(old.iterdir())
                photos = list(target.glob("*.jpg"))
                assert len(photos) == i + 1
                for photo in photos:
                    with Image.open(photo) as img:
                        assert img.format == "JPEG" and img.size == (123, 87)
                        assert all(
                            abs(a - b) <= 4
                            for a, b in zip(img.getpixel((50, 35)), (0, 128, 128))
                        )
                event("key", "alt+F4")
                assert app.wait(timeout=4) == 0
            finally:
                app.terminate()
        time.sleep(0.5)
    print("PASS GNOME remembered folder and two JPEG exports")


def pinyin(expected, attached):
    assert run("ibus", "engine") == "libpinyin"
    event("key", "--delay", 100, *"nihao", "space", "c", "e", "Escape", "shift+Return",
          *"zhongguo", "space")
    question(attached)
    check_text(expected)
    print("PASS GNOME Pinyin composition, Escape, newline and attachment count", 1 + int(attached))


def check_text(expected):
    # In the disposable Wayland session, reject stale data after a focus change.
    sp.run(["wl-copy", "--clear"], check=True, timeout=4)
    event("key", "ctrl+a", "ctrl+c")
    copied = sp.check_output(["wl-paste", "-n"], text=True, timeout=5)
    assert copied == expected, repr(copied)
    event("key", "ctrl+End")


class Reply(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        requests.append((self.path, self.headers.get("Authorization"), body))
        index = len(requests)
        print("GNOME loopback request", index, len(body["messages"]))
        if retry and index == 2:
            self.send_error(503, "fixture-busy")
            failed.set()
            return
        if retry and index == 3:
            resumed.set()
            if not finish.wait(15):
                self.send_error(504)
                return
        if index == 1:
            if retry:
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.end_headers()
                self.wfile.write(b'data: {"choices":[{"delta":{"content":"reply"}}]}\n\n')
                self.wfile.flush()
            first.set()
            if not release.wait(30):
                if not retry:
                    self.send_error(504)
                return
            if retry:
                self.wfile.write(b'data: {"choices":[{"delta":{"content":"1"}}]}\n\ndata: [DONE]\n\n')
                return
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.end_headers()
        self.wfile.write(json.dumps({"choices": [{"message": {"content": f"reply{index}"}}]}).encode())
        if index == (3 if retry else 2):
            second.set()


def configure(port):
    event("key", "ctrl+l")
    for value in (f"http://127.0.0.1:{port}/v1/chat/completions", "gnome-test"):
        sp.run(["wl-copy", value], check=True, timeout=4)
        event("key", "ctrl+v", "Tab")
    event("key", "Return")
    question(False)


def capture_during_reply(photo):
    event("key", "F1")
    time.sleep(1.8)
    assert screen().getpixel((460, 620)) == (111, 37, 18)
    event("key", "Return")
    time.sleep(1.5)
    trace = (home / "bus.log").read_text()
    assert re.findall(r"member=Response\s+uint32 (\d+)", trace) == ["2", "0", "0"]
    fresh, = set((home / "Screenshots").glob("*.png")) - {photo}
    assert fresh.as_uri() in trace
    event("key", "Return")
    time.sleep(1)
    check_text("世界")
    assert screen().getpixel((460, 620)) == (222, 75, 37)
    return fresh


def resume_queue():
    assert failed.wait(6)
    time.sleep(1)
    check_text("中文")
    assert len(requests) == 2
    # Locate the green action button in the lower right of the question window.
    image = screen()
    x, y = next((x, y) for x in range(945, 990, 4) for y in range(792, 866, 4)
                if image.getpixel((x, y)) == image.getpixel((x+45, y+20)) == (0, 117, 99))
    click(x+22, y+10)


def verify_queue(expected, photo):
    assert not requests, "Input or capture sent a request without Ctrl+Enter"
    event("key", "ctrl+Return")
    assert first.wait(5)
    event("key", "--delay", 100, *"shijie", "space")
    check_text("世界")
    if retry:
        fresh = capture_during_reply(photo)
    event("key", "ctrl+Return")
    event("key", "--delay", 100, *"zhongwen", "space")
    check_text("中文")
    assert len(requests) == 1
    release.set()
    draft = "中文"
    if retry:
        resume_queue()
        assert resumed.wait(6)
        # No click back into Draft. Exercise typing before the retried reply arrives.
        event("key", "--delay", 100, *"shijie", "space")
        draft += "世界"
        check_text(draft)
        finish.set()
    assert second.wait(6)
    time.sleep(1)
    check_text(draft)
    count = 3 if retry else 2
    assert len(requests) == count
    if retry:
        assert requests[1] == requests[2]
    for path, token, payload in requests:
        assert path == "/v1/chat/completions" and token is None and payload["model"] == "gnome-test"
    initial, follow = [payload["messages"] for _, _, payload in requests[:2]]
    assert len(initial) == 1 and initial[0]["role"] == "user"
    text, original, attached = initial[0]["content"]
    assert text == {"type": "text", "text": expected}
    pictures = [(original, home / "sample.png"), (attached, photo)]
    assert follow[:-1] == initial + [{"role": "assistant", "content": "reply1"}]
    assert follow[-1]["role"] == "user"
    if retry:
        prompt, next_picture = follow[-1]["content"]
        assert prompt == {"type": "text", "text": "世界"}
        pictures.append((next_picture, fresh))
    else:
        assert follow[-1]["content"] == "世界"
    for part, source in pictures:
        prefix, encoded = part["image_url"]["url"].split(",", 1)
        assert part["type"] == "image_url" and prefix == "data:image/png;base64"
        with Image.open(io.BytesIO(base64.b64decode(encoded, validate=True))) as sent, Image.open(source) as image:
            assert sent.format == "PNG" and sent.size == image.size
            assert sent.convert("RGBA").tobytes() == image.convert("RGBA").tobytes()
    click(600, 400)
    event("key", "ctrl+a", "ctrl+c")
    transcript = run("wl-paste", "-n")
    assert transcript.index("reply1") < transcript.index("世界") < transcript.index(f"reply{count}")
    assert transcript.count("世界") == 1 and "中文" not in transcript and len(requests) == count
    print("PASS pixel exact PNGs", len(pictures), "multiline prompt, queue, replies and unsent draft")
    if retry:
        print("PASS capture during SSE, 503 paused queue and identical retry")


def clipboard_window():
    # Use a focused native GTK client. wl-copy/wl-paste create temporary
    # surfaces that trigger stack_position warnings under nested Mutter 48.
    scene = """
import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk, Gdk, GdkPixbuf
from pathlib import Path
window = Gtk.Window(title="FlyPin clipboard peer")
entry = Gtk.Entry()
window.add(entry)
window.set_default_size(320, 100)
window.connect("destroy", Gtk.main_quit)
entry.connect("changed", lambda e: Path("pasted.txt").write_text(e.get_text()))
def copy_image(widget, event):
    if event.keyval == Gdk.KEY_c and event.state & Gdk.ModifierType.CONTROL_MASK:
        data = GdkPixbuf.Pixbuf.new_from_file("clipboard.png")
        Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).set_image(data)
        Path("copied").touch()
        return True
    return False
entry.connect("key-press-event", copy_image)
window.show_all()
entry.grab_focus()
Gtk.main()
"""
    return sp.Popen([sys.executable, "-c", scene], cwd=home, env=dict(os.environ, GDK_BACKEND="wayland"))


def tray_exit(app, action):
    # Follow only this test process on the private session bus. A normal exit
    # code alone does not prove the shell received both menu acknowledgements.
    name = f"org.kde.StatusNotifierItem-{app.pid}-0"
    owner = run("gdbus", "call", "--session", "--dest", "org.freedesktop.DBus",
                "--object-path", "/org/freedesktop/DBus", "--method",
                "org.freedesktop.DBus.GetNameOwner", name)
    peer, = re.findall(r":\d+\.\d+", owner)
    filters = [
        f"destination='{peer}',interface='com.canonical.dbusmenu',member='Event'",
        f"type='method_return',sender='{peer}'",
        f"sender='{peer}',interface='org.freedesktop.DBus',member='ReleaseName'",
    ]
    trace = home / "tray-exit.log"
    with trace.open("w") as log, sp.Popen(
        ["stdbuf", "-oL", "dbus-monitor", "--session", *filters], stdout=log
    ) as monitor:
        try:
            time.sleep(.3)
            action(390)
            assert app.wait(timeout=5) == 0
        finally:
            monitor.terminate()
    data = trace.read_text()
    before, released, _ = data.partition('member=ReleaseName\n   string "' + name + '"')
    assert released, "Missing tray name release"
    events = re.findall(
        r'method call [^\n]+ sender=(:\d+\.\d+) -> destination=\S+ serial=(\d+) [^\n]+member=Event'
        r'\s+int32 \d+\s+string "(clicked|closed)"', before)
    assert [kind for _, _, kind in events] == ["clicked", "closed"], events
    for sender, serial, kind in events:
        reply = rf"method return [^\n]+ destination={re.escape(sender)} serial=\d+ reply_serial={serial}$"
        assert re.search(reply, before, re.M), f"Missing {kind} acknowledgement before tray release"
    print("PASS GNOME acknowledged clicked and closed before tray release")


def check_draft(expected):
    event("key", "ctrl+a", "ctrl+c")
    with clipboard_window() as reader:
        try:
            time.sleep(1)
            event("key", "ctrl+v")
            assert (home / "pasted.txt").read_text() == expected
            event("key", "alt+F4")
            assert reader.wait(timeout=5) == 0
        finally:
            if reader.poll() is None:
                reader.terminate()
    question(False)


def no_tray_test():
    def check_absent():
        assert not run("gnome-extensions", "list", "--enabled").strip()
        assert run("gdbus", "call", "--session", "--dest", "org.freedesktop.DBus",
                   "--object-path", "/org/freedesktop/DBus", "--method",
                   "org.freedesktop.DBus.NameHasOwner", "org.kde.StatusNotifierWatcher") == "(false,)"

    check_absent()
    background = (222, 75, 37)
    teal = (0, 128, 128)
    with sp.Popen(["./FlyPin.Save", home / "sample.png"]) as app:
        try:
            time.sleep(4)
            check_absent()
            assert screen().getpixel((460, 620)) == teal
            click(1118, 186)
            assert screen().getpixel((460, 620)) == background
            sp.run(["./FlyPin.Save"], check=True, timeout=8)
            time.sleep(1)
            assert app.poll() is None and screen().getpixel((460, 620)) == teal
            print("PASS GNOME without extensions restored original editor via second launch")
            event("key", "ctrl+shift+q")
            time.sleep(1)
            question(False)
            event("type", "no-tray")
            click(928, 176)
            assert screen().getpixel((570, 620)) == teal
            event("key", "ctrl+shift+q")
            time.sleep(1)
            question(False)
            event("type", "ok")
            check_draft("no-trayok")
            print("PASS GNOME without extensions recovered draft and attachment via keyboard")
            event("key", "F1")
            time.sleep(1.8)
            assert screen().getpixel((460, 620)) == (111, 37, 18)
            event("key", "Escape")
            time.sleep(1.3)
            trace = (home / "bus.log").read_text()
            assert re.findall(r"member=Response\s+uint32 (\d+)", trace) == ["2"]
            question(False)
            print("PASS GNOME without extensions cancelled screenshot and returned to question")
            event("key", "alt+F4")
            assert screen().getpixel((460, 620)) == teal
            event("key", "alt+F4")
            assert app.wait(timeout=5) == 0
            check_absent()
            interior = screen().crop((240, 220, 1200, 800))
            assert interior.getcolors() == [(interior.width * interior.height, background)]
            print("PASS GNOME without extensions closed both windows and exited")
        finally:
            if app.poll() is None:
                app.terminate()


def tray_test():
    def registered():
        return run("gdbus", "call", "--session", "--dest", "org.kde.StatusNotifierWatcher",
                   "--object-path", "/StatusNotifierWatcher", "--method",
                   "org.freedesktop.DBus.Properties.Get", "org.kde.StatusNotifierWatcher",
                   "RegisteredStatusNotifierItems")

    def action(y):
        click(1368, 16)
        click(1290, y)
        time.sleep(1)

    def minimize():
        click(1118, 186)
        assert screen().getpixel((460, 620)) == background

    assert indicator in run("gnome-extensions", "list", "--enabled").splitlines()
    empty = registered()
    assert empty == "(<@as []>,)"
    background = (222, 75, 37)
    teal = (0, 128, 128)
    icon = (1361, 8, 1376, 24)
    blank = screen().crop(icon).tobytes()
    with sp.Popen(["./FlyPin.Save", home / "sample.png"]) as app:
        try:
            time.sleep(4)
            assert registered() == f"(<['org.kde.StatusNotifierItem-{app.pid}-0']>,)"
            assert screen().crop(icon).tobytes() != blank
            assert screen().getpixel((460, 620)) == teal
            minimize()
            action(106)
            assert screen().getpixel((460, 620)) == teal
            print("PASS GNOME tray restored minimized editor")
            minimize()
            sp.run(["./FlyPin.Save"], check=True, timeout=8)
            time.sleep(1)
            assert registered() == f"(<['org.kde.StatusNotifierItem-{app.pid}-0']>,)"
            assert screen().getpixel((460, 620)) == teal
            print("PASS second launch restored editor and kept one GNOME indicator")
            action(147)
            question(False)
            event("type", "tray-check")
            click(928, 176)
            assert screen().getpixel((570, 620)) == teal
            action(147)
            question(False)
            event("type", "ok")
            check_draft("tray-checkok")
            print("PASS GNOME tray restored question, attachment and editable draft")
            event("key", "alt+F4")
            action(66)
            assert screen().getpixel((460, 620)) == (111, 37, 18)
            event("key", "Escape")
            time.sleep(1)
            trace = (home / "bus.log").read_text()
            assert re.findall(r"member=Response\s+uint32 (\d+)", trace) == ["2"]
            assert screen().getpixel((460, 620)) == teal
            print("PASS GNOME tray opened screenshot portal and cancelled")
            minimize()
            color = (183, 74, 203)
            Image.new("RGB", (201, 111), color).save(home / "clipboard.png")
            with clipboard_window() as writer:
                try:
                    time.sleep(1)
                    event("key", "ctrl+c")
                    assert (home / "copied").exists()
                    action(208)
                    assert writer.poll() is None
                finally:
                    writer.terminate()
            assert screen().getpixel((460, 620)) == teal
            assert (201 * 111, color) in screen().getcolors(100000)
            print("PASS GNOME tray pasted fresh clipboard image after minimize")
            if os.getenv("FLYPIN_GNOME_TRAY_PRESSURE") == "1":
                assert len(os.sched_getaffinity(0)) == 1, "Use a single CPU test container"
                workers = []
                try:
                    for _ in range(2):
                        workers.append(sp.Popen([sys.executable, "-c",
                            "import time\nend = time.monotonic() + 20\nwhile time.monotonic() < end: pass"]))
                    time.sleep(.5)
                    tray_exit(app, action)
                    assert all(worker.poll() is None for worker in workers)
                    print("PASS tray exit under single CPU contention")
                finally:
                    for worker in workers:
                        worker.terminate()
                        worker.wait(timeout=3)
            else:
                tray_exit(app, action)
            # Keep the pointer outside both the tray and the inspected window area.
            event("mousemove", 80, 90)
            assert registered() == empty and screen().crop(icon).tobytes() == blank
            interior = screen().crop((240, 220, 1200, 800))
            assert interior.getcolors() == [(interior.width * interior.height, background)]
            print("PASS GNOME tray exit removed icon, editor and pin")
        finally:
            if app.poll() is None:
                app.terminate()


def test():
    time.sleep(3)
    assert shell.poll() is None
    event("mousemove", 720, 500)
    xid = (
        run(
            "env",
            "DISPLAY=" + outer["DISPLAY"],
            "xdotool",
            "getmouselocation",
            "--shell",
        )
        .split("WINDOW=")[1]
        .strip()
    )
    event("windowfocus", xid)
    event("key", "Escape")
    assert screen().getpixel((460, 620)) == (222, 75, 37)
    if no_tray:
        return no_tray_test()
    if tray:
        return tray_test()
    if picker:
        return picker_test()
    with sp.Popen(["./FlyPin.Save", home / "sample.png"]) as app:
        try:
            time.sleep(2)
            assert app.poll() is None
            event("key", "ctrl+shift+q")
            time.sleep(1)
            empty = question(False)
            if ime:
                configure(service.server_port)
                expected = "你好\n中国"
                pinyin(expected, False)
            else:
                event("type", "FlyPin-test")
            draft = question(False)
            assert draft != empty
            for accept in (False, True):
                event("key", "F1")
                time.sleep(1.8)
                run(
                    "gdbus",
                    "wait",
                    "--session",
                    "--timeout",
                    "3",
                    "org.freedesktop.impl.portal.desktop.gnome",
                )
                assert screen().getpixel((460, 620)) == (111, 37, 18)
                event("key", "Return" if accept else "Escape")
                time.sleep(1.3)
                trace = (home / "bus.log").read_text()
                codes = re.findall(r"member=Response\s+uint32 (\d+)", trace)
                print("GNOME portal responses", codes)
                assert codes == (["2", "0"] if accept else ["2"])
                if not accept:
                    assert not list((home / "Screenshots").glob("*.png"))
                if accept:
                    assert trace.count("member=Screenshot\n") == 2
                    (photo,) = (home / "Screenshots").glob("*.png")
                    assert photo.as_uri() in trace
                    with Image.open(photo) as img:
                        assert img.size == (360, 250)
                        assert img.convert("RGB").getpixel(
                            (img.width // 2, img.height // 2)
                        ) == (222, 75, 37)
                        print("GNOME screenshot", img.size)
                    event("key", "Return")
                    time.sleep(1)
                if ime:
                    question(accept)
                    check_text(expected)
                else:
                    assert question(accept) == draft
                event("key", "ctrl+alt+Right")
                time.sleep(1)
                # Ignore the pointer and transient workspace indicators.
                background = screen().crop((270, 245, 1100, 840))
                assert background.getpixel((190, 375)) == (222, 75, 37)
                assert (
                    max(
                        n for n, c in background.getcolors(100000) if c == (222, 75, 37)
                    )
                    > 830 * 595 * 0.98
                )
                event("key", "ctrl+alt+Left")
                time.sleep(1)
                if ime:
                    question(accept)
                    check_text(expected)
                    expected += "你好\n中国"
                    pinyin(expected, accept)
                else:
                    assert question(accept) == draft
                    event("key", "Home", "X")
                    assert question(accept) != draft
                    event("key", "BackSpace", "End")
                    assert question(accept) == draft
                print(
                    "PASS GNOME workspace round trip with editable draft, attachments",
                    1 + int(accept),
                )
            if ime:
                verify_queue(expected, photo)
            event("key", "alt+F4")
            time.sleep(0.7)
            assert screen().getpixel((570, 620)) == (0, 128, 128)
            event("key", "alt+F4")
            assert app.wait(timeout=6) == 0
            print("PASS GNOME closed chat and editor")
        finally:
            app.terminate()


# GNOME Shell needs a bus address even without logind in the container.
# Keep it private, and stop it after the shell exits.
with sp.Popen(
    ["dbus-daemon", "--session", "--nofork", "--print-address=1"],
    stdout=sp.PIPE,
    text=True,
) as system_bus:
    try:
        bus = system_bus.stdout.readline().strip()
        assert bus.startswith("unix:")
        os.environ["DBUS_SYSTEM_BUS_ADDRESS"] = outer["DBUS_SYSTEM_BUS_ADDRESS"] = bus
        Image.new("RGB", (123, 87), "teal").save(home / "sample.png")
        for schema, key, value in [
            ("desktop.interface", "enable-animations", "false"),
            ("desktop.wm.preferences", "num-workspaces", "2"),
            ("mutter", "dynamic-workspaces", "false"),
            ("desktop.background", "picture-uri", "''"),
            ("desktop.background", "primary-color", "'#de4b25'"),
            ("shell", "welcome-dialog-last-shown-version", "'99'"),
        ]:
            run("gsettings", "set", "org.gnome." + schema, key, value)
        picker = os.environ.get("FLYPIN_GNOME_PICKER") == "1"
        ime = os.environ.get("FLYPIN_GNOME_IME") == "1"
        retry = os.environ.get("FLYPIN_GNOME_RETRY") == "1"
        tray = os.environ.get("FLYPIN_GNOME_TRAY") == "1"
        no_tray = os.environ.get("FLYPIN_GNOME_NO_TRAY") == "1"
        if no_tray:
            assert not tray and not picker and not ime and "DISPLAY" not in os.environ
            run("gsettings", "set", "org.gnome.shell", "disable-user-extensions", "true")
            run("gsettings", "set", "org.gnome.shell", "enabled-extensions", "[]")
        if tray:
            assert not picker and not ime and "DISPLAY" not in os.environ
            indicator = "ubuntu-appindicators@ubuntu.com"
            run("gsettings", "set", "org.gnome.shell", "enabled-extensions", f"['{indicator}']")
        assert not retry or ime
        if ime:
            assert not picker and "DISPLAY" not in os.environ
            run("gsettings", "set", "org.gnome.desktop.input-sources", "sources",
                "[('ibus','libpinyin'),('xkb','us')]")
            sp.run(["ibus-daemon", "--daemonize", "--panel", "disable"], check=True)
            time.sleep(1)
        protocol = home / "wayland.log"
        if picker or ime:
            outer["WAYLAND_DEBUG"] = "server"
        with (
            protocol.open("wb") as events,
            sp.Popen(["pipewire"]) as audio,
            sp.Popen(
                [
                    "gnome-shell",
                    "--nested",
                    "--wayland",
                    "--no-x11",
                    "--sm-disable",
                    "--wayland-display=private-gnome",
                ],
                env=outer,
                stderr=events if picker or ime else None,
            ) as shell,
        ):
            try:
                for _ in range(100):
                    if (home / "private-gnome").is_socket():
                        break
                    assert shell.poll() is None
                    time.sleep(0.1)
                assert (home / "private-gnome").is_socket()
                with (
                    (home / "bus.log").open("w") as log,
                    sp.Popen(
                        [
                            "stdbuf",
                            "-oL",
                            "dbus-monitor",
                            "--session",
                            "interface='org.freedesktop.portal.Request',member='Response'",
                            "interface='org.freedesktop.portal.FileChooser',member='OpenFile'"
                            if picker
                            else "interface='org.freedesktop.portal.Screenshot',member='Screenshot'",
                        ],
                        stdout=log,
                    ) as monitor,
                ):
                    try:
                        if ime:
                            requests = []
                            failed, resumed, finish = (threading.Event() for _ in range(3))
                            first, second, release = (threading.Event() for _ in range(3))
                            with ThreadingHTTPServer(("127.0.0.1", 0), Reply) as service:
                                threading.Thread(target=service.serve_forever, daemon=True).start()
                                try:
                                    test()
                                finally:
                                    release.set()
                                    finish.set()
                                    service.shutdown()
                        else:
                            test()
                        if ime:
                            trace = protocol.read_text(errors="replace")
                            words = {"你好": 3, "中国": 3, "世界": 2 if retry else 1, "中文": 1}
                            for word, count in words.items():
                                commits = re.findall(r'zwp_text_input_v3#\d+\.commit_string\("' + word + r'"\)', trace)
                                assert len(commits) == count, (word, commits)
                            print("PASS native Wayland IME commits", sum(words.values()))
                    finally:
                        monitor.terminate()

            finally:
                # Keep PipeWire alive until our private shell has released its
                # screen capture session. Never wait forever on test teardown.
                shell.terminate()
                try:
                    shell.wait(timeout=5)
                except sp.TimeoutExpired:
                    print("WARN nested GNOME Shell did not stop within 5s, forcing test shell cleanup")
                    shell.kill()
                    shell.wait(timeout=3)
                finally:
                    audio.terminate()

    finally:
        system_bus.terminate()

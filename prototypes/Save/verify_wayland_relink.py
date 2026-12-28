"""Exercise the system FileChooser portal with a native Wayland FlyPin client."""
import os
import contextlib
import re
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

from PIL import Image, ImageGrab, ImageChops

if len(sys.argv)==2:
    with tempfile.TemporaryDirectory(prefix="flypin-picker-") as tmp:
        home = Path(tmp)
        app = home/"portable"
        shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
        (app/"env/data").mkdir(parents=True)
        if os.getenv("FLYPIN_TEST_WORKBOOK_PICKER") == "1":
            runtime = Path(sys.argv[1])/"env"
            shutil.copytree(runtime/"ocr", app/"env/ocr")
            (app/"env/bin").mkdir()
            shutil.copy2(runtime/"bin/node", app/"env/bin/node")
        env = dict(os.environ,HOME=tmp,PYTHONPATH=str(Path(Image.__file__).parents[1]),XDG_RUNTIME_DIR=tmp,XDG_CONFIG_HOME=tmp+"/config",
                   XDG_CACHE_HOME=tmp+"/cache",XDG_DATA_HOME=tmp+"/data",
                   XDG_SESSION_TYPE="wayland",GDK_BACKEND="wayland",WAYLAND_DISPLAY="private-picker")
        for name in ("DISPLAY","DBUS_SESSION_BUS_ADDRESS","WAYLAND_SOCKET","XDG_CURRENT_DESKTOP"):
            env.pop(name,None)
        if env.get("FLYPIN_PICKER_KWIN")=="1":
            env.update(XDG_CURRENT_DESKTOP="KDE",QT_QPA_PLATFORM="wayland")
        sp.run(["xvfb-run","-a","-s","-screen 0 1440x1000x24 -nolisten tcp",
                "bash","-c",'export OUTER_SCREEN="$DISPLAY"; unset DISPLAY; exec dbus-run-session -- "$@"',
                "private",sys.executable,"-Bu",str(Path(__file__).resolve()),"--child",tmp],
               cwd=app,env=env,check=True,timeout=110)
    sys.exit()

if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"portable":
    sys.exit("Pass the linux-x64 self-contained application folder")
home = Path(sys.argv[2])
assert home.name.startswith("flypin-picker-") and "DISPLAY" not in os.environ
outer = dict(os.environ, DISPLAY=os.environ["OUTER_SCREEN"])
outer.pop("WAYLAND_DISPLAY")
mutter = os.getenv("FLYPIN_PICKER_MUTTER")=="1"
kwin = os.getenv("FLYPIN_PICKER_KWIN")=="1"
parented = mutter or kwin
assert not (mutter and kwin)
data = Path.cwd()/"env/data"
sample = home/"sample.png"
Image.new("RGB",(123,87),"teal").save(sample)
xml = data/"image-save.xml"
old = "env/data/旧位置"
original = f"""<ImageSaveHistory><LastFolder>{old}</LastFolder><LastFormat>.jpg</LastFormat>
<Recent><string>{old}</string></Recent><Favorites><string>{old}</string></Favorites>
</ImageSaveHistory>""".encode()
xml.write_bytes(original)
target = data/"new location"
target.mkdir()

def input_event(*args):
    if parented and args[0]=="mousemove":
        # Mutter consumes XI2 motion from the outer X server, not XWarpPointer.
        import ctypes as c
        xlib, xtest = c.CDLL("libX11.so.6"), c.CDLL("libXtst.so.6")
        xlib.XOpenDisplay.restype = c.c_void_p
        display = c.c_void_p(xlib.XOpenDisplay(outer["DISPLAY"].encode()))
        assert display
        try:
            assert xtest.XTestFakeMotionEvent(display,0,args[1],args[2],0)
            xlib.XSync(display,0)
        finally:
            xlib.XCloseDisplay(display)
        args = args[3:]
        if not args:
            time.sleep(.4)
            return
    sp.run(["xdotool",*map(str,args)],env=outer,timeout=8,check=True)
    time.sleep(.4)

def keys(*args):
    input_event("key","--delay",90,*args)

def screen():
    return ImageGrab.grab(xdisplay=outer["DISPLAY"]).convert("RGB")

def save_button():
    # Find the rendered green save button regardless of compositor placement.
    for _ in range(55):
        image = screen()
        for y in range(20, image.height-5,8):
            for x in range(12,image.width-275,12):
                if image.getpixel((x,y))==(0,117,99) and image.getpixel((x+270,y))==(0,117,99):
                    return x+90,y+19
        time.sleep(.2)
    raise TimeoutError("No save button in nested desktop")

def click(x,y):
    input_event("mousemove",x,y,"sleep",.2,"click",1)

@contextlib.contextmanager
def editor(env=None, *, with_process=False):
    with sp.Popen(["./FlyPin.Save",sample],env=env) as proc:
        try:
            point = save_button()
            time.sleep(.7)
            assert proc.poll() is None
            yield (point,proc) if with_process else point
        finally:
            proc.terminate()
    time.sleep(.5)

def wait_for(condition):
    for _ in range(70):
        if condition():
            return
        time.sleep(.1)
    raise TimeoutError("Expected portal response or file")

def export(point, folder):
    click(*point)
    wait_for(lambda: len(list(folder.glob("FlyPin_*.jpg")))==1)
    photo, = folder.glob("FlyPin_*.jpg")
    with Image.open(photo) as image:
        image.load()
        assert image.size==(123,87) and image.format=="JPEG"
        assert all(abs(a-b)<=4 for a,b in zip(image.getpixel((50,35)),(0,128,128)))

def switch(number):
    assert kwin
    base = ["gdbus","call","--session","--dest","org.kde.KWin","--object-path","/KWin","--method"]
    sp.run([*base,"org.kde.KWin.setCurrentDesktop",str(number)],check=True,timeout=4)
    time.sleep(.7)
    active = sp.check_output([*base,"org.kde.KWin.currentDesktop"],text=True,timeout=4)
    assert active.strip()==f"({number},)", active

def plasma_input(ime):
    import base64
    import io
    import json
    import threading
    from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

    pending = threading.Event()
    release = threading.Event()
    done = threading.Event()
    requests = []

    class Reply(BaseHTTPRequestHandler):
        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            requests.append((self.path, self.headers.get("Authorization"), body))
            index = len(requests)
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.end_headers()
            for part in ("reply", str(index)):
                data = json.dumps({"choices": [{"delta": {"content": part}}]})
                self.wfile.write(f"data: {data}\n\n".encode())
                self.wfile.flush()
                if index == 1 and part == "reply":
                    pending.set()
                    if not release.wait(30):
                        return
            self.wfile.write(b"data: [DONE]\n\n")
            if index == 2:
                done.set()

    def text(expected):
        sp.run(["wl-copy","--clear"],check=True,timeout=5)
        keys("ctrl+a","ctrl+c")
        actual = sp.check_output(["wl-paste","-n"],text=True,timeout=5)
        assert actual == expected, repr(actual)
        keys("ctrl+End")

    with ThreadingHTTPServer(("127.0.0.1",0), Reply) as service:
        threading.Thread(target=service.serve_forever, daemon=True).start()
        try:
            with editor(with_process=True) as ((x,y),app):
                click(x+2,y-580)
                time.sleep(1)
                if not ime:
                    keys("a","Escape","b")
                    text("ab")
                    assert not requests
                    print("PASS plain Escape left draft unchanged between letters")
                    keys("alt+F4")
                    save_button()
                    keys("alt+F4")
                    assert app.wait(timeout=5)==0
                    return
                keys("ctrl+l")
                for value in (f"http://127.0.0.1:{service.server_port}/v1/chat/completions", "plasma-test"):
                    sp.run(["wl-copy", value],check=True,timeout=5)
                    keys("ctrl+v","Tab")
                keys("Return")
                time.sleep(.6)
                keys("ctrl+space")
                assert sp.check_output(["fcitx5-remote","-n"], text=True,timeout=5).strip()=="pinyin"
                keys(*"nihao","space","c","e","Escape","Return",*"zhongguo","space")
                expected = "你好\n中国"
                text(expected)
                assert not requests
                print("PASS Plasma Fcitx5 composition, Escape and multiline draft")
                keys("ctrl+Return")
                assert pending.wait(6)
                keys(*"shijie","space")
                text("世界")
                keys("ctrl+Return")
                keys(*"zhongwen","space")
                text("中文")
                switch(2)
                switch(1)
                text("中文")
                assert len(requests)==1
                release.set()
                assert done.wait(7)
                time.sleep(1)
                text("中文")
                assert len(requests)==2
                for path, token, body in requests:
                    assert path == "/v1/chat/completions" and token is None and body["model"] == "plasma-test"
                first, second = [entry[2]["messages"] for entry in requests]
                assert len(first)==1 and first[0]["role"]=="user"
                prompt, picture = first[0]["content"]
                assert prompt == {"type":"text","text":expected}
                assert picture["type"]=="image_url"
                prefix, encoded = picture["image_url"]["url"].split(",",1)
                assert prefix=="data:image/png;base64"
                with Image.open(io.BytesIO(base64.b64decode(encoded,validate=True))) as sent, Image.open(sample) as original:
                    assert sent.format=="PNG" and sent.size==original.size
                    assert sent.convert("RGBA").tobytes()==original.convert("RGBA").tobytes()
                assert second == first + [{"role":"assistant","content":"reply1"},{"role":"user","content":"世界"}]
                print("PASS Plasma original PNG pixels, queued prompt and unsent draft across workspaces")
                click(600,400)
                keys("ctrl+a","ctrl+c")
                transcript = sp.check_output(["wl-paste","-n"],text=True,timeout=5)
                assert transcript.index("reply1") < transcript.index("世界") < transcript.index("reply2")
                assert transcript.count("世界")==1 and "中文" not in transcript
                log = protocol.read_text(errors="replace")
                for word in ("你好","中国","世界","中文"):
                    assert re.search(r'zwp_text_input_v3#\d+\.commit_string\("'+word+r'"\)',log), word
                print("PASS native Wayland Chinese commits and ordered streaming replies")
                keys("alt+F4")
                save_button()
                keys("alt+F4")
                assert app.wait(timeout=5)==0 and len(requests)==2
        finally:
            release.set()
            service.shutdown()


def plasma_tray():
    assert kwin and not os.getenv("FLYPIN_KDE_SCREENSHOT")

    def call(service, path, method, *args):
        return sp.check_output(["gdbus", "call", "--session", "--dest", "org.kde." + service,
                                "--object-path", path, "--method", method, *args],
                               text=True, timeout=8).strip()

    def items():
        return call("StatusNotifierWatcher", "/StatusNotifierWatcher",
                    "org.freedesktop.DBus.Properties.Get", "org.kde.StatusNotifierWatcher",
                    "RegisteredStatusNotifierItems")

    def action(y):
        input_event("mousemove", 1261, 969, "sleep", .2, "click", 3)
        click(1300, y)
        input_event("mousemove", 80, 90)

    # The private session has no startplasma to load the stock KDED module.
    assert call("kded6", "/kded", "org.kde.kded6.loadModule", "statusnotifierwatcher") == "(true,)"
    with sp.Popen(["plasmashell"]) as shell:
        try:
            time.sleep(7)
            empty = "(<@as []>,)"
            assert shell.poll() is None and items() == empty
            icon = (1251, 959, 1271, 979)
            preview = (450, 420, 550, 520)
            # KWin's composited teal can differ by one channel level.
            def preview_visible():
                colors = screen().crop(preview).getcolors(1)
                return colors and all(abs(a-b) <= 1 for a,b in zip(colors[0][1], (0,128,128)))

            blank = screen()
            with editor(with_process=True) as (_, app):
                name = f"(<['org.kde.StatusNotifierItem-{app.pid}-0/StatusNotifierItem']>,)"
                wait_for(lambda: items() == name)
                wait_for(lambda: screen().crop(icon).tobytes() != blank.crop(icon).tobytes())
                wait_for(preview_visible)
                print("PASS Plasma registered the editor PID and rendered its icon")
                click(1157, 147)
                wait_for(lambda: screen().crop(preview).tobytes() == blank.crop(preview).tobytes())
                action(753)
                save_button()
                wait_for(preview_visible)
                assert items() == name
                print("PASS Plasma tray restored minimized original image")
                action(782)
                time.sleep(.8)
                assert screen().getpixel((570, 620)) == (255,255,255)
                draft = (427, 693, 495, 716)
                empty_text = screen().crop(draft).tobytes()
                input_event("type", "Plasma-check")
                text = screen().crop(draft).tobytes()
                assert text != empty_text
                switch(2)
                assert screen().crop(preview).tobytes() == blank.crop(preview).tobytes()
                switch(1)
                wait_for(lambda: screen().crop(draft).tobytes() == text)
                keys("ctrl+a", "BackSpace")
                wait_for(lambda: screen().crop(draft).tobytes() == empty_text)
                print("PASS Plasma restored question draft and keyboard focus across workspaces")
                keys("alt+F4")
                time.sleep(.5)
                wait_for(preview_visible)
                print("PASS Plasma tray opened question and returned to editor")
                action(936)
                assert app.wait(timeout=6) == 0
                wait_for(lambda: items() == empty)
                wait_for(lambda: screen().crop(icon).tobytes() == blank.crop(icon).tobytes())
                assert screen().crop(preview).tobytes() == blank.crop(preview).tobytes()
                assert shell.poll() is None
                print("PASS Plasma tray exit removed window, icon and registration")
        finally:
            shell.terminate()


def screenshot_question(mode):
    """Only use the isolated KWin server, and no external model or clipboard."""
    assert kwin and mode in ("unavailable", "denied", "cancelled", "image")
    scene = """import gi
gi.require_version('Gtk','3.0')
from gi.repository import Gtk
win = Gtk.Window()
win.set_default_size(800,600)
style = Gtk.CssProvider()
style.load_from_data(b"window { background: #de4b25; }")
win.get_style_context().add_provider(style,800)
win.show_all()
Gtk.main()"""
    workspace = (240,200,1200,820)
    blank = screen().crop(workspace)
    xml_before = xml.read_bytes()
    bus = home/"capture.log"
    filters = ["interface='org.freedesktop.portal.Screenshot',member='Screenshot'",
               "interface='org.freedesktop.portal.Request',member='Response'",
               "interface='org.kde.kwin.Screenshot',member='screenshotFullscreen'",
               "interface='org.kde.KWin.ScreenShot2'",
               "type='error'"]
    with bus.open("w") as log, sp.Popen(["stdbuf","-oL","dbus-monitor","--session",*filters],stdout=log) as monitor, \
            sp.Popen([sys.executable,"-c",scene]) as target:
        try:
            time.sleep(1)
            with editor(with_process=True) as ((x,y),app):
                editor_preview = screen().crop((410,400,580,560))
                click(x+2,y-580)
                time.sleep(.8)
                input_event("type","--delay",50,"FlyPin-test")
                time.sleep(.4)
                # Decoration height and accent color vary between KWin 5 and 6.
                initial = screen()
                border = next(y for y in range(650,701)
                              if initial.getpixel((474,y)) in ((0,120,215),(48,140,198),(61,174,233)))
                accent = initial.getpixel((474,border))
                draft = (427,border+10,497,border+34)
                original = screen().crop(draft)
                empty_slot = (540,border-92,600,border-54)
                empty = screen().crop(empty_slot)
                assert original.convert("L").getextrema()[0]<100
                def responses():
                    return re.findall(r"member=Response\s+uint32 (\d+)",bus.read_text())
                def is_question():
                    image = screen()
                    return (image.getpixel((460,border-76))==(0,128,128)
                            and image.getpixel((474,border))==accent
                            and not ImageChops.difference(original,image.crop(draft)).getbbox())
                def modern_portal():
                    return b'set_title("Request Screenshot")' in protocol.read_bytes()
                def is_portal():
                    image = screen()
                    corner = (470,740) if modern_portal() else (480,400)
                    return (image.getpixel((400,500))==(222,75,37)
                            and image.getpixel(corner) in ((239,239,239),(239,240,241)))
                def round_trip(stage, restored):
                    previous = responses()
                    switch(2)
                    wait_for(lambda: sum(ImageChops.difference(blank,screen().crop(workspace))
                                         .convert("L").histogram()[50:])<3000)
                    switch(1)
                    wait_for(restored)
                    assert responses()==previous
                    print("PASS KWin workspace return",stage)
                def edit_draft():
                    keys("Home","X")
                    assert ImageChops.difference(original,screen().crop(draft)).getbbox()
                    keys("BackSpace","End")
                    wait_for(is_question)
                wait_for(is_question)
                round_trip("draft",is_question)
                edit_draft()
                for attempt in range(2):
                    # xdotool can synthesize Alt+F1 for the F1 keysym, opening
                    # Plasma's launcher. Xvfb keycode 67 is the unmodified F1.
                    offset = protocol.stat().st_size
                    keys("67")
                    wait_for(is_portal)
                    with protocol.open("rb") as stream:
                        stream.seek(offset)
                        pressed = re.findall(rb"wl_keyboard[@#]\d+\.key\(\d+, \d+, (\d+), 1\)", stream.read())
                    assert pressed == [b"59"], pressed
                    round_trip("portal",is_portal)
                    sp.run(["gdbus","wait","--session","--timeout","3","org.freedesktop.impl.portal.desktop.kde"],
                           check=True,timeout=5)
                    cancel,take,save = (((830,752),(916,752),(745,752)) if modern_portal()
                                        else ((719,700),(879,700),(557,700)))
                    if modern_portal() and screen().getpixel((470,740)) == (239,240,241):
                        cancel,take,save = (830,731),(916,731),(745,731)
                    if not attempt:
                        click(*cancel)
                    else:
                        start = len(bus.read_text())
                        click(*take)
                        if mode in ("denied", "cancelled"):
                            reason = "NoAuthorized" if mode=="denied" else "Cancelled"
                            error = "error_name=org.kde.KWin.ScreenShot2.Error." + reason
                            wait_for(lambda: error in bus.read_text()[start:])
                            attempt_log = bus.read_text()[start:]
                            request = re.search(r"sender=(\S+) .*?serial=(\d+) .*?interface=org.kde.KWin.ScreenShot2; member=CaptureWorkspace", attempt_log)
                            assert request, attempt_log
                            peer, serial = request.groups()
                            assert f"destination={peer} {error} reply_serial={serial}\n" in attempt_log
                            assert is_portal() and responses()==["1"]
                            click(*cancel)
                        else:
                            time.sleep(2)
                            errors = re.findall(r"error_name=org\.kde\.KWin\.ScreenShot2\.Error\.(\w+)",
                                                bus.read_text()[start:])
                            assert not errors, f"KWin capture failed before Save: {errors}"
                            click(*save)
                    wait_for(lambda: len(responses())==attempt+1)
                    time.sleep(.8)
                    if attempt and mode=="image":
                        assert responses()==["1","0"]
                        keys("Return")
                        time.sleep(.8)
                    wait_for(is_question)
                    if not attempt or mode!="image":
                        assert not ImageChops.difference(empty,screen().crop(empty_slot)).getbbox()
                    # The blue border alone does not prove that the next key
                    # reaches the original draft. Edit it and undo that edit.
                    slot = screen().crop(empty_slot)
                    round_trip("attachments",is_question)
                    assert not ImageChops.difference(slot,screen().crop(empty_slot)).getbbox()
                    edit_draft()
                    print("PASS draft, focus and original attachment after portal response",responses()[-1])
                trace = bus.read_text()
                assert trace.count("member=Screenshot\n")==2
                if mode=="unavailable":
                    assert responses()==["1","1"] and "member=screenshotFullscreen" in trace
                    assert "No such object path '/Screenshot'" in trace
                    print("PASS KDE missing capture service, retry preserved draft")
                elif mode in ("denied", "cancelled"):
                    assert responses()==["1","1"]
                    print("PASS KDE ScreenShot2", mode, "then closed pending portal and restored draft")
                else:
                    assert screen().getpixel((570,border-76))==(222,75,37)
                    print("PASS KDE real screenshot attached")
                events = protocol.read_bytes()
                windows = []
                for title in ("截图问答","保存图片"):
                    # Hiding FlyPin during capture recreates both Wayland roles.
                    matches = re.findall(rb'(xdg_toplevel[@#]\d+)\.set_title\("FlyPin[^"]*'
                                         +title.encode()+rb'"\)',events)
                    windows.append(matches[-1])
                keys("alt+F4")
                wait_for(lambda: not ImageChops.difference(editor_preview,screen().crop((410,400,580,560))).getbbox())
                assert app.poll() is None
                keys("alt+F4")
                assert app.wait(timeout=6)==0
                with protocol.open("rb") as stream:
                    stream.seek(len(events))
                    closed = re.findall(rb"(xdg_toplevel[@#]\d+)\.close\(",stream.read())
                assert closed==windows and windows[0]!=windows[1], (closed,windows)
                print("PASS KWin closed question and editor via Alt+F4",closed)
                assert xml.read_bytes()==xml_before and target.poll() is None
        finally:
            monitor.terminate()
            target.terminate()


def workbook():
    import verify_ocr_table as tables
    samples = Path(__file__).resolve().parents[2]/"tests/fixtures/ocr"
    out = home/"result"
    trace = home/"save.log"
    filters = ["interface='org.freedesktop.portal.FileChooser',member='SaveFile'",
               "interface='org.freedesktop.portal.Request',member='Response'"]
    with trace.open("w") as log, sp.Popen(["stdbuf","-oL","dbus-monitor","--session",*filters],stdout=log) as monitor, \
            sp.Popen(["./FlyPin.Save","--table-smoke",samples,out]) as app:
        try:
            input_event("mousemove",720,500,"click",1)
            denied = home/"blocked"
            denied.mkdir(mode=0o555)
            for i in range(6):
                for _ in range(200):
                    if trace.read_text().count("member=SaveFile") == i+1: break
                    assert app.poll() is None
                    time.sleep(.1)
                else: raise TimeoutError("Expected workbook SaveFile request")
                time.sleep(1)
                if i == 1:
                    assert not (out/"env/data/workbook-folder.txt").exists()
                    assert set(home.rglob("*.xlsx")) == {out/"table.xlsx", out/"merged.xlsx"}
                    keys("ctrl+a")
                    input_event("type","--delay",30,str(home/"first.xlsx"))
                elif i in (4,5):
                    if i == 5:
                        assert not list(denied.iterdir())
                        assert (out/"env/data/workbook-folder.txt").read_text() == "env/data/另一目录"
                    keys("ctrl+a")
                    input_event("type","--delay",30,str(denied/"blocked.xlsx" if i == 4 else home/"recovered.xlsx"))
                keys("Escape" if i == 0 else "Return")
                print("chooser", i)
            assert app.wait(timeout=15) == 0
            responses = re.findall(r"/(flypin_[0-9a-f]+); interface=org.freedesktop.portal.Request; member=Response\s+uint32 (\d+)",trace.read_text())
            print("SaveFile responses",responses)
            assert len({token for token,_ in responses}) == 6
            # GTK can report Escape as a dismissed window (2) instead of Cancel (1).
            assert responses[0][1] in {"1", "2"}
            assert [status for _,status in responses[1:]] == ["0"] * 5
            tables.check(out)
            edited = [row.copy() for row in tables.REPORT]
            edited[3][2] = tables.EDIT
            for path in (home/"first.xlsx", home/"FlyPin.xlsx", out/"env/data/另一目录/FlyPin.xlsx", home/"recovered.xlsx"):
                tables.verify(path,edited,tables.MERGES)
            print("PASS native Wayland portal cancelled, switched folder, denied write and retried")
        except Exception:
            print(trace.read_text()[-900:])
            if (out/"failure.txt").exists(): print((out/"failure.txt").read_text())
            raise
        finally:
            monitor.terminate()
            if app.poll() is None: app.kill()
            if denied.is_dir(): denied.chmod(0o700)


def exercise():
    # Ignore Weston's clock and the mouse cursor when checking for orphan windows.
    blank = screen().crop((0,40,1440,1000))
    def changed_pixels(previous):
        diff = ImageChops.difference(screen().crop((0,40,1440,1000)),previous)
        return sum(diff.convert("L").histogram()[50:])
    trace = home/"requests.log"
    def responses():
        return re.findall(r"member=Response\s+uint32 (\d+)",trace.read_text())
    def choose(point, location=None, escape=False):
        input_event("mousemove",point[0]+15,point[1]+30)
        before = screen()
        index = len(responses())
        requests = trace.read_text().count("member=OpenFile")
        offset = protocol.stat().st_size if parented else 0
        click(*point)
        wait_for(lambda: trace.read_text().count("member=OpenFile")>requests)
        time.sleep(1.2)
        if parented:
            parents = re.findall(r'member=OpenFile\s+string "(.*)"',trace.read_text())
            assert len(parents)==requests+1 and re.fullmatch(r"wayland:.+",parents[-1]), "missing Wayland parent"
            assert len(set(parents))==len(parents), "parent reused after chooser closed"
            print("PASS unique Wayland parent",len(parents))
        if kwin and index==0:
            # Require the KDE backend itself, not a fallback portal on KWin.
            sp.run(["gdbus","wait","--session","--timeout","3","org.freedesktop.impl.portal.desktop.kde"],
                   timeout=5,check=True)
            switch(2)
            wait_for(lambda: changed_pixels(blank)<3000)
            assert len(responses())==index
            switch(1)
            wait_for(lambda: changed_pixels(before)>40000)
            assert len(responses())==index
            print("PASS KDE picker remained on original KWin workspace")
        if escape:
            keys("Escape")
        elif kwin and location is None:
            # The centered Qt picker covers part of the teal test image.
            # Find its left and bottom edges, avoiding tooltips on the right.
            frame = screen()
            def teal(x,y):
                r,g,b = frame.getpixel((x,y))
                return min(g,b)-r > 55 and abs(g-b)<8
            left = next(x for x in range(720,200,-1) if teal(x,500))
            bottom = next(y for y in range(500,760) if teal(720,y))
            assert 250<left<495 and 645<bottom<755
            click(frame.width-left-50,bottom-23)
        elif location is None:
            delta = ImageChops.difference(screen(),before).convert("L").point(lambda v: 255 if v>90 else 0)
            left,top,right,bottom = delta.crop((0,35,1440,1000)).getbbox()
            assert right-left>850 and bottom-top>500
            # On Mutter the top of the header may be above the crop.
            click(left+47,top+35+(10 if mutter and top==0 else 23))
        else:
            if not kwin: keys("alt+Home","ctrl+l")
            keys("ctrl+a")
            input_event("type","--delay",32,str(location))
            keys("Return")
            time.sleep(1)
            if len(responses())==index:
                keys("Return")
        wait_for(lambda: len(responses())==index+1)
        time.sleep(.6)
        if parented:
            # Require the compositor to receive the portal import and restore
            # keyboard focus to the actual exporting surface after dismissal.
            with protocol.open("rb") as events:
                events.seek(offset)
                section = events.read().decode(errors="replace")
            (exported, owner), = re.findall(
                r"export_toplevel\(new id (zxdg_exported_v2@\d+), (wl_surface@\d+)\)",section)
            child, = set(re.findall(r"zxdg_imported_v[12]@\d+\.set_parent_of\((wl_surface@\d+)\)",section))
            focus = re.findall(r"wl_keyboard@\d+\.enter\(\d+, (wl_surface@\d+),",section)
            assert child in focus and focus[-1]==owner, (child,owner,focus)
            if kwin and index==0:
                assert focus.count(child)>=2, focus
                print("PASS chooser regained keyboard focus on workspace return")
            assert exported+".destroy()" in section and "Failed to associate" not in section
            print("PASS portal import, focus returned to owner and export released")
        code = responses()[-1]
        print("FileChooser response",code)
        assert code in ({"1","2"} if escape else {"1"} if location is None else {"0"})
    # This bus is created by dbus-run-session solely for this test.
    filters = ["interface='org.freedesktop.portal.FileChooser',member='OpenFile'",
               "interface='org.freedesktop.portal.Request',member='Response'",
               "interface='org.freedesktop.portal.Request',member='Close'"]
    with trace.open("w") as output, sp.Popen(["stdbuf","-oL","dbus-monitor","--session",*filters],stdout=output) as monitor:
        try:
            with editor() as (x,y):
                choose((x,y-54),escape=True)
                assert xml.read_bytes()==original and not list(data.glob('*.bak'))
                choose((x,y-54))
                assert xml.read_bytes()==original and not list(data.glob("*.bak"))
                print("PASS cancelled Wayland portal picker kept profile intact")
                choose((x,y-54),target)
                doc = ET.parse(xml)
                for key in ("LastFolder","Recent/string","Favorites/string"):
                    assert [node.text for node in doc.findall(key)]==["env/data/new location"]
                backup, = data.glob("image-save.xml.*.bak")
                assert backup.read_bytes()==original and not (data/"旧位置").exists()
                print("PASS native Wayland portal relink and original backup")
            with editor() as point:
                export(point,target)
                print("PASS JPEG after reopening relocated profile")
                time.sleep(.5)
                ordinary = data/"other location"
                ordinary.mkdir()
                before = xml.read_bytes()
                x,y = point
                choose((x+177,y-500),ordinary)
                assert xml.read_bytes()==before
                export(point,ordinary)
                time.sleep(.5)
                doc = ET.parse(xml)
                assert doc.findtext("LastFolder")=="env/data/other location"
                assert doc.findtext("Favorites/string")=="env/data/new location"
                assert list(data.glob("*.bak"))==[backup] and backup.read_bytes()==original
                print("PASS Change only updated history after export and preserved favorites")
                saved = xml.read_bytes()
                click(x+177,y-500)
                wait_for(lambda: trace.read_text().count("member=OpenFile")==5)
                time.sleep(1.3)
                assert len(responses())==4
            wait_for(lambda: changed_pixels(blank)<3000)
            print("PASS portal window withdrawn after terminating its client")
            # Closing the client connection must leave no modal dialog blocking the next run.
            with editor() as (x,y):
                assert xml.read_bytes()==saved
                choose((x+177,y-500))
                assert xml.read_bytes()==saved
                print("PASS interrupted client, reopen and cancel without changing history")
            wait_for(lambda: changed_pixels(blank)<3000)
            disconnected = dict(os.environ, DBUS_SESSION_BUS_ADDRESS="unix:path="+str(home/"absent-bus"))
            with editor(disconnected) as (x,y):
                before = screen().crop((0,40,1440,1000))
                click(x+177,y-500)
                wait_for(lambda: changed_pixels(before)>40000)
                time.sleep(.7)
                keys("shift+Escape")
                assert changed_pixels(before)>40000
                keys("Escape")
                wait_for(lambda: changed_pixels(before)<10000)
                assert xml.read_bytes()==saved
                print("PASS Escape closed only the fallback chooser, history unchanged")
                input_event("mousemove",x+160,y-460)
                click(x+177,y-500)
                wait_for(lambda: changed_pixels(before)>40000)
                time.sleep(.7)
                # Avalonia's managed fallback has two adjacent grey buttons,
                # OK and Cancel. Locate the pair in the nested desktop.
                frame = screen()
                def cancel_center():
                    grey = (204,204,204)
                    for row in range(90,frame.height-22,3):
                        for col in range(1,frame.width-165,3):
                            if all(frame.getpixel((col+dx,row+dy))==grey
                                   for dx in (0,65,84,149) for dy in (0,20)):
                                return col+120,row+12
                    raise AssertionError("Missing managed folder chooser buttons")
                click(*cancel_center())
                wait_for(lambda: changed_pixels(before)<10000)
                assert xml.read_bytes()==saved
                print("PASS no session bus, fallback chooser opened and cancelled")
            wait_for(lambda: changed_pixels(blank)<3000)
            with sp.Popen(["./FlyPin.Save",sample]) as owner:
                try:
                    x,y = save_button()
                    time.sleep(.7)
                    previous = trace.read_text()
                    count = previous.count("member=OpenFile")
                    if parented:
                        # Dismiss the transient chooser before closing its owner.
                        choose((x+177,y-500),escape=True)
                    else:
                        click(x+177,y-500)
                        wait_for(lambda: trace.read_text().count("member=OpenFile")>count)
                        time.sleep(1.5)
                        # Raise the editor by clicking only its visible teal test image.
                        image = screen()
                        visible = next(((a,b) for a in range(10,1430,10) for b in range(60,980,10)
                                        if image.getpixel((a,b))==(0,128,128)),None)
                        if visible:
                            click(*visible)
                        else:
                            keys("super+Tab")
                        time.sleep(.5)
                    assert save_button()==(x,y)
                    if kwin: click(x+222,y-635)
                    else: click(x+208,y-633)
                    assert owner.wait(timeout=7)==0
                finally:
                    if owner.poll() is None:
                        owner.terminate()
            wait_for(lambda: changed_pixels(blank)<3000)
            assert xml.read_bytes()==saved
            last = trace.read_text()[len(previous):]
            if parented:
                assert last.count("member=Response")==1 and "member=Close" not in last
                print("PASS modal cancelled, owner closed normally, no orphan or duplicate cancellation")
                return
            token, = re.findall(r'string "(flypin_[a-f0-9]{32})"',last)
            sender, = re.findall(r"sender=:(\d+\.\d+) .*member=OpenFile",last)
            path = "/org/freedesktop/portal/desktop/request/"+sender.replace(".","_")+"/"+token
            close, = re.findall(r"path=([^;]+); interface=org.freedesktop.portal.Request; member=Close",last)
            assert close==path and "member=Response" not in last
            print("PASS editor close sent Request.Close and withdrew the portal")
        except Exception:
            print(trace.read_text()[-1500:])
            raise
        finally:
            monitor.terminate()

command = ["weston","--backend=x11-backend.so","--renderer=pixman","--shell=desktop-shell.so",
           "--width=1440","--height=1000","--socket=private-picker","--idle-time=0","--no-config"]
if mutter:
    command = ["mutter","--nested","--wayland","--no-x11","--sm-disable","--wayland-display=private-picker"]
    if os.getenv("FLYPIN_MUTTER_PLUGIN"):
        command.append("--mutter-plugin="+os.environ["FLYPIN_MUTTER_PLUGIN"])
    outer.update(MUTTER_DEBUG_DUMMY_MODE_SPECS="1440x1000", WAYLAND_DEBUG="server")
if kwin:
    command = ["kwin_wayland","--x11-display",outer["DISPLAY"],"--width","1440","--height","1000",
               "--socket","private-picker"]
    outer.update(WAYLAND_DEBUG="server")
    config = home/"config"
    config.mkdir(exist_ok=True)
    (config/"kwinrc").write_text("[Desktops]\nNumber=2\nRows=1\n")
input_mode = os.getenv("FLYPIN_PLASMA_INPUT")
if input_mode:
    assert kwin and input_mode in ("pinyin", "plain")
    assert not os.getenv("FLYPIN_PLASMA_TRAY") and not os.getenv("FLYPIN_KDE_SCREENSHOT")
if input_mode == "pinyin":
    # KWin 6.6's empty skip list matches the unnamed nested X11 keyboard.
    # Keep this override local to the private compositor.
    outer["KWIN_DEVICE_SKIPS_INPUT_METHOD"] = "unused-test-device"
    with (config/"kwinrc").open("a") as profile:
        profile.write("[Wayland]\nInputMethod=/usr/share/applications/org.fcitx.Fcitx5.desktop\n")
    (config/"fcitx5").mkdir()
    (config/"fcitx5/profile").write_text("""[Groups/0]
Name=Default
Default Layout=us
DefaultIM=pinyin

[Groups/0/Items/0]
Name=keyboard-us
Layout=

[Groups/0/Items/1]
Name=pinyin
Layout=

[GroupOrder]
0=Default
""")
protocol = home/"compositor.log"
with protocol.open("wb") as events, sp.Popen(command,env=outer,stderr=events if parented else None) as compositor:
    try:
        for _ in range(80):
            if (home/"private-picker").is_socket(): break
            assert compositor.poll() is None
            time.sleep(.1)
        time.sleep(.8)
        if parented:
            # Xvfb has no outer window manager to focus the nested compositor.
            input_event("mousemove",720,500)
            position = sp.check_output(["xdotool","getmouselocation","--shell"],env=outer,text=True)
            xid = re.search(r"WINDOW=(\d+)",position)[1]
            input_event("windowfocus","--sync",xid)
        if os.getenv("FLYPIN_TEST_WORKBOOK_PICKER") == "1":
            workbook()
        elif os.getenv("FLYPIN_PLASMA_TRAY") == "1":
            plasma_tray()
        elif input_mode or os.getenv("FLYPIN_KDE_SCREENSHOT"):
            mode = os.getenv("FLYPIN_KDE_SCREENSHOT")
            if input_mode or os.getenv("FLYPIN_PLASMA_SHELL") == "1":
                with sp.Popen(["plasmashell"]) as shell:
                    try:
                        time.sleep(6)
                        assert shell.poll() is None
                        if input_mode:
                            plasma_input(input_mode == "pinyin")
                        else:
                            screenshot_question(mode)
                        assert shell.poll() is None
                    finally:
                        shell.terminate()
            else:
                screenshot_question(mode)
        else:
            exercise()
    finally:
        compositor.terminate()

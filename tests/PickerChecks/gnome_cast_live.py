"""Real GNOME ScreenCast chooser, only inside a disposable hosted GNOME session."""
from contextlib import ExitStack
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time

import wayland_gnome_input as gnome

EDGE_CASES = ("wheel-edge","wheel-side")
WHEEL_CASES = ("wheel-cancel","wheel-grant",*EDGE_CASES)
PIN_CASES = ("minimize", "minimize-freeze")


def launch(binary, mode):
    out = Path("artifacts/parity/gnome-cast-live", mode).resolve()
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="flypin-weston-", dir=os.environ["RUNNER_TEMP"]) as tmp:
        home = Path(tmp)
        app = home/"FlyPin"
        shutil.copytree(binary, app, ignore=shutil.ignore_patterns("env"))
        env = dict(os.environ, HOME=tmp, XDG_RUNTIME_DIR=tmp, XDG_CONFIG_HOME=tmp+"/config",
                   XDG_DATA_HOME=tmp+"/data", XDG_CACHE_HOME=tmp+"/cache", LANG="C.UTF-8",
                   LC_ALL="C.UTF-8", LIBGL_ALWAYS_SOFTWARE="1", XDG_SESSION_TYPE="wayland",
                   XDG_CURRENT_DESKTOP="GNOME", XDG_SESSION_DESKTOP="gnome", DESKTOP_SESSION="gnome",
                   GSETTINGS_BACKEND="memory", GTK_A11Y="atspi", GTK_USE_PORTAL="0", GDK_BACKEND="wayland")
        for key in list(env):
            if key.startswith(("DBUS_", "WAYLAND_", "PIPEWIRE_", "PULSE_")) or key in (
                    "DISPLAY", "XAUTHORITY", "NO_AT_BRIDGE", "AT_SPI_BUS_ADDRESS", "FLYPIN_GNOME_PAUSE"):
                del env[key]
        env["WAYLAND_DISPLAY"] = "flypin-test"
        if mode == "revoke":
            from wayland_record_input import prepare
            prepare(binary, app, env)
            env["FLYPIN_GNOME_CAST_STOP"] = "1"
        elif mode in WHEEL_CASES:
            (app/"env/bin").mkdir(parents=True)
            shutil.copy2(binary/"libflypin-portal.so", app/"env/bin")
            env["FLYPIN_TEST_WHEEL"]="1"
            if mode in EDGE_CASES:env["FLYPIN_TEST_EDGE"]="1"
            if mode=="wheel-side":env["FLYPIN_TEST_SIDE"]="1"
        elif mode in PIN_CASES:
            (app/"env/bin").mkdir(parents=True)
            shutil.copy2(binary/"libflypin-portal.so", app/"env/bin")
            env["FLYPIN_GNOME_PIN_MINIMIZE"] = "1"
            env["FLYPIN_GNOME_PIN_FREEZE"] = "1" if mode == "minimize-freeze" else "0"
            if mode == "minimize-freeze":
                env["FLYPIN_GNOME_CAST_STOP"] = "1"
        conf = home/"config/xdg-desktop-portal"
        conf.mkdir(parents=True)
        (conf/"portals.conf").write_text("[preferred]\ndefault=gnome;gtk;\norg.freedesktop.impl.portal.ScreenCast=gnome\n")
        with (out/"seat.log").open("wb") as log:
            result = sp.run(["xvfb-run", "-a", "dbus-run-session", "--", sys.executable, "-Bu",
                             Path(__file__).resolve(), "--seat", out], cwd=app, env=env,
                            stdout=log, stderr=sp.STDOUT, timeout=110)
        logs = (out/"seat.log").read_text(errors="replace").splitlines()
        warnings = [s for s in logs if not s.startswith("::") and
                    re.search("portal|screencast|pipewire|org.gnome.Shell.Introspect", s, re.I)
                    and not re.search("Activating service|Successfully activated", s)]
        if warnings and result.returncode and not any("probe result" in s for s in logs):
            print(f"::notice title={mode} portal warnings::" + " / ".join(warnings[-8:])[-920:])
        shell = out/"gnome.log"
        if shell.exists():
            errors = [s for s in shell.read_text(errors="replace").splitlines()
                      if re.search("JS ERROR|portal|screencast|pipewire|Introspect", s, re.I)]
            if errors:
                print(f"::notice title={mode} Shell details::" + " / ".join(errors[-6:])[-900:])
        for line in logs:
            if line.startswith("::notice") or line.startswith("::error"):
                print(line[:950])
        if result.returncode:
            print("::error::" + " ".join(logs[-14:])[-930:])
        return result.returncode


def seat(stack, out):
    home = Path.home()
    assert home.parent == Path(os.environ["RUNNER_TEMP"]) and Path.cwd() == home/"FlyPin"
    assert os.environ.pop("WAYLAND_DISPLAY") == "flypin-test"
    shell_env = gnome.profile(os.environ.copy(), out, resident=True)
    if out.name in PIN_CASES or out.name in EDGE_CASES:
        shell_env["FLYPIN_GNOME_CAST_PEER"] = str(os.getpid())
    extension = home/"data/gnome-shell/extensions/geometry@flypin"
    extension.mkdir()
    shutil.copyfile(Path(__file__).with_suffix(".js"), extension/"extension.js")
    (extension/"metadata.json").write_text(json.dumps(dict(uuid=extension.name, name="Geometry",
        description="Private chooser geometry", **{"shell-version":["46", "50"]})))
    schema = home/"schemas"
    (schema/"99_zcast.gschema.override").write_text(
        "[org.gnome.shell]\nenabled-extensions=['capture-observer@flypin','geometry@flypin']\n")
    sp.run(["glib-compile-schemas", schema], check=True)
    os.environ.pop("DISPLAY")
    import gi
    gi.require_version("Atspi", "2.0")
    from gi.repository import Atspi, GLib, Gio

    def start(name, args, env=None):
        log = stack.enter_context((out/(name+".log")).open("wb"))
        p = sp.Popen(args, stdout=log, stderr=sp.STDOUT, env=env)
        def close():
            if p.poll() is None:
                p.terminate()
                try:
                    p.wait(timeout=3)
                except sp.TimeoutExpired:
                    p.kill()
                    p.wait()
        stack.callback(close)
        return p

    def pump(seconds):
        end = time.monotonic()+seconds
        while time.monotonic() < end:
            for _ in range(30):
                if not GLib.MainContext.default().iteration(False):
                    break
            time.sleep(.008)

    def wait(check, what, seconds=8):
        end = time.monotonic()+seconds
        while not check():
            if time.monotonic() > end:
                raise TimeoutError(what)
            pump(.03)

    start("pipewire", ["pipewire"])
    wait((home/"pipewire-0").is_socket, "PipeWire")
    start("wireplumber", ["wireplumber"])
    shell = start("gnome", ["gnome-shell", "--headless", "--virtual-monitor=1600x1000@60",
                    "--wayland", "--no-x11", "--wayland-display=flypin-test"], shell_env)
    wait(lambda: (out/"shell-ready").exists() and (home/"flypin-test").is_socket(), "Shell ready", 30)
    os.environ["WAYLAND_DISPLAY"] = "flypin-test"
    sp.run(["dbus-update-activation-environment", "WAYLAND_DISPLAY", "DISPLAY=", "GDK_BACKEND",
            "GTK_A11Y", "XDG_CURRENT_DESKTOP"], check=True)
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gtk
    Atspi.init()
    bus = Gio.bus_get_sync(Gio.BusType.SESSION)
    portal = "org.freedesktop.portal.Desktop"
    backend = "org.freedesktop.impl.portal.desktop.gnome"
    root = "/org/freedesktop/portal/desktop"
    def service(name, interface, exe):
        desc = sp.check_output(["gdbus", "introspect", "--session", "--dest", name,
                                "--object-path", root], text=True, timeout=18)
        (out/(exe+".txt")).write_text(desc)
        assert interface in desc, name
        db = "org.freedesktop.DBus"
        pid, = bus.call_sync(db, "/org/freedesktop/DBus", db, "GetConnectionUnixProcessID",
                             GLib.Variant("(s)", (name,)), None, 0, 2500, None).unpack()
        assert Path(f"/proc/{pid}/exe").resolve().name == exe
        return pid
    service(portal, "org.freedesktop.portal.ScreenCast", "xdg-desktop-portal")
    owner = service(backend, "org.freedesktop.impl.portal.ScreenCast", "xdg-desktop-portal-gnome")
    monitor = start("portal", ["stdbuf", "-oL", "dbus-monitor", "--session",
        "interface='org.freedesktop.portal.RemoteDesktop'", "interface='org.freedesktop.impl.portal.RemoteDesktop'",
        "interface='org.freedesktop.portal.ScreenCast'", "interface='org.freedesktop.portal.Request'",
        "interface='org.freedesktop.portal.Session'", "interface='org.freedesktop.impl.portal.ScreenCast'",
        "interface='org.gnome.Shell.Introspect'", "interface='org.gnome.Mutter.ScreenCast'",
        "type='error'"])
    title = "FlyPin cast sample"
    src = Gtk.Window(title=title)
    src.set_decorated(False)
    src.set_default_size(320, 200)
    color = [0, 1, 0]
    painted = []
    def paint(_, cr):
        cr.set_source_rgb(*color)
        cr.paint()
        painted[:] = color
        return True
    sideways=out.name=="wheel-side"
    received=[]
    changes=[]
    if out.name in ("wheel-grant",*EDGE_CASES):
        from gi.repository import Gdk
        viewport=Gtk.ScrolledWindow()
        viewport.set_policy(Gtk.PolicyType.EXTERNAL,Gtk.PolicyType.EXTERNAL)
        content=Gtk.DrawingArea()
        if out.name in EDGE_CASES:
            from gi.repository import GdkPixbuf
            import random
            w,h=(580,200) if sideways else (320,460)
            data=GLib.Bytes.new(random.Random(93).randbytes(w*h*3))
            pixels=GdkPixbuf.Pixbuf.new_from_bytes(data,GdkPixbuf.Colorspace.RGB,False,8,w,h,w*3)
            def draw_page(_,cr):
                Gdk.cairo_set_source_pixbuf(cr,pixels,0,0)
                cr.paint()
                return True
            content.set_size_request(w,h)
            content.connect("draw",draw_page)
        else:
            content.set_size_request(2600,2200)
            content.connect("draw",paint)
        viewport.add(content)
        src.add(viewport)
        def scroll(_,e):
            d=e.direction.value_nick
            if e.direction==Gdk.ScrollDirection.SMOOTH:
                ok,dx,dy=e.get_scroll_deltas()
                if not ok or not (dx or dy): return False
                d=f"s({dx},{dy})"
            received.append((d,round(e.x_root),round(e.y_root)))
            return False
        viewport.connect("scroll-event",scroll)
    else:
        src.connect("draw", paint)
    src.show_all()
    pump(.85)
    if out.name in ("wheel-grant",*EDGE_CASES):
        axes=[viewport.get_hadjustment(),viewport.get_vadjustment()]
        initial=(120,0) if sideways else (0,120) if out.name in EDGE_CASES else (900,900)
        for axis,val in zip(axes,initial): axis.set_value(val)
        pump(.6)
        def position(): return tuple(round(a.get_value()) for a in axes)
        assert position()==initial,position()
        changes.append(position())
        for axis in axes:
            axis.connect("value-changed",lambda _:changes.append(position()))
    assert src.get_mapped() and monitor.poll() is None

    def state():
        path = home/"focus.json"
        return json.loads(path.read_text()) if path.exists() else {}

    def shell_items():
        items = state().get("labels", [])
        return items if any(re.search("share|screen cast|FlyPin cast sample", i[1], re.I) for i in items) else []

    def focus():
        if shell_items():
            return [-1, 0, 0, 1600, 1000]
        view = state()
        # On GNOME 46 the Share Screen surface may report the compositor
        # as its Wayland peer while the accessible tree belongs to the backend.
        # Limit the exception to our private Shell and this exact dialog.
        candidates = [row[:5] for row in view.get("windows", [])
                      if row[0] in (owner, shell.pid) and row[3] > 150 and row[4] > 100
                      and row[5] in (("Share Screen","Remote Desktop","Allow Remote Interaction") if out.name in WHEEL_CASES else ("Share Screen",))]
        return candidates[0] if len(candidates) == 1 else []

    def active():
        target = focus()
        return target and (target[0] == -1 or state().get("focus") == target)

    def snap(label):
        gnome.send("screen")
        shutil.copyfile(home/"weston-frame.png", out/(label+".png"))

    def widgets():
        if shell_items():
            return shell_items()
        def children(node):
            for i in range(node.get_child_count()):
                child = node.get_child_at_index(i)
                if child:
                    yield child
        matches = []
        for top in children(Atspi.get_desktop(0)):
            if top.get_process_id() != owner:
                continue
            nodes = [top]
            for node in nodes:
                assert len(nodes) < 500
                nodes.extend(children(node))
                component = node.get_component_iface()
                if not component:
                    continue
                r = component.get_extents(Atspi.CoordType.WINDOW)
                if r.width > 0 and r.height > 0:
                    matches.append((node.get_role_name(), node.get_name() or "",
                        r.x+r.width//2, r.y+r.height//2, r.width, r.height))
        return matches

    def click(item):
        pid, x, y, width, height = focus()
        assert (pid == -1 if item[0] == "shell" else pid in (owner, shell.pid))
        assert 0 <= item[2] < width and 0 <= item[3] < height, (item, focus())
        gnome.send("move", x+item[2], y+item[3])
        pump(.08)
        assert focus()[:1] == [pid]
        gnome.send("button", True)
        pump(.07)
        gnome.send("button", False)
        pump(.25)

    trace = out/"portal.log"
    def report(mode):
        events = trace.read_text(errors="replace")
        calls = [(i, m) for i, m in re.findall(r"interface=([\w.]+); member=(\w+)", events)
                 if i != "org.gnome.Shell.Introspect"]
        status = re.findall(r"member=Response\s+uint32 (\d+)", events)
        print(f"::notice title={mode} D-Bus::{[(i.replace('org.freedesktop.', ''), m) for i,m in calls[-14:]]} responses={status}")
        errors = re.findall(r"error .*?error_name=([^\s]+).*?\n\s*string (.*)", events)
        if errors:
            print(f"::notice title={mode} D-Bus errors::{str(errors[-4:])[:780]}")
        print(f"::notice title={mode} chooser::backend PID {owner}, shell {shell.pid} {json.dumps(state())[:750]}")
    def stop_sharing(app, folder, start_at):
        def events():
            return trace.read_bytes()[start_at:].decode(errors="replace")
        wait(lambda: (folder/"stop").exists() or app.poll() is not None, "recording in progress", 23)
        assert app.poll() is None and (folder/"stream").is_file(), "recording did not start"
        size = (folder/"stream").read_text()
        wait(lambda: state().get("sharing"), "GNOME Stop Screen Sharing indicator", 3)
        snap("sharing")
        before = state()
        print(f"::notice title=GNOME live recording::{size} {before.get('sharing')} {before.get('windows')}")
        (indicator,) = before["sharing"]
        x, y = indicator[:2]
        assert 0 < x < 1600 and 0 < y < 60 and not before.get("modal")
        sessions = set(re.findall(r"/org/freedesktop/portal/desktop/session/[\d_]+/flypin_[\da-f]+", events()))
        session, = sessions
        closed = f"path={session}; interface=org.freedesktop.portal.Session; member=Closed"
        close = f"path={session}; interface=org.freedesktop.portal.Session; member=Close\n"
        assert closed not in events() and close not in events()
        gnome.send("move", x, y)
        pump(.12)
        assert state().get("sharing") == [indicator]
        gnome.send("button", True)
        pump(.08)
        gnome.send("button", False)
        wait(lambda: closed in events(), "system Session.Closed", 8)
        assert close not in events().split(closed)[0], "client initiated stop"
        color[:] = [1, 0, 1]
        src.queue_draw()
        wait(lambda: not state().get("sharing"), "Shell sharing indicator cleared")
        wait(lambda: (folder/"sealed").exists() or app.poll() is not None, "recoverable closed take", 12)
        sealed = (folder/"sealed").read_text()
        assert sealed
        print(f"::notice title=GNOME revoked::{size}, Shell click ({x},{y}), Session.Closed, {sealed}")

    def verify_movie(folder):
        movie, = folder.glob("FlyPin_*.mp4")
        shutil.copy2(movie, out/movie.name)
        probe = json.loads(sp.check_output(["ffprobe", "-v", "error", "-show_entries",
                           "stream=codec_name,width,height", "-of", "json", movie], timeout=8))
        stream, = probe["streams"]
        assert stream == dict(codec_name="h264", width=192, height=110), stream
        data = sp.check_output(["ffmpeg", "-nostdin", "-v", "error", "-xerror", "-i", movie,
                                "-an", "-fps_mode", "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"], timeout=15)
        count, trailing = divmod(len(data), 192*110*3)
        assert count >= 8 and trailing == 0, (count, trailing)
        peak = max(max(data[0::3]), 255-min(data[1::3]), max(data[2::3]))
        print(f"::notice title=GNOME recording export::{count} H.264 frames 192x110, green peak error {peak}")
        assert peak <= 8, peak

    def minimize_source(app, folder, start_at):
        from PIL import Image
        manual = out.name == "minimize-freeze"
        def mark(name):
            path = folder/name
            wait(lambda: (path.exists() and path.stat().st_size > 0) or app.poll() is not None,
                 "live pin "+name, 18)
            assert path.exists(), (name, state(), app.returncode)
            return path
        def colors(name):
            with Image.open(folder/(name+".png")) as img:
                assert img.size == (192, 110)
                return img.convert("RGB").getcolors(8)
        mark("before.png")
        assert colors("before") == [(21120, (0, 255, 0))]
        (original,) = state()["sample"]
        wid, minimized, visible = original
        assert not minimized and visible
        def closed():
            events = trace.read_bytes()[start_at:].decode(errors="replace")
            return "interface=org.freedesktop.portal.Session; member=Closed" in events
        assert not closed()
        src.iconify()
        wait(lambda: state()["sample"] == [[wid, True, False]], "same GTK source minimized")
        if manual:
            from wayland_record_input import pipewire_snapshot
            def events():
                return trace.read_bytes()[start_at:].decode(errors="replace")
            session, = set(re.findall(r"/org/freedesktop/portal/desktop/session/[\d_]+/flypin_[\da-f]+", events()))
            close = f"path={session}; interface=org.freedesktop.portal.Session; member=Close\n"
            assert close not in events() and not closed()
            stream = re.search(r'string "streams"\s+variant\s+array\s*\[\s*struct\s*\{\s*uint32 (\d+)', events())
            assert stream, events().split('string "streams"')[-1][:240]
            node = int(stream[1])
            def links():
                return sum(n["type"] == "PipeWire:Interface:Link" and int(n["info"]["output-node-id"]) == node
                           for n in pipewire_snapshot())
            wait(lambda: state().get("sharing") and links() > 0, "live minimized source and active PipeWire link")
            before = links()
            assert before > 0 and state()["sample"] == [[wid, True, False]]
        (folder/"minimized").touch()
        observed = mark("observed").read_text()
        assert state()["sample"] == [[wid, True, False]]
        snap("source-minimized")
        print(f"::notice title=GNOME F04-34 minimized::window {wid} Closed={closed()} {observed} pixels={colors('minimized')}")
        if manual:
            wait(lambda: close in events() and not state().get("sharing") and links() == 0, "menu freeze released stream")
            assert events().count(close) == 1 and "interface=org.freedesktop.portal.Session; member=Closed" not in events().split(close)[0]
            assert "retained=True" in observed and colors("minimized") == [(21120, (0, 255, 0))]
            assert state()["sample"] == [[wid, True, False]] and app.poll() is None
        (home/f"restore-{wid}").touch()
        wait(lambda: state()["sample"] == [[wid, False, True]], "same GTK source restored")
        color[:] = [0, 0, 1]
        src.queue_draw()
        if manual:
            wait(lambda: painted == [0, 0, 1], "restored GTK painted blue")
        pump(.35)
        (folder/"restored").touch()
        snap("source-restored")
        result = mark("result").read_text()
        print(f"::notice title=GNOME F04-34 restored::window {wid} {result} pixels={colors('restored')}")
        if manual:
            assert colors("restored") == [(21120, (0, 255, 0))] and links() == 0 and events().count(close) == 1
            print(f"::notice title=GNOME F04-34 freeze::menu click while minimized, Session.Close once, node {node} links {before}->0->0, source painted blue, pin retained 21120 green pixels")

    def run(mode):
        start_at = trace.stat().st_size
        start_msg="interface=org.freedesktop.impl.portal."+("RemoteDesktop" if mode in WHEEL_CASES else "ScreenCast")+"; member=Start"
        folder = out/"work"
        if mode in ("revoke", *PIN_CASES):
            from PIL import Image
            assert not folder.exists()
            Image.new("RGB", (320, 200), "red").save(out/"seed.png")
            assert not state().get("sharing")
            flag = "--cast-interrupt-smoke" if mode == "revoke" else "--cast-liveend-smoke"
            app = start(mode, ["./FlyPin.Save", flag, out/"seed.png", folder])
        else:
            app = start(mode, ["./FlyPin.Save", "--probe-window-cast"])
        wait(lambda: focus() or app.poll() is not None, "chooser foreground", 17 if mode in ("revoke", *PIN_CASES) else 5.8)
        pump(.35)
        snap(mode)
        assert focus() and start_msg in trace.read_text(errors="replace"), (mode, state())
        items = []
        for _ in range(8):
            items = widgets()
            if any("cancel" in i[1].lower() or title in i[1] for i in items):
                break
            pump(.12)
        (out/(mode+".json")).write_text(json.dumps([focus(), items], indent=2))
        print(f"::notice title={mode} controls::{focus()} {[i for i in items if i[1]][:12]}")
        if mode in ("cancel","wheel-cancel"):
            cancel = next((i for i in items if i[1].lower() == "cancel"), None)
            if cancel:
                click(cancel)
            else:
                assert active()
                gnome.send("key", "Escape", True)
                pump(.1)
                gnome.send("key", "Escape", False)
        else:
            if mode in ("wheel-grant",*EDGE_CASES):
                # The system dialog keeps screen sharing and pointer consent
                # separate. Only exercise the checkbox on this private test seat.
                (permission,)=[i for i in items if i[:2]==("check box","Allow Remote Interaction")]
                assert focus()[0] in (owner,shell.pid) and active()
                click(permission)
            source = next((i for i in items if title in i[1]), None)
            if source is None:
                choices = [i for i in items if i[0] in ("list item", "table row", "icon")]
                assert len(choices) == 1, ("no unique test window", items[:15])
                source = choices[0]
            click(source)
            snap("selected")
            if focus():
                updated = widgets()
                (out/"selected.json").write_text(json.dumps([focus(), updated], indent=2))
                share = next((i for i in updated if i[1].lower() in ("share", "allow", "start")), None)
                if share:
                    click(share)
                else:
                    assert active()
                    gnome.send("key", "Return", True)
                    pump(.1)
                    gnome.send("key", "Return", False)
        if mode in EDGE_CASES:
            def handshake(step):
                wait(lambda:(home/("edge-"+step)).exists() or app.poll()!=None,step,10)
                assert app.poll()==None, (step,(out/(mode+".log")).read_text()[-450:])
            for step,button in [("down",5),("up",4),("again",4)]:
                handshake(step)
                (doc,)=[r for r in state()["windows"] if r[0]==os.getpid() and r[5]==title]
                gnome.send("move",doc[1]+120,doc[2]+80)
                pump(.12)
                before=len(received)
                gnome.send("wheel",button+2 if sideways else button)
                wait(lambda:len(received)>before,"manual wheel")
                pump(.22)
                (home/("edge-"+step+"-ok")).touch()
            handshake("focus")
            peer=Gtk.Window(title="FlyPin scroll focus")
            peer.set_decorated(False)
            peer.set_default_size(130,80)
            peer.show_all()
            wait(lambda:peer.is_active() and (home/"focused").is_file(),"second window")
            (home/"edge-focus-ok").touch()
        if mode == "revoke":
            stop_sharing(app, folder, start_at)
        if mode in PIN_CASES:
            minimize_source(app, folder, start_at)
        wait(lambda: app.poll() is not None, mode+" probe exit", 25 if mode == "revoke" or mode in WHEEL_CASES else 10)
        pump(.2)
        text = (out/(mode+".log")).read_text(errors="replace")
        events = trace.read_bytes()[start_at:].decode(errors="replace")
        methods = re.findall(r"interface=org\.freedesktop\.portal\.ScreenCast; member=(\w+)", events)
        responses = re.findall(r"interface=org\.freedesktop\.portal\.Request; member=Response\s+uint32 (\d+)", events)
        print(f"::notice title={mode} probe result::{app.returncode} {methods} {responses} {text.splitlines()[:3]}", flush=True)
        assert app.returncode == 0 and (mode in ("revoke", *PIN_CASES) or "ScreenCast Start" in text)
        assert start_msg in events
        if mode in WHEEL_CASES:
            remote = re.findall(r"interface=org\.freedesktop\.portal\.RemoteDesktop; member=(\w+)", events)
            print(f"::notice title=GNOME F06-07 {mode}::{remote[:3]} events={received} window={text.splitlines()[1:5]}",flush=True)
            assert remote[:3]==["CreateSession","SelectDevices","Start"]
            if mode=="wheel-cancel":
                assert responses==["0","0","0","1"] and "declined" in text and len(remote)==3 and not received
            else:
                assert responses==["0"]*4 and "pointer=True" in text
                if mode in EDGE_CASES:
                    print(f"::notice title=GNOME F06-07 endpoint::{changes} {text.splitlines()[-8:]}",flush=True)
                    assert peer.is_active() and position()==((260,0) if sideways else (0,0)) and "idle=3" in text
                    assert len(received)>6 and remote[3:]==["NotifyPointerMotionAbsolute","NotifyPointerAxisDiscrete"]*(len(received)-3)
                    assert all(d==("s(1.0,0.0)" if sideways else "s(0.0,-1.0)") and (x,y)==(160,100) for d,x,y in received[3:])
                    return
                assert remote[3:]==["NotifyPointerMotionAbsolute","NotifyPointerAxisDiscrete"]*12
                print(f"::notice title=GTK actual adjustments::{changes[:36]}",flush=True)
                assert received and all(t[1:]==(160,100) for t in received),received
                movement=[]
                for (x,y),(nx,ny) in zip(changes,changes[1:]):
                    if (x,y)==(nx,ny): continue
                    assert x==nx or y==ny
                    movement.append(("down" if ny>y else "up") if ny!=y else ("right" if nx>x else "left"))
                assert movement==[d for d in ("down","up","right","left") for _ in range(3)],movement
            return
        expected = ["CreateSession", "SelectSources", "Start"]
        if mode in ("cancel","wheel-cancel"):
            assert responses == ["0", "0", "1"] and methods == expected and "declined" in text.splitlines()
        else:
            assert responses == ["0", "0", "0"] and methods == expected+["OpenPipeWireRemote"]
            if mode == "revoke":
                verify_movie(folder)
            elif mode in PIN_CASES:
                assert "retained=True" in (folder/"observed").read_text()
                assert "live=False ended=True identical=True" in (folder/"result").read_text()
            else:
                assert re.search(r"^window [1-9]\d*x[1-9]\d*$", text, re.M)
        print(f"::notice title=GNOME ScreenCast {mode}::{methods} {responses} {text.splitlines()[-1:]}")

    mode = out.name
    assert mode in ("cancel", "grant", "revoke", *PIN_CASES, *WHEEL_CASES)
    try:
        run(mode)
    except Exception:
        if not (out/(mode+".json")).exists(): report(mode)
        if (out/(mode+".log")).exists():
            print("::notice::" + " ".join((out/(mode+".log")).read_text(errors="replace").split())[:700])
        snap(mode+"-failure")
        raise


if __name__ == "__main__":
    assert sys.flags.optimize == 0 and os.getenv("GITHUB_ACTIONS") == "true"
    assert os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and os.getenv("RUNNER_OS") == "Linux"
    if sys.argv[1] == "--seat":
        with ExitStack() as stack:
            seat(stack, Path(sys.argv[2]))
    else:
        # Keep a hung chooser or a dead portal backend out of the other case.
        modes = sys.argv[2:] or ["cancel", "grant"]
        assert set(modes) <= {"cancel", "grant", "revoke", *PIN_CASES, *WHEEL_CASES}
        failed = [mode for mode in modes if launch(Path(sys.argv[1]).resolve(strict=True), mode)]
        assert not failed, failed

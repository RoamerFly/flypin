"""Run production FlyPin and a separate GTK client on a private Wayland seat.

Only the compositor and test driver see Xvfb. The screenshot portal returns a generated
frame, and the tray host uses StatusNotifierItem. This does not test grants
from a real user's desktop or claim access to an actual display.
Pass FLYPIN_THROUGH_COMPOSITOR=mutter to run pass-through on nested Mutter.
Weston pass-through uses a separate supervisor for the three native processes.
focus-fullscreen and focus-maximized use the WaylandInputObserver test build.
Only the private GTK window's own F1 release triggers the test portal, which
returns an actual Xvfb frame of the nested desktop. No system key grab is used.
FLYPIN_FOCUS_ONLY=finish limits checks to Enter, clipboard and wheel delivery.
FLYPIN_FOCUS_COMPOSITOR=weston selects Weston instead of the default Mutter.
FLYPIN_FOCUS_COMPOSITOR=gnome runs the opt-in adapter in a private GNOME Shell 46.
release-fresh, release-legacy and release-candidate bind F1 from the tray
without writing a startup shortcut preference to any of the test profiles.
refresh-* use the same observer and a scrolling GTK source on Weston.
The isolated portal returns a new frame only after a second interactive
request. refresh-late sends that response during an explicit cancellation.
record-* also exercise independent ScreenCast authorization and real private
PipeWire video. Ink and confirmed workbench recording cases export private MP4s.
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


PIN_SCENARIOS = ("pin-alpha", "pin-file", "pin-multi", "pin-folder", "pin-text", "pin-color")
THROUGH_SCENARIOS = ("through-click", "through-edge", "through-leave")
RELEASE_SCENARIOS = ("release-fresh", "release-legacy", "release-candidate")
NESTED_SCENARIOS = ("nested-pointer","nested-no-pointer","nested-away")
REFRESH_SCENARIOS = ("refresh-source", "refresh-button", "refresh-denied", "refresh-size",
                     "refresh-missing", "refresh-focus", "refresh-late", "refresh-access")
QUESTION_SCENARIOS = ("question-web","question-chat","question-copy","question-copy-gnome",
                      "question-copy-weston","question-copy-hold","question-overlap","question-fullscreen")
GRANT_SCENARIOS = ("resident-keys","resident-fresh","resident-rebind","resident-conflict")
RESIDENT_SCENARIOS = ("resident-duplicate","resident-image","resident-delay",*GRANT_SCENARIOS)
REUSE_SCENARIOS = ("record-reuse","record-moved","record-gone","record-size","record-stale","record-redraw",
                   "record-dry","record-still")
REVOKE_SCENARIOS = ("record-encoder-live","record-resize-live","record-revoked","record-revoked-quick","record-revoked-paused")
RECORD_SCENARIOS = ("record-key","record-button","record-denied","record-cancel","record-ink","record-monitor",*REVOKE_SCENARIOS,
                    "record-gnome-ink",*REUSE_SCENARIOS)
FOCUS_SCENARIOS = ("focus-fullscreen", "focus-maximized", *RELEASE_SCENARIOS, *REFRESH_SCENARIOS,
                   *QUESTION_SCENARIOS, *RECORD_SCENARIOS)
SCENARIOS = ("tray-escape", "color-copy", "enter", "copy", "direct", "save-cancel", *RESIDENT_SCENARIOS,
             "alt-guides", "alt-export", "pin-geometry", "pin-nudge-hint", *PIN_SCENARIOS, *THROUGH_SCENARIOS, *FOCUS_SCENARIOS, *NESTED_SCENARIOS)
SIZE = (1600, 1000)
BOX = (250,170,1090,500)
SOURCE = (56,74,98)


def compositor_for(name):
    if name in REVOKE_SCENARIOS:
        return "weston"
    if name in RESIDENT_SCENARIOS or name=="record-gnome-ink":
        assert os.getenv("FLYPIN_FOCUS_COMPOSITOR")=="gnome"
        return "gnome"
    if name.startswith("question-copy"):
        return "weston" if name in ("question-copy-weston","question-copy-hold") else "mutter"
    if name in FOCUS_SCENARIOS:
        backend = os.getenv("FLYPIN_FOCUS_COMPOSITOR","weston" if name in REFRESH_SCENARIOS else "mutter")
        if backend=="gnome":
            assert name in ("question-overlap","question-fullscreen","focus-fullscreen","focus-maximized")
        else:
            assert backend in ("mutter","weston"), backend
        return backend
    if name not in THROUGH_SCENARIOS:
        return "weston"
    backend = os.getenv("FLYPIN_THROUGH_COMPOSITOR","weston")
    assert backend in ("weston","mutter"), backend
    return backend


def trace_weston(name):
    return name in THROUGH_SCENARIOS and compositor_for(name)=="weston"


def record(out, message):
    # Shared monotonic clock for the driver and the supervisor. Preserve
    # each line even if GTK exits from its display error handler.
    with (out/"timeline.log").open("a",encoding="utf-8") as log:
        log.write(f"{time.monotonic():.3f} {message}\n")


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
            shutil.copytree(binary, app, ignore=shutil.ignore_patterns("env","libflypin-portal.so"))
            env = dict(os.environ, HOME=temp, XDG_RUNTIME_DIR=temp, XDG_CONFIG_HOME=temp+"/config",
                       XDG_DATA_HOME=temp+"/data", XDG_CACHE_HOME=temp+"/cache", GDK_BACKEND="wayland",
                       XDG_SESSION_TYPE="wayland", GTK_USE_PORTAL="0", NO_AT_BRIDGE="1",
                       LIBGL_ALWAYS_SOFTWARE="1", LANG="C.UTF-8")
            for key in ("DISPLAY", "WAYLAND_DISPLAY", "WAYLAND_SOCKET", "DBUS_SESSION_BUS_ADDRESS",
                        "DBUS_STARTER_ADDRESS", "DBUS_STARTER_BUS_TYPE", "XDG_CURRENT_DESKTOP", "SWAYSOCK"):
                env.pop(key, None)
            if name in FOCUS_SCENARIOS or name in NESTED_SCENARIOS:
                env["FLYPIN_WAYLAND_OBSERVE"] = "1"
            if name in GRANT_SCENARIOS:
                env.pop("NO_AT_BRIDGE",None)
                # GNOME itself can activate the portal during session startup,
                # before the GTK test window exists. Set its D-Bus environment
                # and desktop backend preference before starting the private bus.
                env.update(GSETTINGS_BACKEND="memory",GTK_A11Y="atspi",XDG_CURRENT_DESKTOP="GNOME",
                           XDG_SESSION_DESKTOP="gnome",DESKTOP_SESSION="gnome",WAYLAND_DISPLAY="flypin-test")
                config=home/"config/xdg-desktop-portal"
                config.mkdir(parents=True)
                (config/"portals.conf").write_text("[preferred]\ndefault=gnome;gtk;\norg.freedesktop.impl.portal.GlobalShortcuts=gnome\n")
            if name in QUESTION_SCENARIOS:
                env["FLYPIN_WAYLAND_QUESTION"] = "1"
                env["WEBKIT_DISABLE_DMABUF_RENDERER"] = "1"
            if name in NESTED_SCENARIOS:
                env["FLYPIN_WAYLAND_NESTED"] = "1"
            if name in ("pin-geometry","pin-nudge-hint"):
                env.update(FLYPIN_WAYLAND_OBSERVE="1",FLYPIN_WAYLAND_RELEASE="1")
                if name=="pin-nudge-hint":
                    env["FLYPIN_WAYLAND_PIN_HINT"]="1"
            if name in RELEASE_SCENARIOS:
                env["FLYPIN_WAYLAND_RELEASE"] = "1"
            if name in REFRESH_SCENARIOS:
                env["FLYPIN_WAYLAND_REFRESH"] = "1"
            if name in RECORD_SCENARIOS:
                import wayland_record_input as recorder
                recorder.prepare(binary,app,env)
            if env.get("CLOCK_CAMERA_UI")=="1":
                assert name in ("record-revoked-paused","record-resize-live") and env.get("CLOCK_CAMERA_DROP")!="1"
                env.update(TMPDIR=temp,CLOCK_CAMERA="1",FLYPIN_XVFB_TEST="1",FLYPIN_XVFB_CAMERA="1")
            if name in ("record-monitor","record-gnome-ink",*REVOKE_SCENARIOS):
                env["FLYPIN_WAYLAND_MONITOR"] = "1"
            if name in REVOKE_SCENARIOS:
                env["FLYPIN_WAYLAND_REVOCATION"] = "1"
            if name=="record-resize-live":
                env["FLYPIN_WAYLAND_RESIZE_LIVE"]="1"
            if name=="record-encoder-live":
                from wayland_resize_live import interrupt_private_encoder
                interrupt_private_encoder(app,env)
            secondary_resize = name=="record-gnome-ink" and env.get("FLYPIN_SECONDARY_RESIZE")=="1"
            if secondary_resize:
                assert env.get("FLYPIN_GNOME_INK_SECONDARY")=="1"
                env.update(FLYPIN_WAYLAND_REVOCATION="1",FLYPIN_WAYLAND_RESIZE_LIVE="1")
            if secondary_resize or name in ("record-revoked-paused","record-resize-live","record-encoder-live"):
                library=binary/"libflypin-portal.so"
                assert library.is_file() and not library.is_symlink() and library.stat().st_size>0
                shutil.copy2(library,app/"env/bin"/library.name)
                env["FLYPIN_WAYLAND_NATIVE_PAUSED"]="1"
            if name=="record-gnome-ink":
                env["FLYPIN_WAYLAND_MONITOR_INK"] = "1"
            if name in REUSE_SCENARIOS:
                env["FLYPIN_WAYLAND_REUSE"] = "1"
            command = ["xvfb-run", "-a", "-s", "-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                       "dbus-run-session", "--", sys.executable, "-Bu", Path(__file__).resolve(),
                       "--seat", name, out]
            # A compositor helper can retain its inherited stderr after the
            # display exits. A file preserves the first error without waiting
            # for every descendant to close its copy of a pipe.
            with (out/"seat.log").open("wb") as output:
                try:
                    timeout = 105 if name in ("record-ink","record-monitor",*REVOKE_SCENARIOS) or name in REUSE_SCENARIOS or compositor_for(name)=="gnome" else 65
                    code = sp.run(command, env=env, cwd=app, timeout=timeout, stdout=output, stderr=sp.STDOUT).returncode
                except sp.TimeoutExpired:
                    code = f"timeout after {timeout}s"
            log = (out/"seat.log").read_text(errors="replace")
            if compositor_for(name)=="gnome" and (out/"gnome.log").is_file():
                import wayland_gnome_input as gnome
                gnome.report(out,name)
            if trace_weston(name):
                if (out/"gtk.log").exists():
                    log += (out/"gtk.log").read_text(errors="replace")
                if (out/"timeline.log").exists():
                    timeline = (out/"timeline.log").read_text(encoding="utf-8").splitlines()
                    for i in range(0,len(timeline),10):
                        print(f"::notice title=wayland {name} timeline {i//10+1}::" + " / ".join(timeline[i:i+10]))
            print(log,end="")
            if code:
                if name in THROUGH_SCENARIOS:
                    for part in ("seat",compositor_for(name),"flypin","gtk"):
                        path = out/(part+".log")
                        if path.exists():
                            lines = [s for s in path.read_text(errors="replace").splitlines()
                                     if "still attached" not in s and "::notice" not in s]
                            detail = " / ".join(lines[-12:])[-900:]
                            print(f"::notice title=wayland {name} {part}::{detail}")
                if "::error title=wayland " not in log:
                    details = " / ".join(s for s in log.splitlines() if "still attached" not in s)[-820:]
                    print(f"::error title=wayland {name} seat::exit={code} {details}")
                failed.append(name)
    if failed:
        raise SystemExit("Failed Wayland cases: " + " ".join(failed))


def supervise_weston(name, out, host, win, compositor):
    # GTK may terminate its process directly on a display error. Keep the
    # compositor, GTK driver and resident FlyPin as siblings so that the
    # driver exiting cannot tear down Xvfb before its peers are observed.
    import signal
    assert trace_weston(name) and "DISPLAY" not in os.environ
    ready,pid = Path.home()/"gtk-ready",Path.home()/"flypin-pid"
    version = sp.check_output(["weston","--version"],text=True,timeout=3).strip()
    record(out,f"{version} pid={compositor.pid} ready")
    command = [sys.executable,"-Bu",Path(__file__).resolve(),"--weston-client",name,out,win]
    with (out/"gtk.log").open("wb") as output:
        client = sp.Popen(command,env=dict(host,WAYLAND_DISPLAY="flypin-test"),stdout=output,stderr=sp.STDOUT)
    children = {"weston":compositor,"gtk":client}
    deadline = time.monotonic()+43
    previous = None
    finishing = None
    try:
        while True:
            if ready.exists() and "flypin" not in children and client.poll() is None:
                with (out/"flypin.log").open("wb") as output:
                    flypin = sp.Popen(["./FlyPin.Save"],stdout=output,stderr=sp.STDOUT)
                children["flypin"] = flypin
                ready.write_text(str(flypin.pid),encoding="ascii")
                ready.replace(pid)
            state = {key:process.poll() for key,process in children.items()}
            if state != previous:
                def status(code):
                    if code is None:
                        return "running"
                    return str(code) if code>=0 else f"{code}({signal.Signals(-code).name})"
                record(out," ".join(f"{key}[{children[key].pid}]={status(code)}" for key,code in state.items()))
                previous = state
            if finishing is None and any(code is not None for code in state.values()):
                finishing = time.monotonic()+.8
            if finishing is not None and time.monotonic()>=finishing:
                break
            if time.monotonic()>=deadline:
                raise TimeoutError(("Weston clients",state))
            time.sleep(.01)
        assert state=={"weston":None,"gtk":0,"flypin":None}, ("before cleanup",state)
    finally:
        record(out,"observation ended, supervisor cleanup begins")
        for key in ("gtk","flypin"):
            child = children.get(key)
            if child is not None and child.poll() is None:
                child.terminate()
                child.wait(timeout=4)


def assert_private_host(name):
    assert name in SCENARIOS and Path.cwd() == Path.home()/"FlyPin"
    assert Path.home().name.startswith("flypin-weston-") and Path.home().parent == Path(os.environ["RUNNER_TEMP"])
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")


def seat(name, out):
    assert_private_host(name)
    host = dict(os.environ)
    socket = "flypin-test"
    backend = compositor_for(name)
    if backend=="gnome":
        import wayland_gnome_input as gnome
        if name in GRANT_SCENARIOS:
            host.pop("WAYLAND_DISPLAY")
            os.environ.pop("WAYLAND_DISPLAY")
        env = gnome.profile(host,out,resident=name in RESIDENT_SCENARIOS)
        command = ["gnome-shell","--headless","--virtual-monitor=1600x1000@60"]
        if (name=="record-gnome-ink" and os.getenv("FLYPIN_GNOME_INK_SECONDARY")=="1" or
            name=="focus-fullscreen" and os.getenv("FLYPIN_SNAP_DUAL")=="1"):
            command.append("--virtual-monitor=1280x720@60")
        options = sp.check_output(["gnome-shell","--help-all"],env=env,text=True,timeout=4)
        command.extend(flag for flag in ("--wayland","--no-x11") if flag in options)
        command.append("--wayland-display="+socket)
    elif backend=="mutter":
        command = ["mutter","--nested","--wayland","--no-x11","--sm-disable","--wayland-display="+socket]
        # Standalone Mutter on an Xvfb output, without GNOME Shell or Xwayland.
        env = dict(host,MUTTER_DEBUG_DUMMY_MODE_SPECS="1600x1000",GSETTINGS_BACKEND="memory")
    else:
        renderer = ["--renderer=pixman"] if name in THROUGH_SCENARIOS else []
        x11 = "x11" if trace_weston(name) else "x11-backend.so"
        command = ["weston","--backend="+x11,*renderer,"--width=1600","--height=1000",
                   "--socket="+socket,"--idle-time=0","--no-config"]
        env = host
    with (out/(backend+".log")).open("wb") as log:
        compositor = sp.Popen(command,env=env,stdout=log,stderr=sp.STDOUT)
    try:
        for _ in range(250 if backend=="gnome" else 85):
            assert compositor.poll() is None, (backend,"stopped",compositor.returncode)
            if backend=="gnome":
                if (Path.home()/socket).is_socket() and (out/"shell-ready").is_file():
                    os.environ.pop("DISPLAY")
                    os.environ["WAYLAND_DISPLAY"] = socket
                    if name in GRANT_SCENARIOS:
                        sp.run(["dbus-update-activation-environment","XDG_CURRENT_DESKTOP",
                                "WAYLAND_DISPLAY","DISPLAY=","GDK_BACKEND","GTK_A11Y"],check=True)
                    exercise(name,out,{},None)
                    return
                time.sleep(.1)
                continue
            tree = sp.check_output(["xwininfo","-root","-tree"],timeout=3,text=True)
            win = re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
            if win and (Path.home()/socket).is_socket():
                break
            time.sleep(.1)
        else:
            if backend=="gnome":
                raise RuntimeError("Missing headless GNOME ready signal or socket")
            raise RuntimeError(("Missing compositor X11 window or socket",backend,tree[-400:]))
        (out/"host.txt").write_text(tree,encoding="utf-8")
        time.sleep(.5)
        os.environ.pop("DISPLAY")
        os.environ["WAYLAND_DISPLAY"] = socket
        if trace_weston(name):
            supervise_weston(name,out,host,win[0],compositor)
        else:
            exercise(name, out, host, win[0])
    finally:
        if compositor.poll() is None:
            compositor.terminate()
            compositor.wait(timeout=6)


def move_on_xvfb(host, x, y):
    # Nested Mutter listens for XI2 motion, which XWarpPointer may not deliver.
    import ctypes as ct
    assert host["DISPLAY"].startswith(":") and "xvfb-run." in host["XAUTHORITY"]
    xlib, xtest = ct.CDLL("libX11.so.6"),ct.CDLL("libXtst.so.6")
    xlib.XOpenDisplay.argtypes = [ct.c_char_p]
    xlib.XOpenDisplay.restype = ct.c_void_p
    xlib.XSync.argtypes = [ct.c_void_p,ct.c_int]
    xlib.XCloseDisplay.argtypes = [ct.c_void_p]
    xtest.XTestFakeMotionEvent.argtypes = [ct.c_void_p,ct.c_int,ct.c_int,ct.c_int,ct.c_ulong]
    display = xlib.XOpenDisplay(host["DISPLAY"].encode())
    assert display, "private Xvfb unavailable"
    try:
        assert xtest.XTestFakeMotionEvent(display,0,x,y,0)
        xlib.XSync(display,0)
    finally:
        xlib.XCloseDisplay(display)


def set_uri_clipboard(files):
    # GTK3's gtk_clipboard_set_with_data is not introspectable in PyGObject.
    # Use that GTK API directly so the source offers a real text/uri-list,
    # without also offering the paths as plain text.
    import ctypes as ct

    class Entry(ct.Structure):
        _fields_ = [("target",ct.c_char_p), ("flags",ct.c_uint), ("info",ct.c_uint)]

    pointer = ct.c_void_p
    supply_type = ct.CFUNCTYPE(None,pointer,pointer,ct.c_uint,pointer)
    clear_type = ct.CFUNCTYPE(None,pointer,pointer)
    gtk = ct.CDLL("libgtk-3.so.0")
    gtk.gdk_atom_intern.argtypes = [ct.c_char_p,ct.c_int]
    gtk.gdk_atom_intern.restype = pointer
    gtk.gtk_clipboard_get.argtypes = [pointer]
    gtk.gtk_clipboard_get.restype = pointer
    gtk.gtk_clipboard_set_with_data.argtypes = [pointer,ct.POINTER(Entry),ct.c_uint,supply_type,clear_type,pointer]
    gtk.gtk_clipboard_set_with_data.restype = ct.c_int
    gtk.gtk_selection_data_set_uris.argtypes = [pointer,ct.POINTER(ct.c_char_p)]
    gtk.gtk_selection_data_set_uris.restype = ct.c_int
    uris = (ct.c_char_p*(len(files)+1))(*(p.as_uri().encode() for p in files),None)
    responses = []

    @supply_type
    def supply(clipboard, selection, info, data):
        responses.append(gtk.gtk_selection_data_set_uris(selection,uris))

    @clear_type
    def cleared(clipboard,data):
        pass

    target = Entry(b"text/uri-list",0,0)
    clipboard = gtk.gtk_clipboard_get(gtk.gdk_atom_intern(b"CLIPBOARD",0))
    assert clipboard and gtk.gtk_clipboard_set_with_data(clipboard,ct.byref(target),1,supply,cleared,None)
    # GTK may call these functions until the selection changes or the client exits.
    return supply,cleared,responses


def release_profile(name):
    # Use the historical layouts from RegionUpgradeCase, including the
    # original eleven-item candidate and 1.0.1's customized text toolbar.
    import json
    data = Path("env/data")
    assert not data.exists()
    if name=="release-fresh":
        return {}
    data.mkdir(parents=True)
    if name=="release-legacy":
        path = data/"settings.xml"
        raw = (b"<Preferences><CaptureKey>F1</CaptureKey><CaptureTextButtons>true</CaptureTextButtons>"
               b"<CaptureToolbarLayout>actionPin,ink-arrow,actionAsk:menu</CaptureToolbarLayout></Preferences>")
    else:
        path = data/"region-toolbar.json"
        actions = ("Copy","Pin","Ocr","Translate","Ask","Annotate","QuickSave","Edit",
                   "Scroll","ScrollHorizontal","Record")
        raw = json.dumps({"TextButtons":False,"Items":[
            {"Action":action,"Place":"More" if action in actions[-3:] else "Bar"} for action in actions
        ]},separators=(",",":")).encode()
    path.write_bytes(raw)
    return {path:raw}


def bind_focus_portal(bus, root, origin, startup):
    # The fixture can see key events in its own active GTK window only.
    # FlyPin must request and bind its normal portal session before F1.
    from gi.repository import Gio, GLib, Gdk
    V = GLib.Variant
    iface = "org.freedesktop.portal.GlobalShortcuts"
    node = Gio.DBusNodeInfo.new_for_xml(f"""<node>
      <interface name="{iface}">
        <method name="CreateSession">
          <arg type="a{{sv}}" direction="in"/><arg type="o" direction="out"/>
        </method>
        <method name="BindShortcuts">
          <arg type="o" direction="in"/><arg type="a(sa{{sv}})" direction="in"/>
          <arg type="s" direction="in"/><arg type="a{{sv}}" direction="in"/>
          <arg type="o" direction="out"/>
        </method>
      </interface>
      <interface name="org.freedesktop.portal.Session"><method name="Close"/></interface>
    </node>""")
    client = session = None
    actions = []

    def receive(conn,sender,path,interface,method,args,reply):
        nonlocal client,session
        try:
            if method=="Close":
                assert client==sender and session==path
                actions.append(method)
                reply.return_value(V("()",()))
                return
            prefix = sender[1:].replace(".","_")+"/"
            values = args.unpack()
            options = values[-1]
            request = root+"/request/"+prefix+options["handle_token"]
            if method=="CreateSession":
                assert not actions
                client = sender
                session = root+"/session/"+prefix+options["session_handle_token"]
                conn.register_object(session,node.interfaces[1],receive)
                result = {"session_handle":V("s",session)}
            else:
                handle,offered,_,_ = values
                assert method=="BindShortcuts" and client==sender and session==handle
                capture = dict(offered)["capture"]
                assert capture["preferred_trigger"]=="F1", capture
                result = {"shortcuts":V("a(sa{sv})",[("capture",{
                    "description":V("s",capture["description"]), "trigger_description":V("s","F1")})])}
            actions.append(method)
            reply.return_value(V("(o)",(request,)))
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(0,result)))
        except Exception as error:
            actions.append(repr(error))
            reply.return_dbus_error("org.freedesktop.portal.Error.InvalidArgument",str(error))

    def activate():
        actions.append("F1")
        bus.emit_signal(client,root,iface,"Activated",
                        V("(osta{sv})",(session,"capture",GLib.get_monotonic_time()//1000,{})))

    def release(widget,event):
        if event.keyval==Gdk.KEY_F1 and widget.is_active() and "BindShortcuts" in actions:
            activate()
        return False

    bus.register_object(root,node.interfaces[0],receive)
    if os.getenv("FLYPIN_SNAP_PAGE")=="1":
        # Consume the bound shortcut before WebKit can redispatch it to GTK.
        origin.connect("key-press-event",lambda _,e:e.keyval==Gdk.KEY_F1 and "BindShortcuts" in actions)
    if os.getenv("FLYPIN_SNAP_CHROME")=="1":
        origin.activate_capture=activate
    else:
        origin.connect("key-release-event",release)
    if os.getenv("FLYPIN_MONITOR_REOPEN")=="1":
        def unbind():
            assert session and client and actions==["CreateSession","BindShortcuts","F1"]
            bus.emit_signal(client,root,iface,"ShortcutsChanged",V("(oa(sa{sv}))",(session,[])))
            actions.append("Unbound")
        origin.unbind_capture=unbind
    if startup:
        data = Path("env/data")
        data.mkdir(parents=True,exist_ok=True)
        (data/"wayland-shortcuts-on-start").write_bytes(b"1")
    return actions


def exercise(name, out, host, win):
    import gi
    gi.require_version("Gdk", "3.0")
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gio, Gdk, GLib, Gtk
    from PIL import Image

    traced = trace_weston(name)
    refreshing = name in REFRESH_SCENARIOS
    nested = name in NESTED_SCENARIOS
    question = name in QUESTION_SCENARIOS
    recording = name in RECORD_SCENARIOS
    handoff = name in RESIDENT_SCENARIOS
    headless = compositor_for(name)=="gnome"
    dual_snap=name=="focus-fullscreen" and os.getenv("FLYPIN_SNAP_DUAL")=="1"
    dual_screen=dual_snap or name=="record-gnome-ink" and os.getenv("FLYPIN_GNOME_INK_SECONDARY")=="1"
    if headless:
        import wayland_gnome_input as gnome
        assert win is None and not host

    def mark(message):
        if traced:
            record(out,message)

    def xd(*args):
        if headless:
            return gnome.drive(*args)
        if traced and args[0] in ("mousemove","mousedown","mouseup","key"):
            mark("Xvfb " + " ".join(map(str,args)))
        if compositor_for(name)=="mutter" and args[0]=="mousemove":
            move_on_xvfb(host,args[1],args[2])
            args = args[3:]
            if not args:
                return
        return sp.check_output(["xdotool", *map(str,args)], env=host, text=True, timeout=4).strip()

    if headless:
        x,y = 0,0
    else:
        geo = dict(line.split("=") for line in xd("getwindowgeometry", "--shell", win).splitlines())
        assert (int(geo["WIDTH"]),int(geo["HEIGHT"])) == SIZE, geo
        x, y = int(geo["X"]), int(geo["Y"])
        xd("windowfocus",win)
    xd("mousemove",x+1250,y+855,"click",1)
    assert "DISPLAY" not in os.environ and "Wayland" in Gdk.Display.get_default().__gtype__.name
    reference = Image.new("RGB", SIZE, SOURCE)
    reference.paste("#17c778", (316,218,428,405))
    reference.paste("#f7cb4b", (825,305,988,484))
    if name in ("pin-geometry","pin-nudge-hint"):
        reference.paste((236,48,95),(1212,362,1596,610))
        reference.paste((11,168,222),(1242,379,1284,447))
        reference.paste((224,209,20),(1458,513,1574,562))
    image_file = out/"portal.png"
    if not handoff:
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
    late = []
    preview = []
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
    </interface>
    <interface name="org.freedesktop.portal.Request"><method name="Close"/></interface>
    </node>""")

    def call(dest, path, interface, method, args):
        return bus.call_sync(dest,path,interface,method,args,None,0,4000,None).unpack()

    def receive(conn, sender, obj, interface, method, args, reply):
        nonlocal reference
        if method == "RegisterStatusNotifierItem":
            item, = args.unpack()
            registrations.append((sender,item) if item.startswith("/") else (item,"/StatusNotifierItem"))
            reply.return_value(V("()", ()))
            return
        _, opts = args.unpack()
        requested.append(opts["interactive"])
        if name in FOCUS_SCENARIOS or nested:
            reference = snap("source-"+str(len(requested)))
            if dual_screen: reference=reference.crop((0,0,1600,1000))
            offered = reference
            if name=="refresh-size" and len(requested)>1:
                offered = reference.crop((0,0,1200,750))
            offered.save(image_file)
        request = root+"/request/"+sender[1:].replace(".","_")+"/"+opts["handle_token"]
        status,values = 0,{"uri":V("s",image_file.as_uri())}
        if name=="refresh-access" and len(requested)==2:
            reply.return_dbus_error("org.freedesktop.portal.Error.NotAllowed","Screenshot denied by portal")
            return
        if name=="refresh-late" and len(requested)==2:
            def close(connection,client,path,iface,command,_,ack):
                if client!=sender or path!=request or command!="Close" or late!=["pending"]:
                    late.append("wrong Close")
                    ack.return_dbus_error("org.freedesktop.portal.Error.InvalidArgument","unexpected Close")
                    return
                # The screenshot has just completed when the user cancels.
                # Send it before acknowledging Close while the caller still
                # has its request connection, so this is a genuine race.
                late.append("Close")
                connection.emit_signal(sender,request,iface,"Response",V("(ua{sv})",(0,values)))
                late.append("late success")
                ack.return_value(V("()",()))
            conn.register_object(request,xml.interfaces[2],close)
            late.append("pending")
            reply.return_value(V("(o)", (request,)))
            return
        reply.return_value(V("(o)", (request,)))
        if len(requested)>1:
            if name=="refresh-denied":
                status,values = 1,{}
            if name=="refresh-missing":
                values = {}
        conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",V("(ua{sv})",(status,values)))

    def prop(conn, sender, path, interface, key):
        return {"IsStatusNotifierHostRegistered":V("b",True), "ProtocolVersion":V("i",0),
                "RegisteredStatusNotifierItems":V("as",[s+p for s,p in registrations])}[key]

    # The default handoff path needs a tray host only. Do not claim a
    # desktop portal name, provide screenshots or simulate shortcut grants.
    for service in ((watcher,) if handoff else ("org.freedesktop.portal.Desktop", watcher)):
        assert call(dbus,"/org/freedesktop/DBus",dbus,"RequestName",V("(su)",(service,4))) == (1,)
    if not handoff:
        bus.register_object(root,xml.interfaces[0],receive)
    bus.register_object("/StatusNotifierWatcher",xml.interfaces[1],receive,prop)
    origin = Gtk.Window(title="FlyPin isolated input receiver")
    if handoff:
        origin.set_decorated(False)
        origin.maximize()
    if traced:
        origin.connect("notify::is-active",lambda window,_: mark(f"GTK active={window.is_active()}"))
    origin.set_default_size(1090,700)
    events = []
    origin.connect("key-press-event",lambda _,e: events.append(Gdk.keyval_name(e.keyval)))
    clicks = []
    backdrop = (25,49,80)
    if name in FOCUS_SCENARIOS or nested:
        release_case = name in RELEASE_SCENARIOS
        if release_case:
            historical = release_profile(name)
        actions = [] if nested and name!="nested-away" else bind_focus_portal(bus,root,origin,not release_case)
        if name=="nested-no-pointer":
            data = Path("env/data")
            data.mkdir(parents=True,exist_ok=True)
            (data/"settings.xml").write_text(
                "<Preferences><NestedCaptureCursor>false</NestedCaptureCursor></Preferences>",encoding="utf-8")
        full = name in ("focus-fullscreen","question-fullscreen")
        focus_changes,wheels,released = [],[],[]
        origin.connect("notify::is-active",lambda widget,_: focus_changes.append(widget.is_active()))
        origin.connect("key-release-event",lambda _,e: released.append(Gdk.keyval_name(e.keyval)))
        panel = Gtk.EventBox()
        content = Gtk.Layout() if refreshing else Gtk.Fixed()
        panel.add(content)
        origin.add(panel)
        def paint(widget,color):
            css = Gtk.CssProvider()
            css.load_from_data(("* { background-color: "+color+"; }").encode())
            widget.get_style_context().add_provider(css,Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        paint(panel,"#384a62")
        snap_apps=os.getenv("FLYPIN_SNAP_APPS")=="1"
        snap_page=os.getenv("FLYPIN_SNAP_PAGE")=="1"
        chrome_case=os.getenv("FLYPIN_SNAP_CHROME")=="1"
        if snap_page or chrome_case:
            snap_html="""<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
<style>body{margin:0;background:#e9e9e9}section{position:absolute;left:300px;top:200px;width:400px;height:260px;background:#aacafe}
button{position:absolute;left:80px;top:70px;width:200px;height:80px;background:#185fa3;color:white;
font:18px sans-serif;border:0;border-radius:8px;appearance:none}</style>
<section><button>Save changes</button></section>
<script>
let log=[];
for (const kind of ['keydown','keyup','pointerdown','pointerup','click','blur'])
  addEventListener(kind,e=>{
    if(e.isTrusted && e.key!=='F1') log.push(kind+'-'+(e.key||'mouse'));
    document.title=document.hasFocus()+' '+log.join(',');
  });
document.title='ready';
</script>"""
            if snap_page:
                import gi
                gi.require_version("WebKit2","4.1")
                from gi.repository import WebKit2
                web=WebKit2.WebView.new_with_context(WebKit2.WebContext.new_ephemeral())
                web.set_size_request(1600,1000)
                web.load_html(snap_html,None)
                content.put(web,0,0)
        elif snap_apps:
            import gi
            gi.require_version("WebKit2","4.1")
            from gi.repository import WebKit2
            web=WebKit2.WebView.new_with_context(WebKit2.WebContext.new_ephemeral())
            web.set_size_request(460,280)
            web.set_can_focus(False)
            web.load_html("""<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline'">
<style>body{margin:0;background:#e9e9e9}button{position:absolute;left:50px;top:64px;width:156px;height:64px;
background:#185fa3;color:white;border:0;border-radius:0;appearance:none}</style>
<button>Save</button>""",None)
            content.put(web,800,240)
            listing=Gtk.ListBox()
            listing.set_selection_mode(Gtk.SelectionMode.NONE)
            listing.set_size_request(240,180)
            for text,color in (("Monday","#aacafe"),("Tuesday","#5bb88a"),("Wednesday","#eec578")):
                row=Gtk.ListBoxRow()
                row.set_can_focus(False)
                row.set_size_request(240,60)
                style=Gtk.CssProvider()
                style.load_from_data(("row { padding:0; border:0; background:"+color+"; }").encode())
                row.get_style_context().add_provider(style,Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
                row.add(Gtk.Label(label=text))
                listing.add(row)
            content.put(listing,256,200)
        elif refreshing:
            # Two stacked pages in a real GTK viewport. Only a wheel event
            # delivered to this application advances the vertical adjustment.
            panel.set_above_child(True)
            panel.add_events(Gdk.EventMask.BUTTON_PRESS_MASK | Gdk.EventMask.BUTTON_RELEASE_MASK)
            for edge in ("button-press-event","button-release-event"):
                panel.connect(edge,lambda _,e: clicks.append((str(e.type),e.button)))
            content.set_size(1600,2048)
            scroll_y = content.get_vadjustment()
            for yy,color in ((0,"#384a62"),(1024,"#2abd74")):
                page = Gtk.EventBox()
                page.set_size_request(1600,1024)
                paint(page,color)
                content.put(page,0,yy)
        else:
            for xx,yy,color in ((310,205,"#17c778"),(815,290,"#f7cb4b")):
                block = Gtk.EventBox()
                block.set_size_request(185,154)
                paint(block,color)
                if xx==310 and os.getenv("FLYPIN_FOCUS_SNAP")=="1":
                    surface=Gtk.Fixed()
                    button=Gtk.Button()
                    button.set_size_request(115,78)
                    style=Gtk.CssProvider()
                    style.load_from_data(b"button { background: #2272df; border: none; border-radius: 0; box-shadow: none; padding: 0; }")
                    button.get_style_context().add_provider(style,Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
                    surface.put(button,30,30)
                    block.add(surface)
                content.put(block,xx,yy)
        def scroll(_,event):
            before = len(wheels)
            if event.direction==Gdk.ScrollDirection.DOWN:
                wheels.append(-1)
            elif event.direction==Gdk.ScrollDirection.UP:
                wheels.append(1)
            elif event.direction==Gdk.ScrollDirection.SMOOTH:
                smooth,_,dy = event.get_scroll_deltas()
                if smooth and dy:
                    wheels.append(-1 if dy>0 else 1)
            if refreshing and len(wheels)>before:
                scroll_y.set_value(1024 if wheels[-1]<0 else 0)
            return True
        panel.add_events(Gdk.EventMask.SCROLL_MASK | Gdk.EventMask.SMOOTH_SCROLL_MASK)
        panel.connect("scroll-event",scroll)
        if question:
            import wayland_question_input as browser
            origin.remove(panel)
            panel = browser.local_page(origin,full)
        if full:
            origin.set_decorated(False)
            origin.fullscreen()
        else:
            origin.set_titlebar(Gtk.HeaderBar(title="FlyPin GTK document",show_close_button=True))
            origin.maximize()
    if name in THROUGH_SCENARIOS:
        # Every click is sent to the nested compositor, never directly to
        # either client. The receiver reports its own surface coordinates.
        origin.set_decorated(False)
        panel = Gtk.EventBox()
        style = Gtk.CssProvider()
        style.load_from_data(b"* { background-color: #193150; }")
        panel.get_style_context().add_provider(style,Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        panel.add_events(Gdk.EventMask.BUTTON_PRESS_MASK)
        def received(_,e):
            clicks.append((e.button,round(e.x),round(e.y)))
            mark(f"GTK received {clicks[-1]}")
        panel.connect("button-press-event",received)
        origin.add(panel)
        origin.maximize()
    origin.show_all()
    clip = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    clipboard_owner = []
    app = None

    def snap(label=None):
        # Ubuntu builds of PIL need not include the optional XCB extension.
        capture = Path.home()/"weston-frame.png"
        if headless:
            gnome.send("screen")
        else:
            sp.run(["scrot","-o",str(capture)],env=host,timeout=4,check=True)
        with Image.open(capture) as desktop:
            if headless:
                assert desktop.size==((2880,1000) if dual_screen else SIZE),desktop.size
            screen = desktop.crop((x,y,x+(2880 if dual_screen else 1600),y+1000)).convert("RGB")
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

    def picker_events():
        path = Path("wayland-input.txt")
        if not path.is_file():
            return []
        text = path.read_text(encoding="utf-8")
        (out/path.name).write_text(text,encoding="utf-8")
        return text.splitlines()

    def check_nested():
        enabled = name!="nested-no-pointer"
        away = name=="nested-away"
        assert "DISPLAY" not in os.environ and not clip.wait_is_image_available()
        if away:
            wait(lambda:actions==["CreateSession","BindShortcuts"],"private shortcut binding")
            key("F1")
            wait(lambda:requested==[True] and not origin.is_active(),"GTK F1 opened picker")
            settle(.9)
        else:
            open_picker(1)
        drag()
        def button(kind):
            _,_,xx,yy = next(s.split() for s in reversed(picker_events()) if s.startswith("button "+kind+" "))
            return int(xx),int(yy)
        assert f"nested cursor={enabled}" in picker_events(),picker_events()
        ax,ay = button("Arrow")
        xd("mousemove",x+ax,y+ay,"sleep",".15","click",1)
        settle(.25)
        for op in (("mousemove",x+860,y+325),("mousedown",1),("mousemove",x+680,y+325),
                   ("mousemove",x+480,y+325),("mouseup",1)):
            xd(*op)
            settle(.16)
        # Compare three stable positions inside one button. Pixels shared by
        # both off-centre frames but different at the centre isolate Weston's
        # actual pointer without a cursor query, theme guess or global hook.
        cx,cy = button("Save")
        if away:
            xd("mousemove",x+1200,y+700)
            settle(.4)
            outside = snap("unhovered")
        def hover(offset):
            xd("mousemove",x+cx+offset,y+cy+offset)
            settle(.65)
            return snap("hover-"+str(offset))
        left,right,live = hover(-11),hover(11),hover(0)
        def delta(a,b):
            return max(abs(i-j) for i,j in zip(a,b))
        pointer = {}
        for xx in range(cx-25,cx+26):
            for yy in range(cy-25,cy+26):
                p = xx,yy
                base = left.getpixel(p)
                shown = live.getpixel(p)
                if right.getpixel(p)==base and delta(base,shown)>36:
                    pointer[p] = (base,shown)
        assert len(pointer)>20, ("no live cursor at Save",cx,cy,len(pointer))
        def switch():
            xd("keydown","Super_L")
            key("Tab")
            xd("keyup","Super_L")
        if away:
            before_exit = len(picker_events())
            switch()
            wait(lambda:origin.is_active() and "pointer left picker" in picker_events()[before_exit:],
                 "pointer and focus left picker surface")
            # The newly focused GTK surface now draws its own cursor at the
            # old button centre. Move it away before sampling that pixel.
            xd("mousemove",x+1390,y+775)
            settle(.45)
            covered = snap("outside").getpixel((cx,cy))
            assert covered==SOURCE,("GTK did not cover former hover position",covered)
        key("F1")
        wait(lambda:any("第 1 层" in line for line in picker_events()),"F1 created a child layer")
        if away:
            assert origin.is_active() and actions==["CreateSession","BindShortcuts","F1","F1"],actions
            switch()
            wait(lambda:not origin.is_active(),"user returned to child")
        settle(.3)
        key("ctrl+a")
        key("ctrl+c")
        wait(origin.is_active,"GTK restored after nested copy")
        wait(clip.wait_is_image_available,"GTK received nested selection")
        pix = clip.wait_for_image()
        image = Image.open(io.BytesIO(pix.save_to_bufferv("png",[],[])[1])).convert("RGB")
        image.save(out/"nested.png")
        assert image.size==reference.size==SIZE and requested==[True], (image.size,requested,actions)
        if away:
            assert events.count("F1")==2 and "down F1" not in picker_events(), (events,picker_events())
        else:
            assert not actions and picker_events().count("down F1")==1 and "F1" not in events,picker_events()
        inside = ((367,297),(925,442))
        shade = (1180,315)
        samples = [(p,reference.getpixel(p),live.getpixel(p),image.getpixel(p)) for p in (*inside,shade)]
        line = sum(image.getpixel((xx,325))==live.getpixel((xx,325))==(216,74,47) for xx in range(520,820))
        def compare(box):
            a,b = live.crop(box),image.crop(box)
            return sum(delta(p,q)<=4 for p,q in zip(a.getdata(),b.getdata()))/(a.width*a.height)
        toolbar = compare((426,517,765,540))
        tipbox = (cx-40,cy+31,cx+40,cy+48)
        tip = compare(tipbox)
        colors = image.crop(tipbox).getdata()
        light,dark = sum(min(p)>185 for p in colors),sum(max(p)<140 for p in colors)
        matches = [sum(delta(image.getpixel(p),pair[i])<=8 for p,pair in pointer.items()) for i in (0,1)]
        detail = (f"F01-33 {'GTK F1 twice' if away else 'local F1'}, single interactive grant={requested}, GTK {image.size}, "
                  f"arrow={line}/300 toolbar={toolbar:.3f} tip={tip:.3f} light/dark={light}/{dark} "
                  f"Save={cx},{cy} enabled={enabled} cursor absent/present={matches}/{len(pointer)}")
        print(f"nested scene {samples}, {detail}")
        assert [image.getpixel(p) for p in inside]==[reference.getpixel(p) for p in inside]==[
            (23,199,120),(247,203,75)],(detail,samples)
        # GPU compositing and the offscreen premultiplied overlay round the
        # green channel in opposite directions. Check the exact exported RGB.
        assert image.getpixel(shade)==(42,56,74) and reference.getpixel(shade)==SOURCE and delta(
            image.getpixel(shade),live.getpixel(shade))<=1,(detail,samples)
        assert line>=295 and toolbar>.90,detail
        if away:
            clear = sum(delta(image.getpixel(p),outside.getpixel(p))<=8 for p in pointer)
            detail += f" left picker, previous pointer area cleared={clear}/{len(pointer)}"
            assert clear>=.90*len(pointer),detail
        else:
            assert tip>.85 and light>250 and dark>15,detail
            assert matches[int(enabled)]>=.90*len(pointer),detail
        return detail

    def check_refresh(observed,wheel,source_ready):
        def button(kind):
            _,_,xx,yy = next(item.split() for item in reversed(observed()) if item.startswith("button "+kind+" "))
            return x+int(xx),y+int(yy)
        def sample(frame):
            return frame.getpixel((325,230)),frame.getpixel((670,325))
        assert "button Refresh " in " ".join(observed()), observed()
        xd("mousemove",*button("Arrow"),"sleep",".15","click",1)
        settle(.25)
        for op in (("mousemove",x+860,y+325),("mousedown",1),("mousemove",x+680,y+325),
                   ("mousemove",x+480,y+325),("mouseup",1),("mousemove",x+1200,y+700)):
            xd(*op)
            settle(.14)
        previous = snap("annotated")
        old,ink = sample(previous)
        new = (42,189,116)
        assert old==SOURCE and ink!=old and ink!=new, ("expected an arrow",old,ink,observed())
        line = [(i,325) for i in range(520,820) if previous.getpixel((i,325))==ink]
        assert len(line)>250, len(line)
        phases = {"refresh-source":("cancel","commit"),"refresh-button":("cancel","button")}.get(name,(name,))
        for phase in phases:
            prior = len(observed())
            if phase=="button":
                xd("mousemove",*button("Refresh"),"sleep",".18","mousedown",1)
            else:
                scroll_y.set_value(0)
                wheels.clear()
                settle(.22)
                xd("keydown","F5")
            wait(lambda:"opacity 0" in observed()[prior:],"transparent preview")
            settle(.3)
            if phase!="button":
                wheel()
            live = snap(phase+"-live")
            routed = [item for item in observed()[prior:] if item.startswith(("opacity","wheel","inactive","surface","state"))]
            preview.append(f"{phase} GTK wheel={wheels} scroll={scroll_y.get_value()} "
                           f"RGB={sample(live)} picker={routed} outside={live.getpixel((1250,750))}")
            print(preview[-1])
            assert wheels==[-1] and int(scroll_y.get_value())==1024, ("GTK wheel",wheels,scroll_y.get_value(),routed)
            assert sample(live)==(new,new) and requested==[True], ("live view",sample(live),requested)
            if phase=="refresh-focus":
                for action in ("mousedown","mouseup"):
                    xd(action,1)
                    settle(.18)
                    frame = snap("focus-"+action)
                    preview.append(f"{action} active={origin.is_active()} changes={focus_changes} "
                                   f"clicks={len(clicks)} RGB={sample(frame)}")
                    print(preview[-1])
                wait(lambda:origin.is_active() and "opacity 1" in observed()[prior:],"cancel on lost focus")
                xd("keyup","F5")
                settle(.65)
                assert requested==[True] and "inactive" in observed()[prior:] and "closed" not in observed()
                assert origin.is_active() and focus_changes==[False,True] and len(clicks)==2, (focus_changes,clicks)
                assert sample(snap("focus-gtk"))==(new,new), "inactive picker covered GTK source"
                # Explicitly return through Weston's own task switcher. The
                # application must not activate itself to regain fullscreen.
                xd("keydown","Super_L")
                key("Tab")
                xd("keyup","Super_L")
                wait(lambda:not origin.is_active() and "active" in observed()[prior:],"user returns to picker")
                settle(.5)
                resumed = snap("focus-resumed")
                assert sample(resumed)==(old,ink) and all(resumed.getpixel(p)==ink for p in line), (
                    "selection or ink changed after focus loss",sample(resumed))
                assert requested==[True] and "closed" not in observed()
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                return (f"F01-18 real GTK scroll y={scroll_y.get_value()}, focus={focus_changes}, "
                        f"clicks={len(clicks)}, user switched back to original RGB={old} "
                        f"arrow={ink} unchanged points={len(line)} requests={requested}")
            if phase=="cancel":
                key("Escape")
                settle(.25)
            if phase=="button":
                xd("mouseup",1)
            else:
                xd("keyup","F5")
            if phase=="refresh-late":
                wait(lambda:late==["pending"],"second interactive request is pending")
                settle(.25)
                assert requested==[True,True] and "opacity 1" not in observed()[prior:], (requested,late)
                key("Escape")
                wait(lambda:len(late)>=3,"cancelled portal request closed by FlyPin")
                assert late==["pending","Close","late success"], late
                print(f"F5 released, Esc while awaiting grant, {late}")
            wait(lambda:"opacity 1" in observed()[prior:],"picker restored after "+phase)
            settle(.5)
            if phase=="refresh-access":
                assert "warning 刷新失败，保留原画面。系统拒绝了截图请求，请检查桌面截图权限。" in observed()[prior:], observed()
            frozen = snap(phase+"-frozen")
            assert requested==([True] if phase=="cancel" else [True,True]), (phase,requested)
            assert not clicks, ("stray GTK mouse button",clicks)
            assert not origin.is_active() and "closed" not in observed() and "inactive" not in observed(), observed()
            accepted = phase in ("commit","button")
            expected = new if accepted else old
            assert sample(frozen)==(expected,ink) and all(frozen.getpixel(p)==ink for p in line), (
                phase,"background/arrow changed",sample(frozen),expected,ink)
            assert sum(min(p)>185 for p in frozen.crop((426,517,1082,540)).getdata())>5000
            if phase!="cancel":
                assert sample(reference)==(new,new), ("portal captured stale frame",sample(reference))
            print(f"{phase} GTK wheel={wheels} y={scroll_y.get_value()} "
                  f"live={new} frozen={expected} arrow={ink} unchanged points={len(line)} requests={len(requested)}")
        assert events==released==["F1"] and not clicks, ("GTK before copy",events,released,clicks)
        assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
        key("ctrl+c")
        wait(source_ready,"original GTK window restored")
        wait(clip.wait_is_image_available,"selected image clipboard")
        pixels = clip.wait_for_image()
        result = Image.open(io.BytesIO(pixels.save_to_bufferv("png",[],[])[1])).convert("RGB")
        result.save(out/"confirmed.png")
        assert result.size==(840,330) and result.getpixel((75,60))==expected, (result.size,expected)
        assert all(result.getpixel((i-250,j-170))==ink for i,j in line), "arrow missing from output"
        settle(.3)
        assert events==released==["F1"] and not clicks, ("GTK after copy",events,released,clicks)
        return (f"F01-18 {name} {phases} GTK wheel={wheels} y={scroll_y.get_value()} live={new} "
                f"frozen and Ctrl+C {result.size} RGB={expected} arrow={ink} unchanged points={len(line)} "
                f"requests={requested} late={late} GTK keys={events}/{released} clicks={clicks} focus={focus_changes}")

    chrome=None
    def check_focus():
        nonlocal chrome
        only = os.getenv("FLYPIN_FOCUS_ONLY","both")
        assert only in ("both","finish")
        commands = ("Escape",) if release_case else ("Return",) if only=="finish" else ("Escape","Return")
        def geometry():
            state = origin.get_window().get_state()
            return (bool(state & Gdk.WindowState.FULLSCREEN),bool(state & Gdk.WindowState.MAXIMIZED),
                    panel.get_allocated_width(),panel.get_allocated_height())
        states=out/"shell-state.txt"
        def shell():
            return states.read_text().splitlines() if states.is_file() else []
        def source_ready():
            if chrome is not None:
                rows=shell()
                return rows and rows[-1].startswith(f"focus=page page=full pid={chrome.pid} doc=FlyPinPage-")
            fullscreen,maximized,width,height = geometry()
            return origin.is_active() and width==1600 and (
                fullscreen and height==1000 if full else not fullscreen and maximized and 850<height<1000)
        def wheel():
            xd("mousemove",x+635,y+300)
            settle(.18)
            xd("mousedown",5,"sleep",".11","mouseup",5)
            settle(.25)
        def outputs():
            roots = [Path("env/data"),*(Path.home()/p for p in ("Desktop","Pictures","Downloads","Export"))]
            return {path:path.read_bytes() for folder in roots for path in folder.rglob("*") if path.is_file()}
        if release_case:
            assert not actions
            data, = call(uid,path,"org.freedesktop.DBus.Properties","GetAll",V("(s)",(sni,)))
            menu,iface = data["Menu"],"com.canonical.dbusmenu"
            _,layout = call(uid,menu,iface,"GetLayout",V("(iias)",(0,-1,["label","enabled"])))
            retry, = [item for item,p,_ in layout[2]
                      if p.get("label","").startswith("重新注册快捷键") and p.get("enabled",True)]
            call(uid,menu,iface,"Event",V("(isvu)",(retry,"clicked",V("s",""),0)))
        wait(lambda:len(actions)>=2,"private GlobalShortcuts session")
        assert actions==["CreateSession","BindShortcuts"], actions
        wait(source_ready,"GTK fullscreen/maximized client geometry")
        print(f"{name} GTK geometry={geometry()} private F1 and Screenshot portals")
        if release_case:
            settle(.7)
            baseline = outputs()
            assert all(baseline.get(p)==raw for p,raw in historical.items()), "startup changed profile"
            assert not (Path("env/data")/"region-release-toolbar").exists()
        elif chrome_case:
            assert headless and full and not snap_page and "DISPLAY" not in os.environ
            binary=shutil.which("google-chrome")
            assert binary,"Chrome unavailable on runner"
            print(sp.check_output([binary,"--version"],text=True))
            path_doc=Path.home()/"snap.html"
            path_doc.write_text(snap_html.replace("document.title=", "document.title='FlyPinPage-'+")
                                .replace("+' '+log", "+'_'+log").replace(" && e.key!=='F1'", ""))
            with (out/"chrome.log").open("wb") as log:
                chrome=sp.Popen([binary,"--ozone-platform=wayland","--no-first-run","--no-default-browser-check",
                    "--disable-background-networking","--disable-sync","--disable-extensions","--disable-component-update",
                    "--user-data-dir="+str(Path.home()/"chrome-test"),"--force-device-scale-factor=1",
                    "--kiosk",path_doc.as_uri()],stdout=log,stderr=sp.STDOUT)
            wait(source_ready,"standalone Chrome fullscreen",15)
            settle(.7)
            def doc_title():
                return shell()[-1].split("doc=FlyPinPage-")[-1].split(" ")[0]
            key("z")
            before="true_keydown-z,keyup-z"
            wait(lambda:doc_title()==before,"Chrome trusted input")
            first=len(shell())-1
        elif snap_page:
            wait(lambda:web.get_title()=="ready" and not web.is_loading(),"WebKit page loaded")
            web.grab_focus()
            key("z")
            before="true keydown-z,keyup-z"
            wait(lambda:web.get_title()==before,"trusted keyboard input to page")
        elif refreshing:
            wheel()
            control = snap("gtk-scroll-control")
            print(f"control GTK wheel={wheels} Y={scroll_y.get_value()} "
                  f"range={scroll_y.get_upper()} page={scroll_y.get_page_size()} RGB={control.getpixel((325,230))}")
            assert wheels==[-1] and scroll_y.get_value()==1024 and control.getpixel((325,230))==(42,189,116)
            scroll_y.set_value(0)
            settle(.35)
        else:
            wheel()
            key("F6")
            assert events==released==["F6"], ("GTK input control",events,released)
        route = [("before",list(wheels))]
        expected = [("before",[-1])]
        copied = False
        assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
        if snap_apps:
            wait(lambda:not web.is_loading(),"local WebKit button ready")
            commands=("list","browser")
        for step,command in enumerate(commands,1):
            wait(source_ready,"source active before F1")
            xd("mousemove",x+1380,y+830)
            settle(.25)
            events.clear()
            released.clear()
            wheels.clear()
            focus_changes.clear()
            start = len(picker_events())
            def observed():
                return picker_events()[start:]
            key("F1")
            if chrome_case:
                hits=out/"owner-hits"
                wait(lambda:hits.exists() and hits.read_text()=="1","Shell captured F1")
                # Shell reserves the press only. Observe Chrome's release before
                # activating the private portal so it cannot mask picker leakage.
                before+=",keyup-F1"
                wait(lambda:source_ready() and doc_title()==before,"Chrome saw only Shell F1 release")
                origin.activate_capture()
            wait(lambda:len(requested)==step and any(line.startswith("open ") for line in observed()),
                 "source F1 -> private shortcuts portal -> screenshot -> native picker",14)
            settle(.9)
            assert requested==[True]*step and actions==["CreateSession","BindShortcuts"]+["F1"]*step, actions
            assert events==released==([] if chrome_case else ["F1"]) and not wheels, (events,released,wheels)
            assert any(line.startswith("open Avalonia.Wayland ") for line in observed()), observed()
            passive = "open Avalonia.Wayland passive=True" in observed()
            assert (source_ready() if chrome_case else origin.is_active())==passive, (observed(),focus_changes)
            if dual_snap:
                # Even an exact primary-sized portal frame cannot establish a
                # single fullscreen target when another output is present.
                assert headless and not passive and not origin.is_active(),observed()
                assert reference.size==SIZE and reference.getpixel((375,250))==(34,114,223)
                xd("mousemove",388,266)
                settle(.35)
                key("F2")
                wait(lambda:"up F2" in observed(),"dual-screen F2")
                settle(.3)
                shot=snap("dual-outer")
                assert shot.size==(2880,1000) and shot.getpixel((325,335))==reference.getpixel((325,335))
                assert shot.getpixel((915,385))!=reference.getpixel((915,385))
                xd("click",1)
                wait(lambda:"toolbar 310,205,185,154" in observed(),"two outputs retain visual panel")
                key("Escape")
                wait(lambda:"closed" in observed(),"cancel dual monitor capture")
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                return "F01-06 GNOME 1600x1000 + 1280x720 primary frame, F2 selects 185x154 panel, never whole desktop"
            if os.getenv("FLYPIN_CHECK_PASSIVE")=="1":
                assert passive==full and (not full or focus_changes==[]), (observed(),focus_changes)
            if snap_page or chrome_case:
                page_title=doc_title if chrome_case else web.get_title
                assert passive and full and headless
                assert reference.getpixel((410,300))==(24,95,163)
                assert reference.getpixel((345,370))==(170,202,254)
                def check_page(label,outer):
                    shot=snap(label)
                    for point,lit in [((410,300),True),((550,330),True),((345,370),outer),((640,235),outer),((740,375),outer),((1300,750),outer)]:
                        assert (shot.getpixel(point)==reference.getpixel(point))==lit,(label,point,observed())
                    assert page_title()==before and not focus_changes,(page_title(),focus_changes)
                if chrome_case:
                    # With only one distant edge, a click beside the panel must
                    # neither stick to the last control nor reach the source.
                    xd("mousemove",480,310)
                    settle(.35)
                    check_page("center-before-blank",False)
                    xd("mousemove",220,310,"sleep",.35,"click",1)
                    settle(.35)
                    blank=snap("blank-beside-panel")
                    assert blank.getpixel((410,300))!=reference.getpixel((410,300))
                    assert not any(v.startswith("toolbar ") or v=="closed" for v in observed()),observed()
                    assert page_title()==before
                # The Chrome glyph baseline at x=434 also mimics a long border.
                for px in ((400,480,434) if chrome_case else (400,480)):
                    xd("mousemove",px,310)
                    settle(.35)
                    check_page("button-"+str(px),False)
                for n in (1,2):
                    xd("keydown","F2")
                    wait(lambda:observed().count("down F2")==n,"picker F2 down")
                    xd("keyup","F2")
                    wait(lambda:observed().count("up F2")==n,"picker F2 up")
                    settle(.35)
                    check_page("page-mode-"+str(n),n==1)
                xd("click",1)
                wait(lambda:"toolbar 380,270,200,80" in observed(),"button selection at text")
                snap("page-selection")
                key("Escape")
                wait(lambda:"closed" in observed() and source_ready(),"cancel back to page")
                key("F2")
                wait(lambda:page_title()==before+",keydown-F2,keyup-F2","page receives F2 again")
                if chrome_case:
                    rows=shell()[first:]
                    assert all(row.startswith(f"focus=page page=full pid={chrome.pid} ") for row in rows),rows
                    assert any("appId=true" in row and " selector" in row for row in rows),rows
                    assert hits.read_text()=="1" and " selector" not in rows[-1],rows
                assert observed().count("down F2")==observed().count("up F2")==2 and not focus_changes
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                engine="standalone Chrome" if chrome_case else "WebKit"
                return f"F01-06 GNOME focused {engine} page, rounded button 200x80, F2 to full window beyond 400x260 panel and back, text click, Escape, trusted F2 returned"
            if snap_apps:
                assert passive and full and headless
                assert reference.getpixel((875,330))==(24,95,163)
                assert reference.getpixel((285,290))==(91,184,138)
                if step==1:
                    xd("mousemove",1390,800,"sleep",.18,"click",1)
                    settle(.35)
                    assert not any(v.startswith("toolbar") or v=="closed" for v in observed()),observed()
                xx,yy,box=((285,290,"256,260,240,60") if step==1 else (875,330,"850,304,156,64"))
                xd("mousemove",xx,yy,"sleep",.25,"click",1)
                wait(lambda:any(v.startswith("toolbar ") for v in observed()),"click "+command)
                assert "toolbar "+box in observed(),(command,box,observed())
                snap("selected-"+command)
                key("Escape")
                wait(lambda:"closed" in observed() and source_ready(),"cancel "+command)
                settle(.25)
                assert events==released==["F1"] and not focus_changes,(events,released,focus_changes)
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                if step==2:
                    return "F01-06 GNOME private portal, blank ignored, GTK row 240x60 and local WebKit button 156x64 exactly selected, Esc returned"
                continue
            if os.getenv("FLYPIN_FOCUS_SNAP")=="1":
                assert passive and full and headless
                assert reference.getpixel((375,250))==(34,114,223)
                assert reference.getpixel((325,335))==(23,199,120)
                # Traverse button, blank space and a second GTK block rapidly.
                # The authorized frame supplies pixels, not native window IDs.
                for xx,yy in ((378,260),(670,284),(907,380),(720,383),(388,266)):
                    xd("mousemove",xx,yy)
                settle(.35)
                def verify_box(label,outer):
                    shot=snap(label)
                    assert shot.getpixel((375,250))==reference.getpixel((375,250)),label
                    assert (shot.getpixel((325,335))==reference.getpixel((325,335)))==outer,label
                    for pt in ((915,385),(1300,750)):
                        assert (shot.getpixel(pt)==reference.getpixel(pt))==outer,label
                if os.getenv("FLYPIN_FROZEN_SOURCE")=="1":
                    # Deliberately stop servicing this GTK/portal main loop.
                    # Input and screenshots are processed by the separate Shell
                    # process. FlyPin must operate on its already granted frame.
                    heartbeats=[]
                    timer=GLib.timeout_add(30,lambda: heartbeats.append(time.monotonic()) or True)
                    try:
                        wait(lambda:len(heartbeats)>=2,"GTK timer before stall")
                        tick=len(heartbeats)
                        for xx,yy in ((880,352),(535,284),(378,260),(907,382),(381,260)):
                            xd("mousemove",xx,yy)
                        time.sleep(.22)
                        verify_box("blocked-inner",False)
                        xd("key","--delay",85,"F2")
                        time.sleep(.32)
                        verify_box("blocked-outer",True)
                        time.sleep(.43)
                        verify_box("blocked-late",True)
                        xd("key","--delay",85,"Escape")
                        deadline=time.monotonic()+1.5
                        while "closed" not in observed() and time.monotonic()<deadline:
                            time.sleep(.03)
                        assert "closed" in observed() and len(heartbeats)==tick,observed()
                        assert observed().count("down F2")==observed().count("up F2")==1,observed()
                        wait(lambda:len(heartbeats)>tick and source_ready(),"GTK resumed")
                        assert events==released==["F1"] and not focus_changes,(events,released,focus_changes)
                        assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                        return "F01-38 GNOME frozen GTK: rapid hover, F2 stable after timeout, Esc closed before GTK resumed, no focus change or output"
                    finally:
                        GLib.source_remove(timer)
                verify_box("inner",False)
                if os.getenv("FLYPIN_SNAP_REVOKE")=="1":
                    key("F2")
                    wait(lambda:observed().count("up F2")==1,"whole-window mode")
                    settle(.35)
                    verify_box("before-unfullscreen",True)
                    origin.unfullscreen()
                    wait(lambda:not geometry()[0] and "page=normal" in shell()[-1]
                         and "pickerRole=0" in shell()[-1],"Shell removed fullscreen panel state")
                    settle(.6)
                    xd("mousemove",401,270,"sleep",.35,"click",1)
                    wait(lambda:"toolbar 310,205,185,154" in observed(),"fallback to visual outer panel")
                    snap("revoked-outer")
                    key("Escape")
                    wait(lambda:"closed" in observed(),"cancel after fullscreen exit")
                    assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                    return "F01-06 GNOME fullscreen exit before click: visual panel 310,205,185,154 instead of stale fullscreen"
                if os.getenv("FLYPIN_SNAP_WHOLE")=="1":
                    key("F2")
                    wait(lambda:observed().count("up F2")==1,"F2 released before fullscreen click")
                    settle(.35)
                    verify_box("whole",True)
                    xd("click",1)
                    wait(lambda:"toolbar 0,0,1600,1000" in observed(),"entire source window selected")
                    snap("whole-clicked")
                    key("Escape")
                    wait(lambda:"closed" in observed() and source_ready(),"cancel selected window")
                    assert not focus_changes and events==released==["F1"],observed()
                    assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                    return "F01-06 GNOME single fullscreen source F2 then click: 0,0,1600,1000, Escape without output"
                for i in (1,2):
                    xd("keydown","F2")
                    settle(.65)
                    xd("keyup","F2")
                    wait(lambda:observed().count("up F2")==i,"paired F2 release")
                    assert observed().count("down F2")==i and events==released==["F1"],observed()
                    verify_box("mode-"+str(i),i==1)
                xd("click",1)
                wait(lambda:"toolbar 340,235,115,78" in observed(),"GTK button exact bounds")
                snap("button-clicked")
                key("Escape")
                wait(lambda:"closed" in observed() and source_ready(),"cancel selected button")
                settle(.3)
                key("F2")
                assert events==released==["F1","F2"] and not focus_changes,(events,released,focus_changes)
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                return ("F01-06/38 GNOME 50 fullscreen GTK, private portal pixels, F2 twice paired, "
                        "115x78 button → fullscreen window → button, Escape, focus retained, F2 released")
            if not refreshing:
                assert reference.getpixel((367,297))==(23,199,120) and reference.getpixel((925,442))==(247,203,75), (
                    "missing real GTK source colours",reference.getpixel((367,297)),reference.getpixel((925,442)))
            snap(f"picker-{step}")
            for op in (("mousemove",x+250,y+170),("mousedown",1),("mousemove",x+670,y+330),
                       ("mousemove",x+1090,y+500),("mouseup",1)):
                xd(*op)
                settle(.18)
            wait(lambda:"toolbar 250,170,840,330" in observed(),"840x330 selection and toolbar")
            settle(.38)
            frame = snap(f"drag-{step}")
            lights = sum(min(p)>185 for p in frame.crop((426,517,1082,540)).getdata())
            assert lights>5000 and frame.getpixel((1180,315))!=reference.getpixel((1180,315)), lights
            for point in ((367,297),(640,245),(925,442)):
                assert frame.getpixel(point)==reference.getpixel(point), (point,frame.getpixel(point))
            assert observed().count("press")==observed().count("release")==1, observed()
            if refreshing:
                return check_refresh(observed,wheel,source_ready)
            if release_case:
                legacy = name=="release-legacy"
                profile = (f"profile release=True text={legacy} first={'Pin' if legacy else 'Box'} "
                           f"items=20 ask={not legacy} edit=True save=True")
                assert profile in observed(), (profile,observed())
                settle(.65)
                still = snap("retained")
                bar = (426,517,1082,540)
                assert still.crop(bar).tobytes()==frame.crop(bar).tobytes(), "toolbar disappeared or changed"
                assert focus_changes==[False] and not origin.is_active()
                assert not any(item.startswith(("inactive","closed","other-window")) for item in observed()), observed()
                assert outputs()==baseline, "release wrote a file or changed the profile"
                key("Escape")
                wait(lambda:"closed" in observed() and source_ready(),"release picker returned to GTK")
                settle(.4)
                assert focus_changes==[False,True] and events==released==["F1"], (focus_changes,events,released)
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available()
                assert not any(item.startswith("other-window") for item in observed()), observed()
                assert outputs()==baseline and len(registrations)==1, "cancel changed files or tray ownership"
                return (f"F01-04 {name} private portal F1, 840x330 retained on native picker, {lights} "
                        f"toolbar pixels, {profile}, files and clipboard unchanged, GTK restored")
            wheel()
            key("F6")
            routed = [e for e in observed() if e.startswith("wheel ")]
            route.append((f"picker {step}",routed,list(wheels)))
            assert events==released==(["F1","F6"] if passive else ["F1"]), (events,released)
            assert observed().count("key F6")==int(not passive) and origin.is_active()==passive, observed()
            print(f"::notice title=wayland {name} selection {step}::GTK control F6=1/1 wheel={route[0][1]} "
                  f"840x330 toolbar={lights} "
                  f"passive={passive} GTK active={origin.is_active()} GTK focus changes={focus_changes} "
                  f"picker={routed} GTK wheels={wheels} F6={'source' if passive else 'picker'}")
            physical = "Escape" if command=="Escape" else "Enter"
            xd("keydown",command)
            settle(.35)
            held = observed()
            xd("keyup",command)
            assert "down "+physical in held and "closed" not in held and "inactive" not in held, (
                "picker closed before physical release",held)
            wait(lambda:"closed" in observed() and source_ready(),"picker closed and GTK restored")
            settle(.28)
            assert observed().count("up "+physical)==1, observed()
            assert events==released==(["F1","F6"] if passive else ["F1"]), (events,released)
            if command=="Escape":
                assert not clip.wait_is_image_available() and not clip.wait_is_text_available(), "Esc changed clipboard"
            else:
                # The picker closes before the asynchronous export completes.
                # Keep pumping the independent Wayland selection owner.
                for _ in range(24):
                    if clip.wait_is_image_available():
                        break
                    settle(.2)
                pixels = clip.wait_for_image()
                if pixels:
                    result = Image.open(io.BytesIO(pixels.save_to_bufferv("png",[],[])[1])).convert("RGB")
                    result.save(out/"received.png")
                    assert result.size==(840,330) and result.tobytes()==reference.crop(BOX).tobytes(), result.size
                    copied = True
            events.clear()
            released.clear()
            wheel()
            for item in ("F6","Escape","Return"):
                key(item)
            route.append((f"restored {step}",list(wheels)))
            expected.extend([(f"picker {step}",["wheel -1"],[]),(f"restored {step}",[-1])])
            assert events==released==["F6","Escape","Return"] and source_ready(), (
                events,released,wheels,geometry())
            print(f"::notice title=wayland {name} restored {step}::{command} held until keyup, "
                  f"{'clipboard untouched' if command=='Escape' else '277200 exact RGB pixels' if copied else 'no PNG'} "
                  f"GTK focus changes={focus_changes} wheel={wheels} keys={events} press/release")
            if full and os.getenv("FLYPIN_CHECK_PASSIVE")=="1":
                assert not focus_changes, ("source lost focus",focus_changes)
            snap(f"restored-{step}")
        assert len(registrations)==1 and requested==[True]*len(commands)
        assert route==expected and copied, ("scroll delivery",route,"Enter PNG",copied)
        return f"F01-36 {compositor_for(name)} {name} GTK(full,max,w,h)={geometry()} private F1 {commands}, GTK restored"

    def check_pin():
        import json
        from gi.repository import GdkPixbuf
        kind = name.removeprefix("pin-")
        inputs = Path.home()/"inputs"
        inputs.mkdir()
        png, doc = inputs/"半透明 样图.png", inputs/"说明.txt"
        card = inputs/"样例 目录"
        files = {"file":[png],"multi":[png,doc],"folder":[card]}.get(kind)
        text = {"text":"FlyPin 清单\n第二行","color":"#147FC2"}.get(kind)
        if kind in ("alpha","file","multi"):
            expected = Image.new("RGBA",(130,90),(16,112,192,255))
            expected.putpixel((0,0),(0,0,0,0))
            expected.putpixel((70,55),(128,64,32,128))
            expected.save(png)
        # Give the Wayland selection owner a current keyboard input serial.
        key("F6")
        wait(lambda:events==["F6"],"GTK keyboard before clipboard offer")
        if kind == "alpha":
            clip.set_image(GdkPixbuf.Pixbuf.new_from_file(str(png)))
            assert clip.wait_is_image_available()
        elif files:
            if kind == "multi":
                doc.write_text("FlyPin",encoding="utf-8")
            elif kind == "folder":
                card.mkdir()
            clipboard_owner.append(set_uri_clipboard(files))
            assert list(clip.wait_for_uris() or []) == [p.as_uri() for p in files], "GTK URI offer"
        else:
            clip.set_text(text,-1)
            assert clip.wait_for_text() == text
        settle(.25)
        assert origin.is_active(), "GTK must own keyboard focus when setting clipboard"
        data, = call(uid,path,"org.freedesktop.DBus.Properties","GetAll",V("(s)",(sni,)))
        menu = data["Menu"]
        iface = "com.canonical.dbusmenu"

        def entries():
            _, layout = call(uid,menu,iface,"GetLayout",V("(iias)",(0,-1,["label","toggle-state","visible"])))
            return layout[2]

        command, = [i for i,p,_ in entries() if p.get("label","").startswith("贴出剪贴板内容")]
        store = Path("env/data/auto-pins")
        assert not list(store.glob("*.json")), "unexpected pin before paste"
        call(uid,menu,iface,"Event",V("(isvu)",(command,"clicked",V("s",""),0)))
        wait(lambda:list(store.glob("*.json")),name+" committed session",14)
        settle(.6)
        assert not requested and not origin.is_active()
        snap("pin")
        owner, = list(store.glob("*.json"))
        pin_lists = [children for _,p,children in entries() if p.get("label")=="当前贴图（1）"]
        assert len(pin_lists)==1 and len(pin_lists[0])==1, ("expected a single pin entry",pin_lists)
        _,properties,_ = pin_lists[0][0]
        title = properties.get("label","")
        assert properties.get("visible",True) and properties.get("toggle-state")==1, properties
        if kind in ("alpha","file"):
            assert title == "贴图 1 · 130 × 90", title
            with Image.open(owner.with_suffix(".png")) as stored:
                actual = stored.convert("RGBA")
            assert actual.size==expected.size and actual.tobytes()==expected.tobytes(), (
                actual.size,actual.getpixel((0,0)),actual.getpixel((70,55)))
            actual.save(out/"pin-rgba.png")
        elif files:
            assert title == "文件贴图", title
            paths = json.loads(owner.with_suffix(".files").read_bytes())
            assert paths == list(map(str,files)), paths
        else:
            assert title == ("文字贴图" if kind=="text" else "颜色贴图 · "+text), title
            assert owner.with_suffix(".text").read_text(encoding="utf-8") == text
        if files:
            responses = clipboard_owner[-1][-1]
            assert len(responses)>=2 and all(responses), ("GTK URI transfer",responses)
        return f"F04-29 GTK {kind} → {title}, visible pin, content and session verified"

    def pin_geometry():
        # Do not use the app's Position as an oracle. Wayland compositors
        # can ignore a move but leave the client reporting its target.
        import json
        from PIL import ImageChops
        box=(1212,362,1596,610)
        expected=reference.crop(box)
        directory=Path("env/data/auto-pins")
        assert not list(directory.glob("*.json"))
        open_picker(1)
        xd("mousemove",x+box[0],y+box[1],"sleep",".15","mousedown",1,"sleep",".2",
           "mousemove",x+1370,y+495,"sleep",".15","mousemove",x+box[2],y+box[3],"sleep",".16","mouseup",1)
        settle(.6)
        snap("near-edge")
        before=len(picker_events())
        key("ctrl+t")
        wait(lambda:list(directory.glob("*.json")),"Ctrl+T committed a pin")
        settle(.9)
        opened=[v for v in picker_events()[before:] if v.startswith("other-window ")]
        print(f"::notice title=Wayland pin opened::{opened}")
        assert opened==["other-window PinWindow"] and requested==[True],(opened,requested)
        pin,=directory.glob("*.json")
        def verify_file():
            with Image.open(pin.with_suffix(".png")) as stored:
                assert stored.size==expected.size and stored.convert("RGB").tobytes()==expected.tobytes(),stored.size
        def position(label):
            xd("mousemove",x+9,y+60)
            settle(.4)
            frame=snap(label)
            delta=ImageChops.difference(frame,Image.new("RGB",SIZE,(236,48,95)))
            r,g,b=delta.split()
            rect=ImageChops.lighter(ImageChops.lighter(r,g),b).point(lambda n:255 if n==0 else 0).getbbox()
            assert rect,(label,"missing opaque surface",origin.is_active(),events)
            return rect,frame

        if name=="pin-nudge-hint":
            assert compositor_for(name)=="weston" and not os.getenv("XDG_CURRENT_DESKTOP")
            rect,first=position("before-arrow")
            hidden="pin state active=True visible=True save=False hint=False"
            shown="pin state active=True visible=True save=False hint=True"
            wait(lambda:hidden in picker_events()[before:],"active pin without hint")
            start=len(picker_events())
            key("Left")
            wait(lambda:shown in picker_events()[start:],"visible pin TextBlock after Left",4)
            during=snap("hint")
            wait(lambda:hidden in picker_events()[start:],"pin hint dismissed",6)
            settle(.25)
            after=snap("dismissed")
            lines=picker_events()
            observed=[v for v in lines[start:] if v.startswith("pin ")]
            assert observed==["pin key Left active=True",shown,hidden],observed
            assert [v for v in lines[before:] if v.startswith("other-window ")]==opened
            assert not origin.is_active() and requested==[True]
            baseline=first.crop(rect)
            changed=ImageChops.difference(baseline,during.crop(rect)).getbbox()
            assert changed and changed[2]-changed[0]>50,("missing visible hint",changed)
            assert not ImageChops.difference(baseline,after.crop(rect)).getbbox(),"pin did not restore"
            return f"Weston Left, 无法微调，请拖动贴图 appeared and cleared at {changed}, active pin, no SaveWindow"

        verify_file()

        def pull(px,py,dx,dy,label):
            xd("mousemove",x+px,y+py,"sleep",".25","mousedown",1)
            try:
                settle(.18)
                for i in range(1,5):
                    xd("mousemove",x+px+round(dx*i/4),y+py+round(dy*i/4))
                    settle(.08)
            finally:
                xd("mouseup",1)
            return position(label)[0]

        mismatches=[]
        def measure(label,actual,target):
            print(f"::notice title=Wayland pin {label}::observed={actual} expected={target}")
            if actual!=target:
                mismatches.append(label)
        def offset(rect,dx,dy):
            l,t,r,b=rect
            return l+dx,t+dy,r+dx,b+dy
        first,frame=position("pinned")
        measure("Ctrl+T",first,box)
        assert frame.crop(first).tobytes()==expected.tobytes() and frame.crop(first).size==expected.size,first
        print("::notice title=Wayland pin pixels::all 95232 source, session and displayed pixels match")
        current=first
        for command,dx,dy in [("Left",-1,0),("Up",0,-1),("Right",1,0),("Down",0,1)]:
            key(command)
            actual,_=position(command)
            measure(command,actual,offset(current,dx,dy))
            current=actual
        l,t,r,b=current
        cx,cy=(l+r)//2,(t+b)//2
        dx,dy=(96 if cx<800 else -96),(64 if cy<500 else -64)
        key("l")
        wait(lambda:json.loads(pin.read_bytes())["Locked"],"lock")
        key("Right")
        measure("locked-key",position("locked-key")[0],current)
        measure("locked-move",pull(cx,cy,dx,dy,"locked-move"),current)
        measure("locked-grip",pull(r-3,b-3,-96,-62,"locked-grip"),current)
        key("l")
        wait(lambda:not json.loads(pin.read_bytes())["Locked"],"unlock")
        moved=pull(cx,cy,dx,dy,"unlocked")
        measure("move",moved,offset(current,dx,dy))
        l,t,r,b=moved
        # 75% via the bottom-right corner; return to 100% by the right
        # edge. The unchanged axis must stay centred like Pin.cs 1.0.1.
        resized=pull(r-3,b-3,-96,-62,"corner")
        measure("corner",resized,(l,t,r-96,b-62))
        l,t,r,b=resized
        edge=pull(r-3,(t+b)//2,96,0,"edge")
        measure("edge",edge,(l,t-31,r+96,b+31))
        verify_file()
        assert not mismatches,("physical pin geometry differs",mismatches)
        return "F04-01/07 one private Weston output Ctrl+T, four arrows, lock, drag, corner and edge"

    def check_through():
        import json
        from PIL import ImageChops
        directory = Path("env/data/auto-pins")

        def mask(frame, rgb):
            delta = ImageChops.difference(frame,Image.new("RGB",frame.size,rgb))
            r,g,b = delta.split()
            return ImageChops.lighter(ImageChops.lighter(r,g),b).point(lambda n:255 if n==0 else 0)

        def layout(pin):
            return json.loads(pin.read_bytes())

        def click(point):
            if traced:
                xd("mousemove",x+point[0],y+point[1])
                settle(.18)
                xd("mousedown",1)
                settle(.12)
                xd("mouseup",1)
            else:
                xd("mousemove",x+point[0],y+point[1],"sleep",".18","mousedown",1,"sleep",".12","mouseup",1)
            settle(.35)
            mark(f"click complete, GTK={clicks}")

        def enable(label, color, background):
            mark("opening "+label)
            print("opening",label,flush=True)
            source = Path.home()/(label+".png")
            size = (246,152)
            Image.new("RGB",size,color).save(source)
            existing = set(directory.glob("*.json"))
            with sp.Popen(["./FlyPin.Save","--pin-file",source]) as forward:
                try:
                    wait(lambda:forward.poll() is not None,label+" forwarded")
                    assert forward.returncode == 0, (label,forward.returncode)
                finally:
                    if forward.poll() is None:
                        forward.terminate()
            wait(lambda:set(directory.glob("*.json"))-existing,label+" pin created")
            print("session created",label,flush=True)
            pin, = set(directory.glob("*.json"))-existing
            settle(.65)
            # A Wayland client's Position need not be its compositor origin.
            # Locate the entire opaque image on the host before touching it.
            opaque = mask(snap(label+"-opaque"),color)
            bounds = opaque.getbbox()
            if traced:
                # On a cold desktop the auto-pin record precedes the first
                # painted frame and Weston can report focus a frame later.
                for frame in range(12):
                    count = opaque.histogram()[255]
                    if not origin.is_active() and count==size[0]*size[1]:
                        break
                    if frame in (0,5,11):
                        mark(f"{label} awaiting presentation: {count} pixels, GTK active={origin.is_active()}")
                    settle(.2)
                    opaque = mask(snap(label+"-opaque"),color)
                    bounds = opaque.getbbox()
            assert bounds and opaque.histogram()[255]==size[0]*size[1], (label,"missing image",bounds)
            left,top,right,bottom = bounds
            assert (right-left,bottom-top)==size and not origin.is_active(), (label,bounds,events)
            point = (left+size[0]//2,top+size[1]//2)
            assert not layout(pin)["Through"] and layout(pin)["Opacity"]==1
            mark(f"{label} opaque at {bounds}")
            if name=="through-click":
                key("l")
                wait(lambda:layout(pin)["Locked"],label+" lock to prevent drag")
                click(point)
                assert not clicks and not origin.is_active(), ("opaque click leaked",clicks)
                xd("mousemove",x+4,y+8)
            key("p")
            wait(lambda:layout(pin)["Through"],label+" input region emptied")
            mark(f"{label} saved Through=true")
            print("pass-through enabled",label,bounds,flush=True)
            settle(.6)
            through = snap(label+"-passing")
            # Compare to the actual backing pixels, even when two pins overlap.
            samples = [(left+dx,top+dy) for dx in (40,123,206) for dy in (32,76,120)]
            for at in samples:
                expected = tuple((a+b)/2 for a,b in zip(color,background.getpixel(at)))
                actual = through.getpixel(at)
                assert all(abs(a-b)<=3 for a,b in zip(expected,actual)), (label,"50% opacity",at,expected,actual)
            print(f"::notice title=wayland {name} {label}::bounds={bounds} 100% to 50%, centre={through.getpixel(point)}")
            mark(f"{label} confirmed 50%")
            return pin,bounds,point,through

        # Park the host cursor clear of the pins for pixel sampling.
        xd("mousemove",x+4,y+8)
        settle(.2)
        base = snap("receiver")
        panel_box = mask(base,backdrop).getbbox()
        assert panel_box and panel_box[2]-panel_box[0]>=1500 and panel_box[3]-panel_box[1]>=900, panel_box
        first,first_bounds,spot,behind = enable("red",(240,40,60),base)
        if name=="through-click":
            assert base.getpixel(spot)==backdrop, ("outside receiver",spot)
            click(spot)
            wait(lambda:clicks,"independent GTK receives click through visible pin")
            expected = (1,spot[0]-panel_box[0],spot[1]-panel_box[1])
            assert clicks==[expected] and layout(first)["Through"], (spot,clicks,expected)
            snap("gtk-received")
            return f"F04-15 same {compositor_for(name)} point {spot}, opaque blocked, 50% passed once to GTK {clicks}"

        if name=="through-leave":
            bounds,passing,background = first_bounds,behind,base
        else:
            blue = (45,124,245)
            second,bounds,_,passing = enable("blue",blue,behind)
            assert layout(first)["Through"] and len(list(directory.glob("*.json")))==2
            background = behind
        left,top,right,bottom = bounds
        # The compositor may place the non-grabbing popup above or below the
        # image. Isolate its 42x4 handle from any already visible handles.
        green = (56,130,100)
        handles = ImageChops.subtract(mask(passing,green),mask(background,green))
        edge = handles.getbbox()
        print("edge handle",edge,flush=True)
        assert edge, ("no new edge handle",bounds,mask(passing,green).getbbox())
        a,b,c,d = edge
        cx,cy = (a+c)//2,(b+d)//2
        assert 38<=c-a<=43 and 3<=d-b<=5 and left<=cx<right and min(abs(cy-top),abs(cy-bottom))<=30, (edge,bounds)
        if name=="through-edge":
            x1,y1,x2,y2 = first_bounds
            overlap = max(0,min(x2,right)-max(x1,left))*max(0,min(y2,bottom)-max(y1,top))
            print(f"::notice title=wayland edge geometry::first={first_bounds} second={bounds} overlap={overlap}px handle={edge}")

        def expanded_bands(frame):
            # The compositor can grow a top popup down over the image, or
            # move its origin up. Find newly painted rows on the entire host
            # instead of assuming which side of the handle will be clickable.
            r,g,b = ImageChops.difference(frame,passing).split()
            changed = ImageChops.lighter(ImageChops.lighter(r,g),b).point(lambda n:255 if n>8 else 0)
            bands = []
            data = changed.tobytes()
            for row in range(frame.height):
                pixels = data[row*frame.width:(row+1)*frame.width]
                if pixels.count(255)<100:
                    continue  # Ignore the pointer sprite, text and shadows.
                start,end = pixels.index(255),pixels.rindex(255)+1
                if bands and row==bands[-1][3]:
                    prev = bands.pop()
                    start,end = min(start,prev[0]),max(end,prev[2])
                    bands.append((start,prev[1],end,row+1))
                else:
                    bands.append((start,row,end,row+1))
            return bands

        xd("mousemove",x+cx,y+cy)
        settle(.5)
        hover = snap("expanded")
        bands = expanded_bands(hover)
        print(f"::notice title=wayland edge expansion::changed bands={bands[:8]} handle centre={cx,cy} "
              f"above={hover.getpixel((cx-36,cy-12))} below={hover.getpixel((cx-36,cy+12))}")
        active = [band for band in bands if band[0]<cx<band[2] and band[2]-band[0]>120
                  and band[3]-band[1]>=18 and band[1]-34<=cy<=band[3]+34]
        assert active, ("no expanded button at handle",edge,bands[:8])
        u,v,w,z = max(active,key=lambda band:band[3]-band[1])
        # Leave space for the pointer tail on the side nearer the image.
        target = (cx-36,v+(z-v)//4 if z<=top else z-(z-v)//4)
        px,py = target
        assert u<px<w and hover.getpixel(target)!=passing.getpixel(target), ("no new button pixels",target)
        if name=="through-leave":
            # No motion on the expanded part. The old surface must still
            # notice a single jump to the desktop after a stationary hover.
            settle(.65)
            held = snap("held-still")
            assert any(i<px<k and j<=py<l and l-j>=18 for i,j,k,l in expanded_bands(held)), (
                "stationary hover collapsed early",edge,target)
            assert held.getpixel(target)==hover.getpixel(target), ("button changed while idle",target)
            print(f"::notice title=wayland held still::handle={edge} centre={cx,cy} "
                  f"expanded={u,v,w,z} target={target} held past 1.15s")
            xd("mousemove",x+4,y+8)
            for phase,delay in (("jump",.45),("idle",.6)):
                settle(delay)
                folded = snap(phase)
                restored = mask(folded,green).getbbox()
                delta = ImageChops.difference(folded,passing)
                print(f"::notice title=wayland leave {phase}::handle={restored} "
                      f"target={folded.getpixel(target)} expected={passing.getpixel(target)} "
                      f"delta={delta.crop((u,v,w,z)).getbbox()} bands={expanded_bands(folded)[:4]}")
                assert restored==edge and not delta.crop((u,v,w,z)).getbbox(), (
                    "direct leave did not restore strip",edge,restored,target)
                assert not delta.crop(bounds).getbbox(), ("pin changed while leaving",bounds)
            xd("mousemove",x+px,y+py)
            settle(.4)
            assert not expanded_bands(snap("former-button")), "old expanded area reopened on hover"
            assert not clicks and layout(first)["Through"] and len(list(directory.glob("*.json")))==1, clicks
            return f"F04-15 {compositor_for(name)} stationary {cx,cy} -> (4,8), strip restored, old target inactive"
        print(f"::notice title=wayland edge target::point={target} first={x1<=px<x2 and y1<=py<y2} "
              f"second={left<=px<right and top<=py<bottom} RGB={passing.getpixel(target)} to {hover.getpixel(target)}")
        # Moving away must restore the narrow strip. Its former expanded
        # area must not open it again until we actually cross the strip.
        # The newly mapped surface must see a real motion before testing
        # pointer leave. Traverse its expanded portion before leaving it.
        xd("mousemove",x+px,y+py)
        settle(.3)
        entered = expanded_bands(snap("entered"))
        assert any(i<px<k and j<=py<l and l-j>=18 for i,j,k,l in entered), ("unreachable button",target,entered[:8])
        xd("mousemove",x+px,y+py-48)
        settle(.15)
        xd("mousemove",x+4,y+8)
        settle(.45)
        folded = snap("folded")
        assert mask(folded,green).getpixel((cx,cy)) and folded.getpixel(target)==passing.getpixel(target), (
            "handle did not collapse",edge,target,folded.getpixel((cx,cy)),folded.getpixel(target),expanded_bands(folded)[:4])
        xd("mousemove",x+px,y+py)
        settle(.35)
        assert not expanded_bands(snap("over-folded-area")), "Invisible button still intercepts hover"
        xd("mousemove",x+cx,y+cy)
        settle(.45)
        xd("mousemove",x+px,y+py)
        settle(.35)
        stable = expanded_bands(snap("over-button"))
        assert any(i<px<k and j<=py<l and l-j>=18 for i,j,k,l in stable), ("button moved or collapsed",target,stable[:8])
        xd("mousedown",1,"sleep",".12","mouseup",1)
        settle(.35)
        print("clicked edge",clicks,flush=True)
        wait(lambda:not layout(second)["Through"],"second pin restored by edge button")
        xd("mousemove",x+4,y+8)
        settle(.2)
        # State persistence can precede the compositor's last presentation.
        # Require two consecutive exact frames, including all four corners.
        matches = 0
        for i in range(10):
            restored = snap("restored")
            actual = mask(restored,blue).getbbox()
            crop = restored.crop(bounds)
            colors = crop.getcolors(246*152)
            matches = matches+1 if actual==bounds and colors==[(246*152,blue)] else 0
            if matches==2:
                break
            if i in (0,4,9):
                diff = ImageChops.difference(crop,Image.new("RGB",crop.size,blue))
                spots = [(px,py,crop.getpixel((px,py))) for py in range(152) for px in range(246)
                         if crop.getpixel((px,py))!=blue][:6]
                print(f"::notice title=wayland restored {i}::box={actual} expected={bounds} "
                      f"diff={diff.getbbox()} spots={spots} colors={sorted(colors,reverse=True)[:4]}")
            settle(.25)
        assert not clicks and layout(first)["Through"] and not layout(second)["Through"] and layout(second)["Opacity"]==1, clicks
        assert matches==2, ("expected two exact restored frames",bounds,actual)
        return f"F04-15 {compositor_for(name)} edge {edge} expanded, only second pin restored at {bounds} with full opacity"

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

        modes = ("switch",) if name=="alt-export" else ("release","switch")
        for mode in modes:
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
                if phase=="after":
                    # Dismissing a client on Weston does not promise focus
                    # returns to the fullscreen picker. Explicitly switch back
                    # with a single click inside the selection, without moving.
                    xd("click",1)
                    wait(lambda:not other.is_active(),phase+" return to selection")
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

    cast = []
    try:
        if os.getenv("FLYPIN_CHECK_PASSIVE")=="1" or name in GRANT_SCENARIOS:
            # GNOME 50 may leave a newly mapped private client inactive.
            # Establish a real foreground document before launching FlyPin.
            document=origin if name in GRANT_SCENARIOS else panel
            wait(lambda:origin.get_mapped() and document.get_allocated_width()>800,"source mapped")
            settle(.6)
            if not origin.is_active():
                xd("mousemove",722,540,"sleep",.15,"click",1)
                settle(.35)
        wait(origin.is_active,"GTK focus before startup")
        if handoff:
            if name in GRANT_SCENARIOS:
                import wayland_resident_keys as resident_input
            else:
                import wayland_resident_input as resident_input
            detail = resident_input.run(name,out,origin,registrations,events,call,key,wait,settle,snap)
            (out/"checks.txt").write_text(detail+"\n",encoding="utf-8")
            print(f"::notice title=wayland {name}::MEASURED {detail}")
            return
        if traced:
            mark("GTK ready for resident")
            (Path.home()/"gtk-ready").touch()
            resident = Path.home()/"flypin-pid"
            wait(resident.is_file,"supervisor started FlyPin")
            resident_pid = int(resident.read_text(encoding="ascii"))
        elif name in THROUGH_SCENARIOS:
            with (out/"flypin.log").open("wb") as output:
                app = sp.Popen(["./FlyPin.Save"],stdout=output,stderr=sp.STDOUT)
        elif name=="question-copy-gnome":
            # Select the application's GNOME clipboard bridge. This remains
            # standalone nested Mutter with a private bus, not GNOME Shell.
            assert Path("/usr/bin/wl-copy").is_file() and "DISPLAY" not in os.environ
            app = sp.Popen(["./FlyPin.Save"],env=dict(os.environ,XDG_CURRENT_DESKTOP="GNOME"))
        else:
            app = sp.Popen(["./FlyPin.Save"])
        wait(lambda:registrations,"Wayland tray registration",14)
        uid,path = registrations[-1]
        expected_pid = resident_pid if traced else app.pid
        assert call(dbus,"/org/freedesktop/DBus",dbus,"GetConnectionUnixProcessID",V("(s)",(uid,))) == (expected_pid,)
        mark(f"tray verified pid={expected_pid}")
        settle(.7)
        assert origin.is_active() and not requested
        if recording:
            import wayland_record_input as recorder
            if os.getenv("FLYPIN_MONITOR_RECALL")=="1":
                assert name=="record-monitor" and os.getenv("FLYPIN_MONITOR_REOPEN")=="1"
                def tray_activate():
                    assert registrations==[(uid,path)] and app.poll() is None
                    call(uid,path,sni,"Activate",V("(ii)",(80,80)))
                origin.tray_activate=tray_activate
            detail = recorder.run(name,out,bus,root,cast,origin,actions,requested,drag,
                                  lambda px,py:xd("mousemove",x+px,y+py),xd,key,wait,settle,snap,picker_events)
            (out/"checks.txt").write_text(detail+"\n",encoding="utf-8")
            print(f"::notice title=wayland {name}::MEASURED {detail}")
            return
        if question:
            detail = browser.run(name,out,origin,panel,clip,actions,requested,events,released,focus_changes,
                                 lambda px,py:xd("mousemove",x+px,y+py),xd,key,wait,settle,snap,picker_events)
            (out/"checks.txt").write_text(detail+"\n",encoding="utf-8")
            print(f"::notice title=wayland {name}::MEASURED {detail}")
            return
        if name in FOCUS_SCENARIOS or nested:
            detail = check_nested() if nested else check_focus()
            (out/"checks.txt").write_text(detail+"\n",encoding="utf-8")
            print(f"::notice title=wayland {name}::MEASURED {detail}")
            return
        if name in ("pin-geometry","pin-nudge-hint"):
            detail=pin_geometry()
            (out/"checks.txt").write_text(detail+chr(10),encoding="utf-8")
            print(f"::notice title=wayland {name}::MEASURED {detail}")
            return
        if name in PIN_SCENARIOS or name in THROUGH_SCENARIOS:
            detail = check_pin() if name in PIN_SCENARIOS else check_through()
            assert not requested and len(registrations)==1
            (out/"checks.txt").write_text(detail+"\nPASS\n",encoding="utf-8")
            print(f"::notice title=wayland {name}::PASS {detail}")
            return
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
                if name in ("alt-guides","alt-export"):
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
                  "alt-export":"F01-15 return after Alt switch, Ctrl+C, GTK 277200 clean pixels",
                  "save-cancel":"Ctrl+S preview and button, Escape, no PNG or clipboard changes"}[name]
        detail += ", original GTK focus and F6 restored, private portal and tray"
        (out/"checks.txt").write_text(detail+"\nPASS\n",encoding="utf-8")
        print(f"::notice title=wayland {name}::PASS {detail}")
    except Exception as exc:
        failure = snap("failure")
        if recording:
            print(f"::error title=wayland {name}::{type(exc).__name__} {str(exc)[:325]} "
                  f"GTK={origin.is_active()} requests={requested} cast={cast} picker={picker_events()[-12:]}")
            raise
        if question:
            log = Path("input-events.txt")
            last = log.read_text().splitlines()[-5:] if log.exists() else []
            steps = (out/"steps.txt").read_text().splitlines() if (out/"steps.txt").is_file() else []
            print(f"::error title=wayland {name}::{type(exc).__name__} {str(exc)[:230]} "
                  f"WebKit={panel.get_title()} GTK={origin.is_active()} changes={focus_changes} "
                  f"keys={events}/{released} requests={requested} portal={actions} "
                  f"picker={picker_events()[-9:]} steps={steps[-5:]} chat={last}")
            raise
        if nested:
            print(f"::error title=wayland {name}::{str(exc)[:390]} requests={requested} "
                  f"GTK={origin.is_active()} picker={picker_events()[-17:]}")
            raise
        if refreshing:
            history = [s for s in picker_events() if s.startswith(
                ("active","inactive","state","surface","opacity","press","release","closed","up ","wheel"))]
            print(f"::error title=wayland {name}::{type(exc).__name__} {str(exc)[:230]} "
                  f"GTK active={origin.is_active()} changes={focus_changes} keys={events}/{released} "
                  f"clicks={clicks} requests={requested} late={late} picker={history[-18:]} preview={preview[-3:]}")
            raise
        if name in FOCUS_SCENARIOS:
            print(f"::notice title=wayland {name} failure::portal={actions} requests={requested} "
                  f"GTK={origin.is_active()} state={origin.get_window().get_state()} "
                  f"client={panel.get_allocated_width(),panel.get_allocated_height()} changes={focus_changes} "
                  f"keys={events}/{released} wheels={wheels} picker={picker_events()[-18:]}")
        if name in ("alt-guides","alt-export"):
            archives = len(list(Path("env/data/history").glob("*.flypin")))
            print(f"::notice title=wayland Alt failure::archives={archives} selector={failure.getpixel((367,297))} GTK={origin.is_active()}")
        if name in PIN_SCENARIOS:
            transfers = clipboard_owner[-1][-1] if clipboard_owner else []
            parts = [p.suffix for p in Path("env/data/auto-pins").glob("*")]
            print(f"::notice title=wayland {name} failure::URI transfers={transfers} files={parts} GTK={origin.is_active()}")
        if name in THROUGH_SCENARIOS:
            colors = sorted(failure.getcolors(failure.width*failure.height),reverse=True)[:4]
            print(f"::notice title=wayland {name} failure::GTK={origin.is_active()} clicks={clicks} keys={events} colours={colors}")
        print(f"::error title=wayland {name}::{str(exc)[:350]}")
        raise
    finally:
        if question:
            for log in [Path("input-events.txt"),Path("wayland-input.txt"),*Path().glob("chat-*.png")]:
                if log.exists():
                    shutil.copyfile(log,out/log.name)
        if chrome is not None and chrome.poll() is None:
            chrome.terminate()
            chrome.wait(timeout=8)
        if app is not None and app.poll() is None:
            app.terminate()
            app.wait(timeout=5)
        if clipboard_owner:
            clip.clear()
        origin.destroy()


if __name__ == "__main__":
    if not (os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
            and os.geteuid() and __debug__):
        sys.exit("Only for disposable GitHub-hosted Linux desktops")
    if sys.argv[1] == "--weston-client":
        assert_private_host(sys.argv[2])
        assert trace_weston(sys.argv[2]) and os.environ["WAYLAND_DISPLAY"]=="flypin-test"
        host = dict(os.environ)
        os.environ.pop("DISPLAY")
        exercise(sys.argv[2],Path(sys.argv[3]),host,sys.argv[4])
    elif sys.argv[1] == "--seat":
        if sys.argv[2] in THROUGH_SCENARIOS and not trace_weston(sys.argv[2]):
            import faulthandler
            faulthandler.dump_traceback_later(48)
        seat(sys.argv[2],Path(sys.argv[3]))
    else:
        run_cases()

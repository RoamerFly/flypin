"""Run one published DesktopCase against a private GlobalShortcuts portal.

Usage: /usr/bin/python3 -Bu shortcut_portal.py /path/to/FlyPin.Save NEW_OUTPUT
The application runs on Xvfb. This exercises the wire protocol, not a compositor.
"""
import os
from pathlib import Path
import pwd
import re
import secrets
import shutil
import signal
import subprocess
import sys
import tempfile


def isolated(binary, output):
    if os.getuid() == 0 or binary.name != "FlyPin.Save" or not binary.is_file():
        raise ValueError("Run as a normal user with the published Linux FlyPin.Save apphost")
    output.mkdir(parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory(prefix="fp-shortcut-", dir="/tmp") as directory:
        home = Path(directory)
        shutil.copytree(binary.parent, home / "editor")
        (home / "editor/FlyPin.Save").chmod(0o755)
        user = pwd.getpwuid(os.getuid()).pw_name
        env = dict(HOME=directory, PATH="/usr/bin:/bin", LANG="C.UTF-8", USER=user, LOGNAME=user,
                   XDG_SESSION_TYPE="x11", LIBGL_ALWAYS_SOFTWARE="1", DOTNET_EnableDiagnostics="0")
        for key in ("TMPDIR", "XDG_RUNTIME_DIR", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_CONFIG_HOME"):
            folder = home / key.lower()
            folder.mkdir(mode=0o700)
            env[key] = str(folder)
        auth = home / "session.auth"
        auth.touch(mode=0o600)
        command = ["xvfb-run", "-a", "-n", str(500 + secrets.randbelow(2000)), "-f", auth,
                   "-s", "-screen 0 1440x1000x24 -dpi 96 -nolisten tcp",
                   "dbus-run-session", "--", "/usr/bin/python3", "-Bu", Path(__file__).resolve(),
                   "--private", home]
        log = output / "portal.log"
        with log.open("wb") as stream:
            process = subprocess.Popen(command, cwd=home, env=env, start_new_session=True,
                                       stdout=stream, stderr=subprocess.STDOUT)
            try:
                process.wait(timeout=35)
            except subprocess.TimeoutExpired:
                os.killpg(process.pid, signal.SIGKILL)
                process.wait()
        print(log.read_text(encoding="utf-8", errors="replace"), end="")
        report = home / "work/result.txt"
        if report.is_file():
            shutil.copyfile(report, output / "result.txt")
            print(report.read_text(encoding="utf-8"))
        if process.returncode or not report.is_file() or not report.read_text(encoding="utf-8").startswith("PASS "):
            raise SystemExit("GlobalShortcuts fixture or DesktopCase failed")


def private(home):
    if not (Path.home() == Path.cwd() == home and home.parent == Path("/tmp")
            and home.name.startswith("fp-shortcut-") and os.environ.get("DBUS_SESSION_BUS_ADDRESS")
            and Path(os.environ["XAUTHORITY"]) == home / "session.auth"
            and re.fullmatch(r":[1-9]\d+", os.environ["DISPLAY"])):
        raise RuntimeError("Expected a private Xvfb and session bus")
    from gi.repository import Gio, GLib

    V = GLib.Variant
    root = "/org/freedesktop/portal/desktop"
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
    bus = Gio.bus_get_sync(Gio.BusType.SESSION)
    owner, = bus.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                           "RequestName", V("(su)", ("org.freedesktop.portal.Desktop", 4)),
                           None, 0, 3000, None).unpack()
    if owner != 1:
        raise RuntimeError("Cannot own the private portal name")
    session = client = None
    events = []

    def activate(path, shortcut, label):
        bus.emit_signal(client, root, iface, "Activated",
                        V("(osta{sv})", (path, shortcut, GLib.get_monotonic_time() // 1000, {})))
        events.append(label)
        print("Activated", label, shortcut)
        return False

    def receive(conn, sender, path, interface, method, args, reply):
        nonlocal session, client
        try:
            if method == "Close":
                if sender != client or path != session:
                    raise ValueError("Wrong session owner")
                events.append("Close")
                print("Session.Close")
                reply.return_value(V("()", ()))
                return
            prefix = sender[1:].replace(".", "_") + "/"
            values = args.unpack()
            options = values[-1]
            request = root + "/request/" + prefix + options["handle_token"]
            if method == "CreateSession":
                client = sender
                session = root + "/session/" + prefix + options["session_handle_token"]
                conn.register_object(session, node.interfaces[1], receive)
                result = {"session_handle": V("s", session)}
                print(method, session)
            else:
                handle, offered, _, _ = values
                if sender != client or handle != session:
                    raise ValueError("BindShortcuts did not reuse the created session")
                commands = dict(offered)
                if len(offered) != 5 or set(commands) != {"capture","pin-clipboard","capture-custom","restore-pin","close-pins"}:
                    raise ValueError(f"Expected configured commands only, got {list(commands)}")
                if commands["capture"].get("preferred_trigger") != "F1":
                    raise ValueError("F1 missing from portal preferences")
                description = commands["capture"]["description"]
                result = {"shortcuts": V("a(sa{sv})", [
                    ("capture", {"description": V("s", description), "trigger_description": V("s", "Meta+F1")})
                ])}
                print(method, list(commands), "-> capture Meta+F1")
            events.append(method)
            reply.return_value(V("(o)", (request,)))
            conn.emit_signal(sender, request, "org.freedesktop.portal.Request", "Response",
                             V("(ua{sv})", (0, result)))
            if method == "BindShortcuts":
                GLib.timeout_add(300, activate, session + "_other", "capture", "other-session")
                GLib.timeout_add(350, activate, session, "unknown-id", "wrong-id")
                GLib.timeout_add(400, activate, session, "capture", "valid")
        except Exception as error:
            events.append("error")
            print("Rejected", method, repr(error))
            reply.return_dbus_error("org.freedesktop.portal.Error.InvalidArgument", str(error))

    bus.register_object(root, node.interfaces[0], receive)
    loop = GLib.MainLoop()
    print("Private Xvfb", os.environ["DISPLAY"], os.uname().release)
    with subprocess.Popen([home / "editor/FlyPin.Save", home / "work"]) as app:
        def poll():
            if app.poll() is None:
                return True
            loop.quit()
            return False

        GLib.timeout_add(40, poll)
        GLib.timeout_add_seconds(24, loop.quit)
        try:
            loop.run()
        finally:
            if app.poll() is None:
                app.kill()
    expected = ["CreateSession", "BindShortcuts", "other-session", "wrong-id", "valid", "Close"]
    if events != expected or app.returncode:
        raise RuntimeError(f"Unexpected portal sequence {events}, application exit {app.returncode}")
    print("PASS private portal sequence and session close")


if __name__ == "__main__":
    if len(sys.argv) != 3:
        raise SystemExit(__doc__)
    if sys.argv[1] == "--private":
        private(Path(sys.argv[2]))
    else:
        isolated(Path(sys.argv[1]).resolve(strict=True), Path(sys.argv[2]).absolute())

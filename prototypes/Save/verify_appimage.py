"""Test the packaged shortcut on a disposable nested Weston with a private D-Bus."""
import os
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

from gi.repository import Gio, GLib
from PIL import Image


def verify(package):
    if os.geteuid() == 0 or os.getenv("DISPLAY") or not os.getenv("WAYLAND_DISPLAY"):
        raise RuntimeError("Expected an unprivileged, isolated Wayland desktop")
    bus = Gio.bus_get_sync(Gio.BusType.SESSION)
    portal = "org.freedesktop.portal.Desktop"
    path = "/org/freedesktop/portal/desktop"
    owner, = bus.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                           "RequestName", GLib.Variant("(su)", (portal, 4)), None, 0, 3000, None).unpack()
    if owner != 1:
        raise RuntimeError("Expected a private bus without a desktop portal")
    node = Gio.DBusNodeInfo.new_for_xml("""<node>
        <interface name="org.freedesktop.portal.Screenshot"><method name="Screenshot">
        <arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/>
        </method></interface></node>""")
    calls = []

    def receive(conn, sender, obj, interface, method, args, reply):
        _, options = args.unpack()
        calls.append(options["interactive"])
        request = path + "/request/" + sender[1:].replace(".", "_") + "/" + options["handle_token"]
        reply.return_value(GLib.Variant("(o)", (request,)))
        conn.emit_signal(sender, request, "org.freedesktop.portal.Request", "Response",
                         GLib.Variant("(ua{sv})", (1, {})))

    bus.register_object(path, node.interfaces[0], receive)
    with tempfile.TemporaryDirectory(prefix="FlyPin 映像 ") as tmp:
        root = Path(tmp)
        app = root / '飞图 $sample "A".AppImage'
        shutil.copyfile(package, app)
        app.chmod(0o755)
        source = root / "样本.png"
        Image.new("RGB", (32, 25), "#136855").save(source)
        home = root / "用户"
        home.mkdir()
        data = home / "资料"
        env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(data),
                   FLYPIN_TEST_PROFILE=str(data / "FlyPin/data"))
        commands = []
        for i in range(2):
            output = root / str(i)
            settings = dict(env, FLYPIN_TEST_PROFILE_COMMAND="1", FLYPIN_TEST_PROFILE_WRITE=str(1-i))
            status = subprocess.run([app, "--profile-smoke", source, output],
                                    cwd=root, env=settings, timeout=30, check=False)
            if status.returncode:
                failure = output / "failure.txt"
                raise RuntimeError(failure.read_text() if failure.exists() else status.returncode)
            notice, folder, fmt = (output / "profile.txt").read_text().splitlines()
            if "用户目录" not in notice or i and (folder != str(root / "0") or fmt != ".jpg"):
                raise RuntimeError("Failed to restore external profile")
            command, binary = (output / "command.txt").read_text().splitlines()
            ok, argv = GLib.shell_parse_argv(command)
            if not ok or argv != [str(app), "--capture"]:
                raise RuntimeError("Clipboard points at an unstable launcher: " + command)
            for _ in range(100):
                if not Path(binary).exists():
                    break
                time.sleep(.05)
            if Path(binary).exists():
                raise RuntimeError("Original executable did not disappear after exit")
            commands.append((argv, binary))
        if commands[0][1] == commands[1][1] or commands[0][0] != commands[1][0]:
            raise RuntimeError("Expected distinct mounts with identical shortcut commands")
        print("PASS clipboard, distinct mounts, restored settings and stable launcher")
        host = subprocess.Popen([app], cwd=root, env=env)
        try:
            time.sleep(3)
            subprocess.run(commands[0][0], cwd=root, env=env, timeout=12, check=True)
            context = GLib.MainContext.default()
            end = time.monotonic() + 6
            while time.monotonic() < end and not calls:
                context.iteration(False)
                time.sleep(.02)
            time.sleep(.5)
            while context.pending():
                context.iteration(False)
            if calls != [True] or host.poll() is not None:
                raise RuntimeError(f"Expected one interactive screenshot request: {calls}")
            print("PASS saved shortcut reached running AppImage and requested one portal screenshot")
        finally:
            if host.poll() is None:
                host.terminate()
                host.wait(timeout=8)


def isolated(package):
    with tempfile.TemporaryDirectory(prefix="flypin-appimage-") as tmp:
        env = dict(os.environ, HOME=tmp, XDG_RUNTIME_DIR=tmp, XDG_CACHE_HOME=tmp + "/cache",
                   XDG_CONFIG_HOME=tmp + "/config", XDG_SESSION_TYPE="wayland",
                   PYTHONPATH=str(Path(Image.__file__).parents[1]))
        for name in ("DISPLAY", "WAYLAND_DISPLAY", "WAYLAND_SOCKET", "DBUS_SESSION_BUS_ADDRESS"):
            env.pop(name, None)
        subprocess.run(["xvfb-run", "-a", "-s", "-screen 0 1280x720x24 -nolisten tcp",
                        "dbus-run-session", "--", sys.executable, "-Bu", str(Path(__file__).resolve()),
                        "--nested", package], env=env, check=True, timeout=110)


def nested(package):
    runtime = Path(os.environ["XDG_RUNTIME_DIR"])
    if not runtime.name.startswith("flypin-appimage-") or not os.environ.get("DISPLAY"):
        raise RuntimeError("Start this test via the isolated wrapper")
    socket = "flypin-appimage"
    weston = subprocess.Popen(["weston", "--backend=x11-backend.so", "--renderer=pixman",
                               "--width=1280", "--height=720", "--no-config", "--socket=" + socket,
                               "--idle-time=0"])
    try:
        for _ in range(100):
            if (runtime / socket).is_socket():
                break
            time.sleep(.05)
        else:
            raise RuntimeError("Private compositor did not start")
        os.environ.update(FLYPIN_POINTER_HOST=os.environ.pop("DISPLAY"),
                          GITHUB_ACTIONS="true", WAYLAND_DISPLAY=socket)
        verify(package)
    finally:
        weston.terminate()
        weston.wait(timeout=8)


if __name__ == "__main__":
    if len(sys.argv) == 2:
        isolated(Path(sys.argv[1]).resolve(strict=True))
    elif len(sys.argv) == 3 and sys.argv[1] == "--nested":
        nested(Path(sys.argv[2]).resolve(strict=True))
    else:
        sys.exit("Expected a local test AppImage path")

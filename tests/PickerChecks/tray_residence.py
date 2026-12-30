"""Offer a private SNI tray on the job's empty Xvfb session for F10-04."""
from pathlib import Path
import os
import subprocess
import sys
import time
from gi.repository import Gio, GLib

if (os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or os.getenv("FLYPIN_XVFB") != "1"
        or os.getenv("FLYPIN_CHECK_INCREMENT") != "tray-residence" or not os.getenv("DBUS_SESSION_BUS_ADDRESS")
        or os.getenv("XDG_SESSION_TYPE") != "x11" or os.getenv("WAYLAND_DISPLAY")):
    sys.exit("Private tray session required")
watcher = "org.kde.StatusNotifierWatcher"
bus = Gio.bus_get_sync(Gio.BusType.SESSION)
node = Gio.DBusNodeInfo.new_for_xml(f"""<node><interface name="{watcher}">
<method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
<property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
<property name="ProtocolVersion" type="i" access="read"/>
<property name="RegisteredStatusNotifierItems" type="as" access="read"/>
</interface></node>""")
icons = []
observed = set()


def receive(conn, sender, path, interface, method, args, reply):
    item, = args.unpack()
    icons.append(sender+item if item.startswith("/") else item+"/StatusNotifierItem")
    reply.return_value(GLib.Variant("()", ()))
    (Path(sys.argv[-1])/"sni-ready").touch()


def prop(conn, sender, path, interface, name):
    observed.add(name)
    return {"IsStatusNotifierHostRegistered": GLib.Variant("b",True),
            "ProtocolVersion": GLib.Variant("i",0),
            "RegisteredStatusNotifierItems": GLib.Variant("as",icons)}[name]


dbus = "org.freedesktop.DBus"
status = bus.call_sync(dbus,"/org/freedesktop/DBus",dbus,"RequestName",GLib.Variant("(su)",(watcher,4)),
                       None,0,3500,None).unpack()
if status != (1,):
    sys.exit("No private tray bus")
bus.register_object("/StatusNotifierWatcher",node.interfaces[0],receive,prop)
with subprocess.Popen(sys.argv[1:]) as child:
    until = time.monotonic()+42
    while child.poll() is None:
        while GLib.MainContext.default().iteration(False):
            pass
        if time.monotonic()>until:
            child.kill()
            sys.exit("Tray fixture timed out")
        time.sleep(.01)
    if child.returncode:
        sys.exit(child.returncode)
    if not icons or "IsStatusNotifierHostRegistered" not in observed:
        failure = f"Missing icon or tray query: {icons}, {observed}"
        (Path(sys.argv[-1])/"error.txt").write_text(failure,encoding="utf-8")
        sys.exit(failure)
    with (Path(sys.argv[-1])/"steps.txt").open("a",encoding="utf-8") as out:
        print("SNI registration and host query",icons, file=out)

"""Inventory Linux desktop interfaces without requesting access to user content."""
import json
import os
import platform
import subprocess
import xml.etree.ElementTree as ET


def inspect(command):
    try:
        return subprocess.run(command, capture_output=True, text=True,
                              timeout=10, check=True).stdout
    except (OSError, subprocess.SubprocessError) as error:
        return None


def inventory():
    xml = inspect(["gdbus", "introspect", "--session", "--xml",
                   "--dest", "org.freedesktop.portal.Desktop",
                   "--object-path", "/org/freedesktop/portal/desktop"])
    extensions = inspect(["xdpyinfo", "-queryExtensions"])
    portals = ["Screenshot", "ScreenCast", "GlobalShortcuts", "RemoteDesktop", "Camera"]
    result = {
        "kernel": platform.release(),
        "architecture": platform.machine(),
        "desktop": os.getenv("XDG_CURRENT_DESKTOP"),
        "session": os.getenv("XDG_SESSION_TYPE"),
        "wayland_display_set": bool(os.getenv("WAYLAND_DISPLAY")),
        "portal_interfaces": None,
        "x11_extensions": None,
    }
    if xml:
        available = {item.get("name") for item in ET.fromstring(xml).findall("interface")}
        result["portal_interfaces"] = {
            name: "org.freedesktop.portal." + name in available for name in portals
        }
    if extensions:
        result["x11_extensions"] = {
            name: name in extensions for name in ["XFIXES", "SHAPE", "XTEST", "RANDR"]
        }
    return result


if __name__ == "__main__":
    print(json.dumps(inventory(), indent=2))

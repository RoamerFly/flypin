"""Drive the real FlyPin tray primary action on a private X11 recording seat."""
from pathlib import Path
import os
import subprocess as sp
import time

from gi.repository import Gio, GLib
from x11_scroll_pointer import tray


assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.getenv("GITHUB_ACTIONS")=="true"
assert os.environ["FLYPIN_X11_TRAY_PAUSE"]=="1" and "xvfb-run." in os.environ["XAUTHORITY"]
assert os.getenv("DBUS_SESSION_BUS_ADDRESS") and not os.getenv("WAYLAND_DISPLAY")
out=Path("artifacts/parity/x11/origin-x-bar-full")
assert not out.exists()
bus,icons=tray()
activations=0
with sp.Popen(["python3","tests/PickerChecks/classic_native.py","x11","origin-x-bar-full"]) as runner:
    while runner.poll() is None:
        for _ in range(25):
            if not GLib.MainContext.default().iteration(False):
                break
        ready=out/f"pause-{activations}.pid"
        if icons and ready.is_file() and ready.stat().st_size:
            item,=icons
            owner,_,path=item.partition("/")
            dbus="org.freedesktop.DBus"
            pid,=bus.call_sync(dbus,"/org/freedesktop/DBus",dbus,"GetConnectionUnixProcessID",
                               GLib.Variant("(s)",(owner,)),None,0,4000,None).unpack()
            assert pid==int(ready.read_text()),(pid,item)
            assert bus.call_sync(owner,"/"+path,"org.kde.StatusNotifierItem","Activate",
                                 GLib.Variant("(ii)",(80,80)),None,0,4000,None).unpack()==()
            (out/f"sent-{activations}").write_text(f"{item} pid={pid}")
            activations+=1
            print(f"::notice title=X11 recording tray::SNI Activate {activations} pid={pid}",flush=True)
        time.sleep(.03)
    if runner.returncode:
        raise SystemExit(runner.returncode)
assert activations==2,activations

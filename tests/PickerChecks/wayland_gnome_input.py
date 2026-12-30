"""Private GNOME Shell profile for the existing hosted Wayland seat."""
from pathlib import Path
import os
import shutil
import subprocess as sp


def profile(host, out):
    home = Path.home()
    assert host["RUNNER_ENVIRONMENT"]=="github-hosted" and host["GITHUB_ACTIONS"]=="true"
    assert home.parent==Path(host["RUNNER_TEMP"]) and home.name.startswith("flypin-weston-")
    assert home==Path(host["XDG_RUNTIME_DIR"]) and home/"data"==Path(host["XDG_DATA_HOME"])
    assert "xvfb-run." in host["XAUTHORITY"] and "WAYLAND_DISPLAY" not in host
    extensions = home/"data/gnome-shell/extensions"
    extensions.mkdir(parents=True)
    adapter = Path(__file__).resolve().parents[2]/"prototypes/Save/wayland/pin-above@flypin"
    shutil.copytree(adapter,extensions/adapter.name)
    observer = extensions/"capture-observer@flypin"
    observer.mkdir()
    (observer/"metadata.json").write_text('{"uuid":"capture-observer@flypin","name":"Capture observer",'
                                         '"description":"Isolated GNOME check","shell-version":["46"]}')
    shutil.copyfile(Path(__file__).with_name("gnome_capture_observer.js"),observer/"extension.js")
    schemas = home/"schemas"
    shutil.copytree("/usr/share/glib-2.0/schemas",schemas)
    (schemas/"99_flypin.gschema.override").write_text("""[org.gnome.shell]
enabled-extensions=['pin-above@flypin','capture-observer@flypin']
disable-user-extensions=false
welcome-dialog-last-shown-version='99.0'
[org.gnome.desktop.interface]
enable-animations=false
[org.gnome.desktop.screensaver]
lock-enabled=false
""")
    sp.run(["glib-compile-schemas",schemas],check=True)
    os.environ.update(XDG_CURRENT_DESKTOP="GNOME",GSETTINGS_BACKEND="memory")
    return dict(os.environ,MUTTER_DEBUG_DUMMY_MODE_SPECS="1600x1000",GSETTINGS_SCHEMA_DIR=str(schemas),
                FLYPIN_CAPTURE_OBSERVER=str(out))


def report(out, name):
    desktop = out/"shell-state.txt"
    history = desktop.read_text().splitlines() if desktop.is_file() else []
    log = (out/"gnome.log").read_text(errors="replace").splitlines()
    errors = [s for s in log if "flypin" in s.lower() or "JS ERROR" in s or "Unknown option" in s]
    detail = " / ".join(history[-7:])[-580:]+" / "+" / ".join((errors or ([] if history else log))[-4:])[-330:]
    print(f"::notice title=wayland {name} GNOME::{detail}")

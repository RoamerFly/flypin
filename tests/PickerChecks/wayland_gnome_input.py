"""Private GNOME Shell profile for the existing hosted Wayland seat."""
from pathlib import Path
import json
import os
import shutil
import subprocess as sp
import time


def profile(host, out, resident=False):
    home = Path.home()
    assert host["RUNNER_ENVIRONMENT"]=="github-hosted" and host["GITHUB_ACTIONS"]=="true"
    assert home.parent==Path(host["RUNNER_TEMP"]) and home.name.startswith("flypin-weston-")
    assert home==Path(host["XDG_RUNTIME_DIR"]) and home/"data"==Path(host["XDG_DATA_HOME"])
    assert "xvfb-run." in host["XAUTHORITY"] and "WAYLAND_DISPLAY" not in host
    extensions = home/"data/gnome-shell/extensions"
    extensions.mkdir(parents=True)
    adapter = Path(__file__).resolve().parents[2]/"prototypes/Save/wayland/pin-above@flypin"
    attach = not resident or host.get("FLYPIN_GNOME_PAUSE")=="1"
    if attach:
        shutil.copytree(adapter,extensions/adapter.name)
        if host.get("FLYPIN_LATE_INK_MAP")=="1":
            assert host.get("FLYPIN_GNOME_INK_SECONDARY")=="1"
            # Reject only the first four moves in this disposable Shell.
            module=extensions/adapter.name/"recording.js"
            source=module.read_text()
            marker="    PlaceMonitorAsync([id, x, y, width, height, ...region], invocation) {"
            assert source.count(marker)==1
            module.write_text("import Clutter from 'gi://Clutter';\n"+source.replace(marker,marker+"""
        this.attempts=(this.attempts ?? 0)+1;
        if (this.attempts<=4) {
            const ink=global.get_window_actors().find(a=>a.meta_window?.get_wm_class()==='org.flypin.ink.i'+id);
            let hit='unknown';
            if (ink) {
                const rect=ink.meta_window.get_frame_rect();
                const actor=global.stage.get_actor_at_pos(Clutter.PickMode.REACTIVE,rect.x+80,rect.y+70);
                if (actor) hit=String(actor===ink || ink.contains(actor));
            }
            console.log('FlyPin withheld placement '+this.attempts+' input='+hit);
            invocation.return_value(new GLib.Variant('(b)', [false]));
            return;
        }"""))
    if host.get("FLYPIN_CHECK_PASSIVE")=="1":
        # Only the test copy logs these booleans. No window contents or keys.
        module = extensions/adapter.name/"fullscreen.js"
        source = module.read_text()
        for marker,detail in [
            ("this.window = w;", "'matched chat='+this.chat"),
            ("w.set_type(Meta.WindowType.DOCK);", "'apply chat='+this.chat+' bindings='+this.keys.size"),
            ("this.pending = null;\n            this.signal(0);", "'lost startup target chat='+this.chat"),
            ("this.source = null;", "'restore chat='+this.chat"),
        ]:
            assert source.count(marker)==1,marker
            source=source.replace(marker, "console.log('FlyPin trace '+("+detail+")); "+marker)
        module.write_text(source)
    observer = extensions/"capture-observer@flypin"
    observer.mkdir()
    (observer/"metadata.json").write_text('{"uuid":"capture-observer@flypin","name":"Capture observer",'
                                         '"description":"Isolated GNOME check","shell-version":["46","50"]}')
    shutil.copyfile(Path(__file__).with_name("gnome_capture_observer.js"),observer/"extension.js")
    schemas = home/"schemas"
    shutil.copytree("/usr/share/glib-2.0/schemas",schemas)
    enabled = ["capture-observer@flypin"] if not attach else [adapter.name,"capture-observer@flypin"]
    (schemas/"99_flypin.gschema.override").write_text(f"""[org.gnome.shell]
enabled-extensions={enabled}
disable-user-extensions=false
welcome-dialog-last-shown-version='99.0'
[org.gnome.desktop.interface]
enable-animations=false
[org.gnome.desktop.screensaver]
lock-enabled=false
""")
    sp.run(["glib-compile-schemas",schemas],check=True)
    os.environ.update(XDG_CURRENT_DESKTOP="GNOME",GSETTINGS_BACKEND="memory")
    env = dict(os.environ,GSETTINGS_SCHEMA_DIR=str(schemas),FLYPIN_CAPTURE_OBSERVER=str(out))
    env.pop("DISPLAY")
    return env


def send(*command):
    # This mailbox belongs to a single disposable headless compositor.
    assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and "DISPLAY" not in os.environ
    assert os.environ["WAYLAND_DISPLAY"]=="flypin-test" and Path.home().parent==Path(os.environ["RUNNER_TEMP"])
    pending,ready,done = (Path.home()/n for n in ("next-command","command","answer"))
    assert not ready.exists() and not done.exists()
    pending.write_text(json.dumps(command))
    pending.replace(ready)
    stop = time.monotonic()+4
    while not done.is_file():
        if time.monotonic()>stop:
            raise TimeoutError(("GNOME virtual seat",command))
        time.sleep(.008)
    status = done.read_text()
    done.unlink()
    assert status=="ok",(command,status)


def drive(*args):
    while args:
        op,*args = args
        if op=="mousemove":
            send("move",args.pop(0),args.pop(0))
        elif op=="sleep":
            time.sleep(float(args.pop(0)))
        elif op=="click":
            button = args.pop(0)
            if button==1:
                send("button",True)
                time.sleep(.09)
                send("button",False)
            else:
                assert button in (4,5)
                send("wheel",button)
        elif op in ("mousedown","mouseup"):
            button = args.pop(0)
            if button==1:
                send("button",op=="mousedown")
            else:
                assert button in (4,5)
                if op=="mousedown":
                    send("wheel",button)
        elif op in ("keydown","keyup"):
            send("key",args.pop(0),op=="keydown")
        elif op=="key":
            assert args.pop(0)=="--delay"
            delay,key = args.pop(0),args.pop(0)
            send("key",key,True)
            time.sleep(delay/1000)
            send("key",key,False)
        else:
            raise AssertionError(op)


def report(out, name):
    desktop = out/"shell-state.txt"
    history = desktop.read_text().splitlines() if desktop.is_file() else []
    log = (out/"gnome.log").read_text(errors="replace").splitlines()
    errors = [s for s in log if "flypin" in s.lower() or "JS ERROR" in s or "Unknown option" in s]
    detail = " / ".join(history[-7:])[-580:]+" / "+" / ".join((errors or ([] if history else log))[-9:])[-720:]
    print(f"::notice title=wayland {name} GNOME::{detail}")

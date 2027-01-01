"""F02-09 native X11 IBus composition on a disposable, authenticated Xvfb."""
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
import time

if (not __debug__ or sys.platform!="linux" or os.getuid()==0 or
        os.getenv("GITHUB_ACTIONS")!="true" or os.getenv("RUNNER_ENVIRONMENT")!="github-hosted" or
        os.getenv("RUNNER_OS")!="Linux"):
    raise SystemExit("Only the GitHub-hosted Linux runner is supported")

workspace=Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
runner=Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
target=workspace/"artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
route=os.getenv("X11_ROUTE","label")
expected={"label":"multiline edit applied once","draft":"ordinary Return sends","result":"read-only answer unchanged",
          "note":"ordinary note Return","save":"filename native marked Return"}
assert route in expected
out=workspace/"artifacts/parity/x11"/("controls-ime-linux" if route=="label" else "fields-linux-"+route)


def exercise():
    home=Path.home()
    assert home.parent==runner and home.name.startswith("flypin-ibus-")
    assert Path(os.environ["XDG_RUNTIME_DIR"])==home/"runtime"
    assert os.environ["DISPLAY"].startswith(":") and "xvfb-run." in os.environ["XAUTHORITY"]
    assert "DBUS_SESSION_BUS_ADDRESS" in os.environ and not os.getenv("WAYLAND_DISPLAY")
    import gi
    gi.require_version("IBus","1.0")
    from gi.repository import IBus
    sp.run(["ibus-daemon","--daemonize","--xim"],check=True,timeout=10)
    try:
        time.sleep(1)
        IBus.init()
        bus=IBus.Bus.new()
        for _ in range(50):
            if bus.is_connected(): break
            time.sleep(.15)
        assert bus.is_connected(),"No private IBus"
        time.sleep(3)  # let the desktop panel finish its initial keyboard selection
        assert bus.set_global_engine("libpinyin"),"Cannot select libpinyin"
        assert bus.get_global_engine().get_name()=="libpinyin"
        probe=sp.run(["gdbus","call","--session","--dest","org.freedesktop.portal.IBus",
                      "--object-path","/org/freedesktop/IBus","--method",
                      "org.freedesktop.IBus.Portal.CreateInputContext","flypin-probe"],
                     capture_output=True,text=True,timeout=8)
        if probe.returncode or "/org/freedesktop/IBus/InputContext" not in probe.stdout:
            raise RuntimeError("IBus portal "+probe.stdout+probe.stderr)
        print("::notice title=IBus portal::"+probe.stdout.strip())
        env=dict(os.environ,AVALONIA_IM_MODULE="ibus")
        env.pop("IBUS_USE_PORTAL",None)
        from collections import Counter
        with tempfile.TemporaryFile() as trace:
            monitor=sp.Popen(["dbus-monitor","--session","interface='org.freedesktop.IBus.InputContext'",
                              "interface='org.freedesktop.IBus.Portal'"],stdout=trace)
            try:
                time.sleep(.4)
                print(f"::notice title={route} start::"+bus.get_global_engine().get_name())
                status=sp.run(["dotnet",target,out],timeout=45,env=env)
            finally:
                monitor.terminate()
                monitor.wait(timeout=5)
                trace.seek(0)
                events=Counter(line.split("member=")[-1].strip() for line in trace.read().decode(errors="ignore").splitlines()
                               if "member=" in line)
                print(f"::notice title={route} end::"+bus.get_global_engine().get_name()+" "+str(events))
        log=out/"checks.txt"
        checks=log.read_text().splitlines() if log.is_file() else []
        print("::notice title=X11 native Pinyin::"+" / ".join(checks))
        if status.returncode or checks[-1:]!=["PASS"] or not any(expected[route] in s for s in checks):
            raise RuntimeError(f"X11 {route} exit={status.returncode}")
    finally:
        sp.run(["ibus","exit"],timeout=5)


def launch():
    assert target.is_file() and not out.exists() and Path.cwd()==workspace
    with tempfile.TemporaryDirectory(dir=runner,prefix="flypin-ibus-") as value:
        home=Path(value)
        (home/"runtime").mkdir(mode=0o700)
        env={k:v for k,v in os.environ.items() if not k.startswith(("DBUS_","XDG_","IBUS_","FLYPIN_"))
             and k not in ("XAUTHORITY","DISPLAY","WAYLAND_DISPLAY","WAYLAND_SOCKET")}
        env.update(HOME=value,XDG_RUNTIME_DIR=str(home/"runtime"),XDG_CONFIG_HOME=str(home/"config"),
                   XDG_DATA_HOME=str(home/"data"),XDG_CACHE_HOME=str(home/"cache"),XDG_SESSION_TYPE="x11",
                   XMODIFIERS="@im=ibus",GTK_IM_MODULE="ibus",IBUS_USE_PORTAL="0",LC_ALL="C.UTF-8",
                   GSETTINGS_BACKEND="memory",NO_AT_BRIDGE="1",LIBGL_ALWAYS_SOFTWARE="1",
                   FLYPIN_XVFB="1",FLYPIN_CHECK_INCREMENT="ink-controls",FLYPIN_INK_CONTROLS="linux-ime")
        if route!="label":
            env.pop("FLYPIN_INK_CONTROLS")
            env.update(X11_ROUTE=route,FLYPIN_CHECK_INCREMENT="mac-fields",FLYPIN_MAC_FIELDS=route)
        sp.run(["xvfb-run","-a","-s","-screen 0 1600x1000x24 -dpi 96 -nolisten tcp",
                "dbus-run-session","--",sys.executable,"-IBu",Path(__file__).resolve(),"--seat"],
               timeout=85,env=env,check=True)


if __name__=="__main__":
    if sys.argv[1:]==["--seat"]:
        try:
            exercise()
        except Exception as exc:
            log=out/"error.txt"
            details=log.read_text() if log.is_file() else ""
            print(f"::error title=X11 native Pinyin::{exc} {details}".replace("\n"," / ")[:930])
            raise
    else:
        launch()

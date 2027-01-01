"""F10-20. Private XDG startup registrations on real hosted Linux desktops."""
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

import wayland_gnome_input as shell


def supervise(binary):
    out=Path.cwd()/"artifacts/parity"/backend/"login"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-weston-",dir=os.environ["RUNNER_TEMP"]) as temp:
        home=Path(temp)
        shutil.copytree(binary,home/"原 目录",ignore=shutil.ignore_patterns("env"))
        for d in ("data","tmp","config"):
            (home/d).mkdir(mode=0o700)
        env=dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                 XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",TMPDIR=temp+"/tmp",
                 XDG_SESSION_TYPE=backend,GDK_BACKEND=backend,GTK_USE_PORTAL="0",
                 LIBGL_ALWAYS_SOFTWARE="1",LANG="C.UTF-8",LC_ALL="C.UTF-8",GSETTINGS_BACKEND="memory")
        for k in list(env):
            if k.startswith(("WAYLAND_","DBUS_","AT_SPI_")) or k in ("DISPLAY","XDG_CURRENT_DESKTOP","APPDIR","APPIMAGE"):
                env.pop(k)
        args=["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
              "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",backend,out]
        log=out/"seat.log"
        with log.open("wb") as stream:
            code=sp.run(args,cwd=home,env=env,stdout=stream,stderr=sp.STDOUT,timeout=145).returncode
        result=log.read_text(errors="replace")
        print(result)
        if code:
            raise RuntimeError(result[-1200:])
        print(f"::notice title=F10-20 {backend}::PASS settings draft + cancel, apply, 0600 XDG, GIO launch twice, "
              "old path / same-name / symlink protected, recheck, move + reapply, withdraw")


def wait(check,desc,seconds=32):
    end=time.monotonic()+seconds
    while time.monotonic()<end:
        if check(): return
        time.sleep(.15)
    raise TimeoutError(desc)


def exercise(home,out):
    entry=home/"config/autostart/app.flypin.desktop.login.desktop"
    old,new=home/"原 目录",home/"新 目录"
    assert not entry.exists() and not new.exists()
    for app,phase in ((old,"enable"),(new,"move")):
        if phase=="move":
            assert old.resolve()==old and new.resolve()==new and old.parent==new.parent==home
            old.rename(new)
        exe=app/"FlyPin.Save"
        print(phase,exe)
        sp.run([exe,phase],cwd=app,check=True,timeout=32)
        expected=f'[Desktop Entry]\nType=Application\nName=FlyPin\nTerminal=false\nExec="{exe}"\n'.encode()
        assert entry.read_bytes()==expected and entry.stat().st_mode&0o777==0o600
        assert not list(entry.parent.glob(".flypin-*"))
        sp.run(["desktop-file-validate",entry],check=True,timeout=6)
        (out/(phase+".desktop")).write_bytes(expected)
        marker=app/"gio-ready"
        assert not marker.exists()
        sp.run(["gio","launch",entry],check=True,timeout=8)
        wait(marker.exists,"no GIO startup")
        pid=int(marker.read_text())
        wait(lambda:not Path(f"/proc/{pid}/exe").exists(),"startup test still running")
        assert entry.read_bytes()==expected
        print("GIO startup and cancel verified",pid)
        marker.unlink()
    sp.run([exe,"withdraw"],cwd=new,check=True,timeout=32)
    assert not entry.exists() and not entry.is_symlink()
    assert Path(str(entry)+".old").read_bytes()==(out/"enable.desktop").read_bytes()
    assert not (home/".config/autostart"/entry.name).exists()


def seat(out):
    home=Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-weston-")
    assert home==Path(os.environ["XDG_RUNTIME_DIR"])==Path.cwd()
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DBUS_SESSION_BUS_ADDRESS"]
    with (out/"desktop.log").open("wb") as log:
        if backend=="wayland":
            host=shell.profile(dict(os.environ),out)
            proc=sp.Popen(["gnome-shell","--headless","--virtual-monitor=1600x1000@60","--wayland",
                           "--no-x11","--wayland-display=flypin-test"],env=host,stdout=log,stderr=sp.STDOUT)
        else:
            proc=sp.Popen(["openbox","--sm-disable"],stdout=log,stderr=sp.STDOUT)
        try:
            if backend=="wayland":
                wait(lambda:(home/"flypin-test").is_socket() and (out/"shell-ready").is_file(),"GNOME not ready",22)
                del os.environ["DISPLAY"]
                os.environ["WAYLAND_DISPLAY"]="flypin-test"
            else:
                time.sleep(.8)
            assert proc.poll() is None
            exercise(home,out)
        finally:
            if proc.poll() is None:
                proc.terminate()
                try: proc.wait(timeout=4)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait(timeout=4)


if __name__=="__main__":
    assert __debug__ and sys.platform=="linux" and os.geteuid()!=0
    assert os.environ["GITHUB_ACTIONS"]=="true" and os.environ["RUNNER_ENVIRONMENT"]=="github-hosted"
    backend=sys.argv[2]
    assert backend in ("x11","wayland")
    if sys.argv[1]=="--seat":
        seat(Path(sys.argv[3]))
    else:
        try: supervise(Path(sys.argv[1]).resolve(strict=True))
        except Exception as exc:
            detail=str(exc).replace("%","%25").replace("\n"," / ").replace("\r"," ")
            print(f"::error title=F10-20 {backend}::{detail}")
            raise

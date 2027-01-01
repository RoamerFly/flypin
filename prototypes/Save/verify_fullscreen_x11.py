"""Test global F1 handoff with a real X11 window manager on a private X server."""
from contextlib import ExitStack
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time


def wait(check, stage):
    deadline=time.monotonic()+7
    while time.monotonic()<deadline:
        result=check()
        if result:
            return result
        time.sleep(.1)
    raise RuntimeError(stage)


def out(*args):
    return sp.check_output(args,text=True,timeout=4)


def window(title):
    for row in out("wmctrl","-l").splitlines():
        if title in row:
            return row.split()[0]


def activate(handle):
    out("wmctrl","-ia",handle)
    wait(lambda: int(out("xdotool","getactivewindow"))==int(handle,16),"active "+handle)
    time.sleep(.7)


def check(app):
    data=app/"env/data"
    (data/"global-f1").write_text("1")
    passive=os.environ.get("FLYPIN_TEST_FOCUS")=="passive"
    (data/"pause-fullscreen").write_text("0" if passive else "1")
    (data/"shortcuts.json").write_text('["F1","","F6","","",""]')
    log=app/"target.log"
    with ExitStack() as stack:
        def start(*args, stdout=None):
            proc=stack.enter_context(sp.Popen(args,stdout=stdout))
            stack.callback(lambda: proc.terminate() if proc.poll() is None else None)
            return proc
        start("openbox","--sm-disable")
        wait(lambda: "window id #" in out("xprop","-root","_NET_SUPPORTING_WM_CHECK"),"start Openbox")
        start("stdbuf","-oL","xev","-name","FlyPinTarget","-event","keyboard",
              stdout=stack.enter_context(log.open("w")))
        target=wait(lambda: window("FlyPinTarget"),"xev")
        # A normal launch is tray-only. Use a visible command to synchronise
        # startup and return to the tray before changing the target's state.
        editor=start("./FlyPin.Save","--capture-custom")
        setup=wait(lambda:window("自定义截图"),"custom capture startup")
        activate(setup)
        out("xdotool","key","Escape")
        wait(lambda:not window("自定义截图"),"return to tray")

        def mode(full):
            action="add" if full else "remove"
            out("wmctrl","-ir",target,"-b",action+",fullscreen")
            wait(lambda: ("_NET_WM_STATE_FULLSCREEN" in out("xprop","-id",target,"_NET_WM_STATE"))==full,"state")
            activate(target)

        def test_key(paused):
            foreground=hex(int(out("xdotool","getactivewindow")))
            prior=log.read_text().count("keysym 0xffbe")
            out("xdotool","key","F1")
            time.sleep(.9)
            picker="选择截图区域" in out("xwininfo","-root","-tree")
            count=log.read_text().count("keysym 0xffbe")-prior
            print("paused",paused,"F1 events",count,"picker",picker)
            assert picker!=paused and count==(2 if paused else 0)
            if picker:
                out("xdotool","key","Escape")
                wait(lambda:"选择截图区域" not in out("xwininfo","-root","-tree"),"return after capture")
            activate(foreground)
            prior=log.read_text().count("keysym 0xffc3")
            out("xdotool","key","F6")
            time.sleep(.9)
            custom=bool(window("自定义截图"))
            count=log.read_text().count("keysym 0xffc3")-prior
            print("paused",paused,"F6 events",count,"custom",custom)
            assert custom!=paused and count==(2 if paused else 0)
            if custom:
                activate(window("自定义截图"))
                out("xdotool","key","Escape")
                wait(lambda:"自定义截图" not in out("xwininfo","-root","-tree"),"return after custom")
            assert editor.poll() is None and (data/"global-f1").read_bytes()==b"1"

        if passive:
            mode(True)
            out("xdotool","key","F1")
            wait(lambda:"选择截图区域" in out("xwininfo","-root","-tree"),"passive picker")
            time.sleep(.4)
            assert int(out("xdotool","getactivewindow"))==int(target,16)
            out("xdotool","mousemove","110","105","mousedown","1","mousemove","560","300","mouseup","1")
            time.sleep(.3)
            assert int(out("xdotool","getactivewindow"))==int(target,16)
            assert "选择截图区域" in out("xwininfo","-root","-tree")
            out("xdotool","click","3")
            wait(lambda:"选择截图区域" not in out("xwininfo","-root","-tree"),"right-click cancellation")
            assert int(out("xdotool","getactivewindow"))==int(target,16)
            assert editor.poll() is None
            print("PASS X11 passive fullscreen picker, mouse drag, right-click cancel, original foreground retained")
            return

        mode(False)
        test_key(False)
        mode(True)
        test_key(True)
        # Switch to a normal external window without changing fullscreen state.
        start("xmessage","-title","OtherApp","second window")
        other=wait(lambda:window("OtherApp"),"second app")
        activate(other)
        test_key(False)
        activate(target)
        test_key(True)
        mode(False)
        test_key(False)
        print("PASS X11 external F1 and F6 release, task switch, repeated pause and resume")


if len(sys.argv)==2:
    with tempfile.TemporaryDirectory(prefix="flypin-fs-") as tmp:
        app=Path(tmp)/"全屏 测试"
        shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
        (app/"env/data").mkdir(parents=True)
        env=dict(os.environ,HOME=tmp,XDG_CONFIG_HOME=tmp,XDG_CACHE_HOME=tmp,XDG_SESSION_TYPE="x11")
        env.pop("WAYLAND_DISPLAY",None)
        sp.run(["xvfb-run","-a","-s","-screen 0 1440x900x24 -nolisten tcp","dbus-run-session","--",
                sys.executable,"-Bu",Path(__file__).resolve(),"--private",tmp],cwd=app,env=env,check=True,timeout=90)
elif len(sys.argv)==3 and sys.argv[1]=="--private" and Path.cwd()==Path(sys.argv[2])/"全屏 测试":
    check(Path.cwd())
else:
    sys.exit("Expected a self-contained linux-x64 package")

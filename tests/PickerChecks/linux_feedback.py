"""F05-23. Run the test-only workbench and a separate GTK editor on fresh seats."""
import io
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time

CASES = {backend+"-"+mode for backend in ("x11","wayland") for mode in ("both","text","image")}


def receive(backend, mode, home, out, sender):
    import gi
    gi.require_version("Gtk","3.0")
    gi.require_version("Gdk","3.0")
    from gi.repository import Gtk, Gdk, GLib
    from PIL import Image

    def wait(pred, step):
        until = time.monotonic()+4
        while True:
            for _ in range(20):
                if not GLib.MainContext.default().iteration(False):
                    break
            if sender.poll() is not None:
                raise RuntimeError("sender exited during "+step)
            if pred():
                return
            if time.monotonic()>until:
                raise TimeoutError(step)
            time.sleep(.02)

    native = Gdk.Display.get_default().__gtype__.name
    assert ("Wayland" if backend=="wayland" else "X11") in native, native
    window = Gtk.Window(title="FlyPin GTK clipboard receiver")
    window.set_default_size(675,500)
    editors = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
    plain, rich = Gtk.TextView(), Gtk.TextView()
    editors.pack_start(plain,True,True,0)
    editors.pack_start(rich,True,True,0)
    window.add(editors)
    window.show_all()
    wait(lambda:rich.get_mapped() and (backend=="x11" or window.is_active()),"GTK receiver mapped")
    clip = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    text, image = mode!="image",mode!="text"
    wait(lambda:clip.wait_is_text_available() or clip.wait_is_image_available(),"clipboard formats")
    formats = (clip.wait_is_text_available(),clip.wait_is_image_available())
    print("clipboard",native,formats,flush=True)
    assert formats==(text,image), (formats,mode)

    def contents(widget):
        buf = widget.get_buffer()
        return buf.get_text(*buf.get_bounds(),True).replace("\r\n","\n")

    def paste_text(widget):
        widget.grab_focus()
        widget.emit("paste-clipboard")
        if text:
            wait(lambda:contents(widget)!="","default text paste")
        else:
            start = time.monotonic()
            wait(lambda:time.monotonic()-start>.25,"image-only exclusion")
        actual = contents(widget)
        print("pasted",repr(actual),flush=True)
        if not text:
            assert actual=="" and not widget.get_buffer().get_char_count(), actual
        else:
            change = "未检出显著差异" if mode=="text" else "橙色区域发生变化"
            expected = (r"前后对照  ·  240 × 120 px\n基准 2023/0?3/0?2 14:36  /  复拍 2023/0?3/0?3 14:45  /  "
                        +change+"\n复核 "+mode+" 甲与乙")
            assert re.fullmatch(expected,actual),repr(actual)
        return actual

    plain_text = paste_text(plain)
    (out/"plain.txt").write_text(plain_text,encoding="utf-8")
    if text:
        assert paste_text(rich)==plain_text
    count = 0
    if image:
        # GTK3 TextView's default action accepts text. The rich editor's
        # Paste Image action negotiates an image from the system selection.
        # Verify the actual inline pixbuf, not the clipboard payload.
        buf = rich.get_buffer()
        buf.set_text("")
        rich.grab_focus()
        def paste_image(widget):
            widget.stop_emission_by_name("paste-clipboard")
            pix = clip.wait_for_image()
            if pix:
                widget.get_buffer().insert_pixbuf(widget.get_buffer().get_start_iter(),pix)
        rich.connect("paste-clipboard",paste_image)
        rich.emit("paste-clipboard")
        wait(lambda:buf.get_char_count()==1,"rich text inline image")
        inserted = buf.get_start_iter().get_pixbuf()
        assert inserted and not contents(rich)
        png = inserted.save_to_bufferv("png",[],[])[1]
        (out/"embedded.png").write_bytes(png)
        actual = Image.open(io.BytesIO(png)).convert("RGB")
        expected = Image.open(home/"expected.png").convert("RGB")
        assert actual.size==expected.size and actual.width==516 and actual.height>182, actual.size
        assert actual.getpixel((42,42))==(20,60,90) and actual.getpixel((294,42))!=(20,60,90)
        assert actual.getpixel((62,76))==actual.getpixel((314,76))==(202,36,48)
        assert actual.tobytes()==expected.tobytes(), "sheet differed from labelled fixture"
        count = actual.width*actual.height
    assert sender.poll() is None and sender.pid!=os.getpid()
    return (f"{native} sender={sender.pid} GTK={os.getpid()} plain={len(plain_text)} "
            f"rich text={text} inline RGB pixels={count} dates, note, "
            +("no difference" if not image else "left baseline, right retake and both cover marks"))


def seat(case,out):
    backend,mode = case.split("-")
    home = Path.home()
    assert home.parent==Path(os.environ["RUNNER_TEMP"]) and home.name.startswith("flypin-feedback-")
    assert "xvfb-run." in os.environ["XAUTHORITY"] and os.environ["DISPLAY"].startswith(":")
    weston = sender = None
    try:
        if backend=="wayland":
            socket = "flypin-feedback"
            weston = sp.Popen(["weston","--backend=x11-backend.so","--socket="+socket,"--no-config",
                               "--width=1600","--height=1000","--idle-time=0"])
            for _ in range(80):
                tree = sp.check_output(["xwininfo","-root","-tree"],text=True,timeout=3)
                win = re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s1600x1000[+-]",tree,re.M)
                if win and (home/socket).is_socket():
                    break
                time.sleep(.1)
            assert weston.poll() is None and win and (home/socket).is_socket()
            time.sleep(.6)
            # Xvfb has no window manager. Give keyboard focus to the nested
            # compositor, never to a particular Wayland client or user app.
            sp.run(["xdotool","windowfocus","--sync",win[0]],check=True,timeout=4)
            sp.run(["xdotool","mousemove","--window",win[0],"850","475"],check=True,timeout=3)
            os.environ.pop("DISPLAY")
            os.environ["WAYLAND_DISPLAY"] = socket
        sender = sp.Popen(["./FlyPin.Save"],env=dict(os.environ,FLYPIN_FEEDBACK_MODE=mode,
                          FLYPIN_FEEDBACK_RECEIVER_PID=str(os.getpid())))
        for _ in range(520):
            if sender.poll() is not None:
                raise RuntimeError("workbench exited before Copy")
            if (home/"ready").exists():
                break
            time.sleep(.05)
        owner = (home/"ready").read_text()
        assert owner==("Avalonia.X11" if backend=="x11" else "Avalonia.Wayland")+" "+str(sender.pid),owner
        result = receive(backend,mode,home,out,sender)
        (home/"pasted").touch()
        assert sender.wait(timeout=5)==0
        (out/"checks.txt").write_text("F05-23 "+case+" "+result+"\n",encoding="utf-8")
    finally:
        for child in (sender,weston):
            if child and child.poll() is None:
                child.terminate()
                child.wait(timeout=5)


def run(binary,cases):
    assert cases and len(set(cases))==len(cases) and set(cases)<=CASES
    failed = []
    for case in cases:
        out = Path("artifacts/parity/linux-feedback",case).resolve()
        out.mkdir(parents=True)
        with tempfile.TemporaryDirectory(prefix="flypin-feedback-",dir=os.environ["RUNNER_TEMP"]) as temp:
            backend = case.split("-")[0]
            app = Path(temp)/"FlyPin"
            shutil.copytree(binary,app,ignore=shutil.ignore_patterns("env"))
            env = dict(os.environ,HOME=temp,XDG_RUNTIME_DIR=temp,XDG_CONFIG_HOME=temp+"/config",
                       XDG_DATA_HOME=temp+"/data",XDG_CACHE_HOME=temp+"/cache",GTK_USE_PORTAL="0",
                       NO_AT_BRIDGE="1",GDK_BACKEND=backend,XDG_SESSION_TYPE=backend,LIBGL_ALWAYS_SOFTWARE="1")
            for key in ("DISPLAY","WAYLAND_DISPLAY","WAYLAND_SOCKET","DBUS_SESSION_BUS_ADDRESS","XDG_CURRENT_DESKTOP"):
                env.pop(key,None)
            command = ["xvfb-run","-a","-s","-screen 0 1800x1200x24 -dpi 96 -nolisten tcp",
                       "dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",case,out]
            with (out/"seat.log").open("wb") as log:
                try:
                    code = sp.run(command,env=env,cwd=app,stdout=log,stderr=sp.STDOUT,timeout=50).returncode
                except sp.TimeoutExpired:
                    code = "timeout"
            if code:
                detail = (out/"seat.log").read_text(errors="replace").splitlines()
                reasons = [s for s in detail if "Exception" in s or "Error:" in s or "clipboard Gdk" in s]
                detail = " / ".join(reasons)[:650]+" / "+" / ".join(
                    line for line in detail if "still attached" not in line)[-500:]
                print(f"::error title=Linux feedback::{case} exit={code} {detail}")
                failed.append(case)
            else:
                print("::notice title=Linux feedback::"+(out/"checks.txt").read_text(encoding="utf-8").strip())
    return bool(failed)


if __name__=="__main__":
    if not (__debug__ and sys.platform=="linux" and os.geteuid() and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"):
        sys.exit("Requires a private GitHub-hosted Linux desktop")
    if sys.argv[1]=="--seat":
        assert sys.argv[2] in CASES
        seat(sys.argv[2],Path(sys.argv[3]))
    else:
        sys.exit(run(Path(sys.argv[1]).resolve(strict=True),sys.argv[2:]))

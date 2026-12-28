"""Run only on the disposable Weston seat, with a synthetic screenshot portal."""
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
from zipfile import ZipFile
from xml.etree import ElementTree as ET

from gi.repository import Gio, GLib
from PIL import Image

assert os.geteuid() != 0 and not os.getenv("DISPLAY")
assert os.getenv("WAYLAND_DISPLAY") == "wayland-flypin" and os.getenv("GITHUB_ACTIONS") == "true"
host = os.environ["FLYPIN_POINTER_HOST"]
assert host.startswith(":") and host[1:].isdigit()
bus = Gio.bus_get_sync(Gio.BusType.SESSION)
name = "org.freedesktop.portal.Desktop"
root = "/org/freedesktop/portal/desktop"
owner, = bus.call_sync("org.freedesktop.DBus","/org/freedesktop/DBus","org.freedesktop.DBus",
                       "RequestName",GLib.Variant("(su)",(name,4)),None,0,3000,None).unpack()
assert owner == 1
node = Gio.DBusNodeInfo.new_for_xml("""<node>
<interface name="org.freedesktop.portal.Screenshot"><method name="Screenshot">
<arg type="s" direction="in"/><arg type="a{sv}" direction="in"/><arg type="o" direction="out"/>
</method></interface></node>""")
calls = []


def receive(conn,sender,obj,interface,method,args,reply):
    _, options = args.unpack()
    calls.append(options["interactive"])
    request = root+"/request/"+sender[1:].replace(".","_")+"/"+options["handle_token"]
    reply.return_value(GLib.Variant("(o)",(request,)))
    response = (0,{"uri":GLib.Variant("s",source.as_uri())}) if len(calls) in (1,3,5,6,8,9) else (1,{})
    conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",GLib.Variant("(ua{sv})",response))


def wait(condition):
    end = time.monotonic()+15
    while not condition():
        assert app.poll() is None and time.monotonic() < end,calls
        GLib.MainContext.default().iteration(False)
        time.sleep(.015)


def press(key):
    sp.run(["xdotool","key","--delay","75",key],env=dict(os.environ,DISPLAY=host),check=True,timeout=5)


def focus(x,y):
    sp.run(["xdotool","mousemove",str(x),str(y),"click","1","mousemove","550","320"],env=dict(os.environ,DISPLAY=host),check=True,timeout=5)
    time.sleep(.2)


bus.register_object(root,node.interfaces[0],receive)
with tempfile.TemporaryDirectory(prefix="FlyPin 命令 ") as location:
    folder = Path(location)
    exe = folder/"app"/"FlyPin.Save"
    shutil.copytree(sys.argv[1],exe.parent,ignore=shutil.ignore_patterns("env"))
    archive = exe.parent/"env/data/history"
    source = folder/"授权截图.png"
    image = Image.new("RGB",(360,180),"#8833aa")
    image.paste("#22bb44",(40,20,115,90))
    image.save(source)
    app = sp.Popen([exe,"--capture-copy"],cwd=exe.parent)
    try:
        wait(lambda:len(calls)==1)
        time.sleep(1.5)
        press("Return")
        wait(lambda:list(archive.glob("*.flypin")))
        path, = archive.glob("*.flypin")
        with ZipFile(path) as z:
            anchor = ET.fromstring(z.read("review.xml")).find("Anchor")
            assert anchor.findtext("CaptureSource") == "portal" and anchor.find("Area") is None
            for box in ("Display", "Frame", "Selection"):
                assert tuple(int(anchor.findtext(f"{box}/{k}")) for k in ("X","Y","Width","Height")) == (0,0,*image.size)
            print("PASS portal history uses image-local pixel coordinates")
            decoded = Image.open(io.BytesIO(z.read("baseline.png"))).convert("RGB")
            assert decoded.size == image.size and decoded.tobytes() == image.tobytes()
        time.sleep(.8)
        print("PASS cold --capture-copy, authorized frame matches archive")
        sp.run([exe,"--capture-custom"],check=True,timeout=8)
        time.sleep(.8)
        press("ctrl+a")
        press("0")
        press("Return")
        wait(lambda:len(calls)==2)
        time.sleep(.7)
        assert list(archive.glob("*.flypin")) == [path] and calls == [True,True]
        print("PASS forwarded --capture-custom, denial leaves prior archive intact")
        # Focus a separate native Wayland application before reading the selection.
        def clipboard_matches(image):
            data = sp.check_output(["/usr/bin/python3","-c","""
import gi, sys, time
gi.require_version("Gtk","3.0")
gi.require_version("Gdk","3.0")
from gi.repository import Gtk, Gdk, GLib
assert "Wayland" in Gdk.Display.get_default().__gtype__.name
w = Gtk.Window()
w.set_default_size(480,320)
w.show_all()
stop = time.monotonic()+4
while not w.is_active() and time.monotonic()<stop:
    GLib.MainContext.default().iteration(False)
    time.sleep(.02)
assert w.is_active()
png = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).wait_for_image()
assert png
sys.stdout.buffer.write(png.save_to_bufferv("png",[],[])[1])
"""],timeout=10)
            paste = Image.open(io.BytesIO(data)).convert("RGB")
            assert paste.size == image.size and paste.tobytes() == image.tobytes()
        clipboard_matches(image)
        print("PASS GTK Wayland clipboard matches every authorized pixel after denial")
        blocker = exe.parent/"blocker"
        blocker.write_bytes(b"original")
        (archive.parent/"settings.xml").write_text(
            "<Preferences><QuickFolder>blocker</QuickFolder><QuickName>retry.png</QuickName></Preferences>")
        sp.run([exe,"--capture"],check=True,timeout=8)
        wait(lambda:len(calls)==3)
        time.sleep(1.2)
        press("ctrl+shift+s")
        wait(lambda:len(list(archive.glob("*.flypin")))==2)
        time.sleep(.9)
        from PIL import ImageGrab
        # Weston restores the previous surface asynchronously after GTK exits.
        # Compare the client area, excluding the compositor's clock and panel.
        def desktop():
            return ImageGrab.grab(xdisplay=host).crop((0,36,1200,700)).tobytes()
        before = desktop()
        # Keep the parent error open while its nested settings window owns F1.
        history = {p: p.read_bytes() for p in archive.glob("*.flypin")}
        press("ctrl+e")
        time.sleep(.8)
        assert desktop() != before
        press("Return")  # The file-as-directory value must fail validation.
        time.sleep(.5)
        settings_frame = Image.new("RGB",(488,224),"#765ec7")
        settings_frame.paste("#f9c129",(28,30,197,160))
        source = folder/"快速保存设置.png"
        settings_frame.save(source)
        press("F1")
        wait(lambda:len(calls)==4)
        time.sleep(.7)
        press("F1")
        wait(lambda:len(calls)==5)
        time.sleep(1.1)
        press("Escape")
        time.sleep(.8)
        clipboard_matches(image)
        time.sleep(.8)
        print("PASS nested F1 denial and picker cancel preserve the previous clipboard")
        sp.run([exe,"--capture"],check=True,timeout=8)
        wait(lambda:len(calls)==6)
        time.sleep(1.1)
        press("Return")
        time.sleep(.8)
        clipboard_matches(settings_frame)
        time.sleep(.8)
        assert not (archive.parent/"quick-save.json").exists()
        assert blocker.read_bytes()==b"original"
        print("PASS forwarded capture copies the authorized settings frame to GTK")
        focus(680,107)
        press("Escape")
        time.sleep(.8)
        focus(220,396)
        assert desktop()==before
        press("F1")
        wait(lambda:len(calls)==7)
        time.sleep(.8)
        assert blocker.read_bytes()==b"original"
        # The synthetic error frame is distinct from the user's pending image.
        source = folder/"弹窗.png"
        error_frame = Image.new("RGB",(512,220),"#cf7444")
        error_frame.paste("#153148",(34,45,170,189))
        error_frame.save(source)
        sp.run([exe,"--capture"],check=True,timeout=8)
        wait(lambda:len(calls)==8)
        time.sleep(1.2)
        press("Return")
        time.sleep(.8)
        assert len(list(archive.glob("*.flypin")))==2
        assert calls == [True]*8
        before = desktop()
        clipboard_matches(error_frame)
        time.sleep(.6)
        wait(lambda:desktop() == before)
        print("PASS GTK reads diagnostic before retry and FlyPin dialog returns unchanged")
        focus(220,396)
        press("F1")
        wait(lambda:len(calls)==9)
        time.sleep(1.1)
        press("Return")
        time.sleep(.8)
        clipboard_matches(error_frame)
        time.sleep(.8)
        wait(lambda:desktop()==before)
        assert calls == [True]*9
        assert {p:p.read_bytes() for p in archive.glob("*.flypin")} == history
        print("PASS closing settings restores parent F1, original error and unchanged history")
        blocker.rename(exe.parent/"original")
        blocker.mkdir()
        time.sleep(.6)
        press("Return")
        wait(lambda:(blocker/"retry.png").exists())
        saved = Image.open(blocker/"retry.png").convert("RGB")
        assert saved.size == image.size and saved.tobytes() == image.tobytes()
        clipboard_matches(error_frame)
        print("PASS quick error survives portal denial, second portal frame reaches GTK without archiving")
        print("PASS retry writes the original selection instead of the diagnostic frame")
    finally:
        app.terminate()
        app.wait(timeout=8)

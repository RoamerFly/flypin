"""Drive the GTK folder chooser after a previous export directory disappears."""
import os
from pathlib import Path
import subprocess as sp
import time
import xml.etree.ElementTree as ET
from PIL import Image
import office_x11 as ui

os.environ["GDK_BACKEND"] = "x11"
home = ui.launch()
# Only import GTK after launch has created the private X server.
import gi
gi.require_version("Gtk","3.0")
from gi.repository import Gtk, Gdk
sample = home/"sample.png"
Image.new("RGB",(123,87),"teal").save(sample)
data = Path.cwd()/"env/data"
config = data/"image-save.xml"
missing = home/"旧位置"
target = data/"新目录"
target.mkdir()
original = f"""<ImageSaveHistory>
<LastFolder>{missing}</LastFolder><LastFormat>.jpg</LastFormat>
<Recent><string>{missing}</string></Recent>
<Favorites><string>{missing}</string></Favorites>
</ImageSaveHistory>""".encode()
config.write_bytes(original)


def focus(handle):
    ui.x.XSetInputFocus(ui.d,handle,2,0)
    ui.flush(.3)


def keys(*names):
    for name in names:
        codes = [ui.x.XKeysymToKeycode(ui.d,ui.x.XStringToKeysym(key.encode()))
                 for key in name.replace("ctrl","Control_L").split("+")]
        assert all(codes)
        for code in codes:
            ui.xt.XTestFakeKeyEvent(ui.d,code,1,0)
        for code in reversed(codes):
            ui.xt.XTestFakeKeyEvent(ui.d,code,0,0)
        ui.flush(.1)
    for _ in range(35):
        while Gtk.events_pending():
            Gtk.main_iteration_do(False)
        time.sleep(.01)
    ui.flush(.35)


with sp.Popen(["./FlyPin.Save",sample]) as app:
    try:
        editor,w,h,x,y = ui.window("保存图片")
        ui.flush(.8)
        focus(editor)

        def browse():
            ui.click(x+w-265,y+h-95)
            dialog,*_ = ui.window("选择新目录")
            focus(dialog)
            return dialog

        browse()
        keys("Escape")
        focus(editor)
        assert config.read_bytes()==original and not list(data.glob("*.bak"))
        print("PASS cancelled chooser kept original history")
        ui.click(x+w-210,y+160)
        keys("Down","Return")
        dialog = browse()
        # GTK starts in Recent, where Ctrl+L cannot commit a folder. Start at Home.
        keys("Alt_L+Home")
        ui.flush(.55)
        keys("ctrl+l")
        clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        clipboard.set_text(str(target),-1)
        keys("ctrl+a","ctrl+v")
        ui.flush(.6)
        keys("Return")
        ui.flush(.7)
        state = sp.run(["xwininfo","-id",str(dialog)],capture_output=True,text=True,timeout=5)
        if config.read_bytes()==original and state.returncode==0 and "IsViewable" in state.stdout:
            _,dw,dh,dx,dy = ui.window("选择新目录")
            ui.click(dx+dw-50,dy+dh-23)
        for _ in range(40):
            if config.read_bytes()!=original:
                break
            time.sleep(.1)
        xml = ET.parse(config)
        for key in ("LastFolder","Recent/string","Favorites/string"):
            assert xml.findtext(key)=="env/data/新目录",xml.findtext(key)
        backup, = data.glob("image-save.xml.*.bak")
        assert backup.read_bytes()==original and not missing.exists()
        focus(editor)
        ui.click(x+w-145,y+h-42)
        ui.flush(.6)
        saved, = target.glob("FlyPin_*.jpg")
        with Image.open(saved) as img:
            img.load()
            assert img.size==(123,87) and img.format=="JPEG"
        print("PASS chooser relink, backup and JPEG export")
    finally:
        app.terminate()


with sp.Popen(["./FlyPin.Save",sample]) as app:
    try:
        editor,w,h,x,y = ui.window("保存图片")
        ui.flush(1.2)
        focus(editor)
        ui.click(x+w-145,y+h-42)
        for _ in range(50):
            if len(list(target.glob("FlyPin_*.jpg")))==2:
                break
            time.sleep(.1)
        photos = list(target.glob("FlyPin_*.jpg"))
        assert len(photos)==2 and not missing.exists() and backup.read_bytes()==original
        for photo in photos:
            with Image.open(photo) as img:
                img.load()
                assert img.size==(123,87) and img.format=="JPEG"
                assert all(abs(a-b)<=4 for a,b in zip(img.getpixel((50,35)),(0,128,128)))
        print("PASS reopened editor saved again to relocated folder")
        # A distinct edited directory rules out GTK simply recalling its last visit.
        other=data/"手动指定 目录 #1 %23"
        other.mkdir()
        before=config.read_bytes()
        ui.click(x+w-240,y+115)
        clipboard.set_text(str(other),-1)
        keys("ctrl+a","ctrl+v")
        # Observe only this test's private D-Bus. A cancelled selection
        # could otherwise leave the typed path in place and mask a failure.
        trace = home/"picker.log"
        with trace.open("w") as log, sp.Popen([
            "stdbuf","-oL","dbus-monitor","--session",
            "interface='org.freedesktop.portal.FileChooser',member='OpenFile'",
            "interface='org.freedesktop.portal.Request',member='Response'"
        ],stdout=log) as monitor:
            try:
                ui.flush(.3)
                ui.click(x+w-56,y+115)
                dialog,dw,dh,dx,dy = ui.window("选择保存目录")
                focus(dialog)
                ui.flush(.8)
                ui.click(dx+dw-50,dy+dh-23)
                ui.flush(.7)
                calls=trace.read_text()
                assert calls.count("member=OpenFile")==1 and calls.count("member=Response")==1,calls[-1000:]
                response=calls.split("member=Response",1)[1]
                assert response.lstrip().startswith("uint32 0") and other.as_uri() in response,response
                print("PASS X11 portal returned typed directory without navigation")
            finally:
                monitor.terminate()
        state = sp.run(["xwininfo","-id",str(dialog)],capture_output=True,text=True,timeout=5)
        assert state.returncode!=0 or "IsViewable" not in state.stdout
        focus(editor)
        assert config.read_bytes()==before
        ui.click(x+w-145,y+h-42)
        ui.flush(.8)
        print("GTK saved in",ET.parse(config).findtext("LastFolder"))
        saved,=other.glob("FlyPin_*.jpg")
        assert ET.parse(config).findtext("LastFolder")=="env/data/手动指定 目录 #1 %23"
        print("PASS GTK started in edited directory and preserved history until export")
        with Image.open(saved) as img:
            assert img.format=="JPEG" and img.size==(123,87)
            assert all(abs(a-b)<=4 for a,b in zip(img.getpixel((50,35)),(0,128,128)))
        assert ET.parse(config).findtext("Favorites/string")=="env/data/新目录"
        assert backup.read_bytes()==original and not missing.exists()
    finally:
        app.terminate()

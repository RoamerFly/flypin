"""Real save buttons under directory permission changes and stale independent editors."""
import contextlib
import os
from pathlib import Path
import subprocess as sp
import time
import xml.etree.ElementTree as ET
from PIL import Image
import office_x11 as ui

home = ui.launch()
assert os.geteuid()!=0, "Run as a normal user"
data = Path.cwd()/"env/data"
config = data/"image-save.xml"
sample = home/"输入.png"
Image.new("RGB",(127,83),(18,90,150)).save(sample)
original = sample.read_bytes()
out = home/"导出"
out.mkdir()
other = home/"另一个位置"
other.mkdir()
baseline = f"<ImageSaveHistory><LastFolder>{out}</LastFolder></ImageSaveHistory>".encode()
config.write_bytes(baseline)


@contextlib.contextmanager
def editor():
    with sp.Popen(["./FlyPin.Save",sample],cwd=Path.cwd()) as app:
        try:
            for _ in range(100):
                handles = sp.run(["xdotool","search","--onlyvisible","--pid",str(app.pid),"--name","保存图片"],
                                 capture_output=True,text=True).stdout.split()
                if handles:
                    break
                assert app.poll() is None
                time.sleep(.12)
            assert len(handles)==1,handles
            ui.flush(.7)

            def activate():
                sp.run(["xdotool","windowraise",handles[0],"windowfocus",handles[0]],check=True)
                ui.flush(.25)
                xid,w,h,x,y = ui.window("保存图片")
                assert xid==int(handles[0])
                return w,h,x,y

            yield activate
        finally:
            app.terminate()


def save(activate):
    w,h,x,y = activate()
    ui.click(x+w-145,y+h-42)
    ui.flush(.5)


def favorite(activate):
    w,h,x,y = activate()
    ui.click(x+w-62,y+160)
    ui.flush(.35)


def path(activate,folder):
    w,h,x,y = activate()
    ui.click(x+w-235,y+115)
    sp.run(["xclip","-selection","clipboard","-i"],input=str(folder).encode(),check=True)
    sp.run(["xdotool","key","--delay","80","ctrl+a","ctrl+v"],check=True)
    ui.flush(.4)


def image(folder):
    result, = folder.glob("FlyPin_*.png")
    with Image.open(result) as saved:
        saved.load()
        assert saved.size==(127,83) and saved.convert("RGB").getpixel((53,28))==(18,90,150)
    assert not list(folder.glob("*.tmp"))
    return result.read_bytes()


with editor() as first:
    out.chmod(0o555)
    try:
        save(first)
        assert not list(out.iterdir()) and config.read_bytes()==baseline
    finally:
        out.chmod(0o755)
    data.chmod(0o555)
    try:
        favorite(first)
        save(first)
        exported = image(out)
        assert config.read_bytes()==baseline and not list(data.glob("*.tmp"))
    finally:
        data.chmod(0o755)
    print("PASS read-only export rejected, writable retry and image survives read-only profile")
    with editor() as second:
        favorite(first)
        assert ET.parse(config).findtext("Favorites/string")==str(out)
        path(second,other)
        favorite(second)
        save(second)
        image(other)
        doc = ET.parse(config)
        assert [p.text for p in doc.findall("Favorites/string")]==[str(other),str(out)]
        assert doc.findtext("LastFolder")==str(other)
        favorite(first)
        doc = ET.parse(config)
        assert [p.text for p in doc.findall("Favorites/string")]==[str(other)]
        assert doc.findtext("LastFolder")==doc.findtext("Recent/string")==str(other)
        assert image(out)==exported and sample.read_bytes()==original
        print("PASS two stale editors kept both favorites, removal and latest export location")

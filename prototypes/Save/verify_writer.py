"""Drive the actual LibreOffice Writer wheel and the packaged FlyPin toolbar under Xvfb."""
from collections import Counter
import ctypes as c
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from PIL import Image, ImageChops


natural = os.getenv("FLYPIN_WRITER_LAYOUT") == "natural"


def document(path):
    lines = []
    for i in range(240):
        text = f"Site {i+1:03}    Unit {i*1777%9127:04}    Reading {i*23%101:03}    Ref {i*911%3319:04}    Batch {i*657%931:03}"
        style = "" if natural else ' text:style-name="Row"'
        lines.append(f'<text:p{style}>{text}</text:p>')
    path.write_text("""<?xml version="1.0" encoding="UTF-8"?>
<office:document xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
 xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0"
 xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"
 xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
 office:mimetype="application/vnd.oasis.opendocument.text" office:version="1.3">
 <office:automatic-styles>
   <style:style style:name="Row" style:family="paragraph">
     <style:paragraph-properties fo:line-height="18pt"/>
   </style:style>
   <style:page-layout style:name="pm"><style:page-layout-properties fo:page-width="21cm"
     fo:page-height="56cm" fo:margin="1.5cm"/></style:page-layout>
 </office:automatic-styles>
 <office:master-styles>
   <style:master-page style:name="Standard" style:page-layout-name="pm"/>
 </office:master-styles>
 <office:body><office:text>""" + "".join(lines) + "</office:text></office:body></office:document>")


if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory(prefix="flypin-writer-") as location:
        home = Path(location)
        app = home/"测试 app"
        shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("env"))
        data = app/"env/data"
        data.mkdir(parents=True)
        (data/"image-save.xml").write_text(f"<ImageSaveHistory><LastFolder>{app}</LastFolder></ImageSaveHistory>")
        document(home/"inspections.fodt")
        env = dict(os.environ, HOME=location, PYTHONPATH=str(Path(Image.__file__).parents[1]), XDG_CONFIG_HOME=str(home/"config"),
                   XDG_CACHE_HOME=str(home/"cache"), SAL_USE_VCLPLUGIN="gen", XDG_SESSION_TYPE="x11")
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run","-a","-s","-dpi 96 -screen 0 1440x1600x24 -nolisten tcp",
                "dbus-run-session","--",sys.executable,"-Bu",str(Path(__file__).resolve()),"--child",location],
               env=env,cwd=app,timeout=100,check=True)
    sys.exit()
if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"测试 app":
    sys.exit("Expected a self-contained linux-x64 desktop directory")

home = Path(sys.argv[2])
x = c.CDLL("libX11.so.6")
xt = c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype = c.c_void_p
d = c.c_void_p(x.XOpenDisplay(None))


def flush(delay=.12):
    x.XSync(d,0)
    time.sleep(delay)


def window(title):
    for _ in range(100):
        listing = sp.check_output(["xwininfo","-root","-tree"]).decode()
        for line in listing.splitlines():
            if title not in line:
                continue
            xid = int(line.split()[0],16)
            if "IsViewable" not in sp.check_output(["xwininfo","-id",str(xid)]).decode():
                continue
            print(line.strip())
            return xid,*map(int,re.findall(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line)[0])
        time.sleep(.12)
    raise TimeoutError((title,listing[:1200]))


def move(a,b):
    xt.XTestFakeMotionEvent(d,0,a,b,0)
    flush()


def button(n,state):
    xt.XTestFakeButtonEvent(d,n,state,0)
    flush(.08)


def click(a,b):
    move(a,b)
    button(1,1)
    button(1,0)


left,top,width,height = 250,364,550,400


def grab(h):
    pixels = sp.check_output(["ffmpeg","-nostdin","-v","error","-f","x11grab","-draw_mouse","0",
        "-video_size",f"{width}x{h}","-i",f"{os.environ['DISPLAY']}+{left},{top}",
        "-frames:v","1","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=10)
    return Image.frombytes("RGB",(width,h),pixels)


def rows(image):
    # Writer can snap a baseline to a different device pixel after scrolling.
    # Require every full printed line to match its original RGB bytes, including
    # antialiasing, and check its ordinal and vertical position independently.
    raw = image.convert("L").tobytes()
    start = None
    for y in range(image.height):
        ink = min(raw[y*width:(y+1)*width]) < 125
        if ink and start is None:
            start = y
        elif not ink and start is not None:
            if start > 0:
                yield start,image.crop((0,start,width,y)).tobytes()
            start = None


def test():
    writer,*_ = window("libreoffice-writer")
    x.XMoveResizeWindow(d,writer,0,0,1380,1510)
    x.XSetInputFocus(d,writer,2,0)
    move(1200,1350)
    flush(1.2)
    window("libreoffice-writer")
    def stable_view(h):
        # X11 may expose an incomplete repaint immediately after the editor
        # closes. Wait for Writer to present the same view twice before a run.
        x.XSetInputFocus(d,writer,2,0)
        move(1200,1350)
        flush(.45)
        previous = grab(h)
        for _ in range(8):
            current = grab(h)
            if current.tobytes()==previous.tobytes():
                return current
            previous = current
        raise TimeoutError("Writer did not finish repainting")

    reference = stable_view(1000)
    assert len(reference.getcolors(500000))>10, "no text in Writer"
    labels = list(rows(reference))
    index = {line:(i,y) for i,(y,line) in enumerate(labels)}
    print("lines",len(index),len(labels),[y for y,_ in labels][:12])
    assert len(index)==len(labels)>25

    def row_offset(image):
        matches = []
        for y,line in rows(image):
            assert line in index, ("unexpected Writer row",y,image.size)
            i,top = index[line]
            matches.append((i,top-y))
        assert len(matches)>10
        order, shifts = zip(*matches)
        assert all(a+1==b for a,b in zip(order,order[1:])),order
        delta = Counter(shifts).most_common(1)[0][0]
        assert max(abs(v-delta) for v in shifts)<=1, shifts
        return delta

    def locate(current):
        if natural:
            return row_offset(current)
        pixels = current.tobytes()
        raw = reference.tobytes()
        offset = raw.find(pixels)
        assert offset>=0 and offset%(width*3)==0 and raw.rfind(pixels)==offset, offset
        return offset//(width*3)

    cases = [("resume", [5]*4+[4,5]), ("up", [4]*3), ("trim", [5]*10+[4,4])]
    end = 0
    for mode, wheels in cases:
        start = locate(stable_view(height))
        assert start==end, ("Writer moved between runs",end,start)
        offsets = [start]
        old = set(Path.cwd().glob("FlyPin_*.png"))
        with sp.Popen(["./FlyPin.Save"]) as app:
            try:
                editor,w,h,a,b = window("保存图片")
                x.XSetInputFocus(d,editor,2,0)
                flush(.55)
                click(a+w-521,b+h-41)
                window("选择截图区域")
                flush(.6)
                move(left+width,top+height)
                button(1,1)
                move(left,top)
                button(1,0)
                _,bw,bh,bx,by = window("FlyPin 滚动截图")
                if mode=="trim":
                    click(bx+274,by+bh//2)
                x.XSetInputFocus(d,writer,2,0)
                move(left+width//2,top+height//2)
                flush(.6)
                for wheel in wheels:
                    button(wheel,1)
                    button(wheel,0)
                    flush(.7)
                    offsets.append(locate(grab(height)))
                    print("Writer wheel",mode,offsets)
                    assert (offsets[-1]-offsets[-2]) * (1 if wheel==5 else -1)>0
                end = offsets[-1]
                click(bx+bw-42,by+bh//2)
                _,w,h,a,b = window("保存图片")
                flush(.6)
                click(a+w-150,b+h-44)
                flush(.6)
                saved, = set(Path.cwd().glob("FlyPin_*.png")) - old
                result = Image.open(saved).convert("RGB")
                last = offsets[-1] if mode=="trim" else max(offsets)
                expected = reference.crop((0,min(offsets),width,height+last))
                if natural:
                    start = row_offset(result)
                    assert abs(start-min(offsets))<=1 and abs(start+result.height-last-height)<=1, (start,offsets,result.size)
                    print("PASS Writer natural spacing, contiguous exact text rows",mode,result.size,len(list(rows(result))))
                    continue
                assert result.size==expected.size,(result.size,expected.size)
                diff = ImageChops.difference(expected,result).getbbox()
                assert not diff,diff
                print("PASS Writer real wheel, pixel exact PNG",mode,result.size)
            finally:
                app.terminate()


print(sp.check_output(["libreoffice","--version"]).decode().strip())
with sp.Popen(["libreoffice","-env:UserInstallation="+(home/"private").as_uri(),
               "--norestore","--nofirststartwizard","--nologo","--writer",home/"inspections.fodt"]) as office:
    try:
        test()
    finally:
        office.terminate()

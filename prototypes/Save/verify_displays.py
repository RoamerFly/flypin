"""Exercise two logical monitors and the user-facing selection controls in private Xvfb."""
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

if len(sys.argv) in (2,3) and sys.argv[1]!="--child":
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"测试 app"
        shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
        data = app/"env/data"
        data.mkdir(parents=True)
        (data/"global-f1").write_text("1")
        (data/"image-save.xml").write_text(f"<ImageSaveHistory><LastFolder>{app}</LastFolder></ImageSaveHistory>")
        env = dict(os.environ,XDG_SESSION_TYPE="x11")
        env.pop("WAYLAND_DISPLAY",None)
        env.pop("FLYPIN_XVFB_TEST",None)
        if len(sys.argv)==3:
            shutil.copytree(Path(sys.argv[1])/"env/recorder",app/"env/recorder")
            (app/"env/bin").mkdir()
            shutil.copy2(sys.argv[2],app/"env/bin/ffmpeg")
            env["PULSE_SERVER"]="unix:/nonexistent/flypin-pulse"
        sp.run(["xvfb-run","-a","-s","-screen 0 2800x900x24 -noreset -nolisten tcp",
            "dbus-run-session","--",sys.executable,"-Bu",str(Path(__file__).resolve()),"--child",tmp],
            env=env,cwd=app,check=True,timeout=90)
    sys.exit()
if len(sys.argv)!=3 or sys.argv[1]!="--child" or Path.cwd()!=Path(sys.argv[2])/"测试 app":
    sys.exit("Pass a self-contained linux-x64 application directory")

x=c.CDLL("libX11.so.6")
t=c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
root=x.XDefaultRootWindow(d)


def flush(delay=.11):
    x.XSync(d,0)
    time.sleep(delay)


def key(symbol):
    for state in (1,0):
        t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,symbol),state,0)
    flush()


def move(a,b):
    t.XTestFakeMotionEvent(d,0,a,b,0)
    flush()


def drag(a,b,u,v):
    move(a,b)
    t.XTestFakeButtonEvent(d,1,1,0)
    flush()
    move(u,v)
    t.XTestFakeButtonEvent(d,1,0,0)
    flush()


def window(title, bounds=None, previous=None):
    for _ in range(85):
        assert app.poll() is None
        listing = sp.check_output(["xwininfo","-root","-tree"]).decode()
        for line in listing.splitlines():
            if title not in line:
                continue
            handle = int(line.split()[0],16)
            if handle==previous or "IsViewable" not in sp.check_output(["xwininfo","-id",str(handle)]).decode():
                continue
            rect = tuple(map(int,re.findall(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line)[0]))
            if bounds and rect!=bounds:
                continue
            x.XSetInputFocus(d,handle,2,0)
            flush(.35)
            print("active",title,rect)
            return handle,rect
        time.sleep(.1)
    raise TimeoutError((title,bounds,listing[:1200]))


def start(a,b,bounds):
    _,(ew,eh,ex,ey)=window("保存图片")
    assert ex>=0 and ey>=0 and ex+ew<=2800 and ey+eh<=900,(ew,eh,ex,ey)
    move(a,b)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    return window("选择截图区域",bounds)[0]


def save(expected):
    _,(w,h,a,b)=window("保存图片")
    old = set(Path.cwd().glob("FlyPin_*.png"))
    scale=h/660
    u,v=a+w-round(150*scale),b+h-round(44*scale)
    drag(u,v,u,v)
    flush(.7)
    saved,=set(Path.cwd().glob("FlyPin_*.png"))-old
    with Image.open(saved) as result:
        assert result.size==expected.size,(result.size,expected.size)
        assert result.convert("RGBA").getchannel("A").getextrema()==(255,255)
        diff=ImageChops.difference(result.convert("RGB"),expected).getbbox()
        assert diff is None,diff
        print("PASS saved exact monitor pixels",result.size)
    # A cancelled selection preserves the stem. Archive each checked PNG so
    # the next save independently proves that the old image survived.
    saved.rename("checked-"+str(time.monotonic_ns())+".png")


def tile(a,b,w,h,rgb):
    panel=x.XCreateSimpleWindow(d,root,a,b,w,h,0,0,int(rgb,16))
    x.XMapWindow(d,panel)
    reference.paste("#"+rgb,(a,b,a+w,b+h))
    return panel


def secondary_tools():
    # The editor starts on the left display. Select scroll capture there,
    # switch with Tab and verify the right display's absolute coordinates.
    a,b,w,h=1578,133,420,274
    panel=x.XCreateSimpleWindow(d,root,a,b,w,h,0,0,0)
    sheet=x.XCreateSimpleWindow(d,panel,0,0,w,520,0,0,0)
    result=Image.new("RGB",(w,520))
    for row in range(52):
        for col in range(7):
            color=(0x146849+row*1234567+col*323129+row*col*19231)&0xffffff
            cell=x.XCreateSimpleWindow(d,sheet,col*60,row*10,60,10,0,0,color)
            x.XMapWindow(d,cell)
            result.paste("#%06x"%color,(col*60,row*10,col*60+60,row*10+10))
    x.XMapWindow(d,sheet)
    x.XMapWindow(d,panel)
    flush()
    _,(ew,eh,l,top)=window("保存图片")
    u,v=l+ew-round(521*eh/660),top+eh-round(41*eh/660)
    drag(u,v,u,v)
    window("选择截图区域",left)
    key(0xff09)
    window("选择截图区域",right)
    drag(a+w,b+h,a,b)
    _,(bw,bh,bx,by)=window("FlyPin 滚动截图")
    assert bx>=1200 and by>=b+h
    if os.environ.get("AVALONIA_SCREEN_SCALE_FACTORS")=="1.25;1.5":
        assert (eh,bh)==(825,90),(eh,bh)
        print("PASS 125% editor and 150% secondary toolbar",ew,eh,bw,bh)
    for offset in [58,127,189,246]:
        x.XMoveWindow(d,sheet,0,-offset)
        flush(.85)
    u,v=bx+bw-round(42*bh/60),by+bh//2
    drag(u,v,u,v)
    save(result)
    x.XUnmapWindow(d,panel)
    flush()
    print("PASS Tab to secondary display and automatic 420x520 scroll capture")

    # Ctrl+Shift+R while the cursor is on the second display.
    window("保存图片")
    move(1850,380)
    for code in (0xffe3,0xffe1):
        t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),1,0)
    key(ord("r"))
    for code in (0xffe1,0xffe3):
        t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),0,0)
    flush()
    window("选择截图区域",right)
    drag(1770,500,1280,140)
    _,(bw,bh,bx,by)=window("FlyPin 区域录屏")
    assert bx>=1200 and by>=500
    for offset in [bw-round(189*bh/60),bw-round(54*bh/60)]:
        u,v=bx+offset,by+bh//2
        drag(u,v,u,v)
        flush(1.6)
    window("保存图片")
    movie,=Path.cwd().glob("FlyPin_*.mp4")
    raw=sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,"-pix_fmt","rgb24","-f","rawvideo","-"],timeout=20)
    stride=490*360*3
    assert len(raw)%stride==0 and len(raw)>=10*stride
    for start in range(0,len(raw),stride):
        frame=Image.frombytes("RGB",(490,360),raw[start:start+stride])
        for u,v in [(10,10),(80,40),(350,240),(440,328)]:
            expected=reference.getpixel((1280+u,140+v))
            assert max(abs(i-j) for i,j in zip(frame.getpixel((u,v)),expected))<14
    print("PASS secondary recording 490x360, checked colors in every frame",len(raw)//stride)


sp.check_call(["xrandr","--setmonitor","Left","1200/317x900/238+0+0","screen"])
sp.check_call(["xrandr","--setmonitor","Right","1600/423x900/238+1200+0","none"])
print(sp.check_output(["xrandr","--listactivemonitors"]).decode())
reference=Image.new("RGB",(2800,900))
bg=tile(0,0,1200,900,"2257aa")
tile(1200,0,1600,900,"21a760")
tile(1321,159,377,261,"ce407c")
tile(966,643,377,153,"fcb647")
flush()
left=(1200,900,0,0)
right=(1600,900,1200,0)
with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        start(2180,330,right)
        drag(1999,611,1277,102)
        save(reference.crop((1277,102,1999,611)))
        start(2010,300,right)
        key(0xff09)
        window("选择截图区域",left)
        key(0xff0d)
        save(reference.crop((0,0,1200,900)))
        previous=start(2450,230,right)
        key(ord("a"))
        window("选择截图区域",right,previous)
        # 2800x900 shown inside 1600x900 at a scale of 4/7.
        drag(2400,650,1600,250)
        save(reference.crop((700,100,2100,800)))
        start(140,340,left)
        sp.check_call(["xrandr","--delmonitor","Right"])
        sp.check_call(["xrandr","--delmonitor","Left"])
        key(0xff09)
        save(reference.crop((700,100,2100,800)))
        start(110,220,(2800,900,0,0))
        key(0xff0d)
        save(reference)
        print("PASS pointer monitor, Tab, spanning drag, monitor removal and retry")
        if Path("env/bin/ffmpeg").exists():
            sp.check_call(["xrandr","--setmonitor","Left","1200/317x900/238+0+0","screen"])
            sp.check_call(["xrandr","--setmonitor","Right","1600/423x900/238+1200+0","none"])
            secondary_tools()
    finally:
        app.terminate()

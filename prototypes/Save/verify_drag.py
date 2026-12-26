"""Exercise the real F1, Esc, drag and Save paths on a private Xvfb display."""
import ctypes as c
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path
from PIL import Image
if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "测试 app"
        shutil.copytree(sys.argv[1], dest, ignore=shutil.ignore_patterns("env"))
        env = os.environ.copy()
        env.pop("WAYLAND_DISPLAY", None)
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                "dbus-run-session", "--", sys.executable, str(Path(__file__).resolve()), "--child", tmp],
               cwd=dest, check=True, env=env, timeout=100)
    sys.exit(0)
if len(sys.argv) != 3 or sys.argv[1] != "--child" or Path.cwd() != Path(sys.argv[2]) / "测试 app":
    sys.exit("Pass the path to a linux-x64 self-contained publish directory")

x=c.CDLL("libX11.so.6")
t=c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
def flush():
    x.XSync(d,0)
    time.sleep(.12)
def window(title):
    started=time.monotonic()
    while time.monotonic()-started < 25:
        if p.poll() is not None:
            raise RuntimeError(f"Exited with {p.returncode} before showing {title}")
        listing=sp.check_output(['xwininfo','-root','-tree']).decode()
        for line in listing.splitlines():
            if title in line:
                xid=int(line.split()[0],16)
                if 'IsViewable' not in sp.check_output(['xwininfo','-id',str(xid)]).decode():continue
                # Ignore Avalonia's transient initial size before fullscreen layout.
                if title == '选择截图区域' and '1440x900+0+0' not in line:
                    continue
                print(f"{time.monotonic()-started:.2f}s {line}",flush=True)
                x.XSetInputFocus(d,xid,2,0)
                flush()
                return list(map(int,re.findall(r'(\d+)x(\d+)\+(-?\d+)\+(-?\d+)',line)[0]))
        time.sleep(.1)
    status=Path(f"/proc/{p.pid}/status").read_text().splitlines()
    raise TimeoutError(f"Waiting for {title}, {status[:4]}\n{listing}")
def key(code):
    for state in [1,0]: t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),state,0)
    flush()
def button(state):
    t.XTestFakeButtonEvent(d,1,state,0)
    flush()
def move(a,b):
    t.XTestFakeMotionEvent(d,0,a,b,0)
    flush()
root=x.XDefaultRootWindow(d)
bg=x.XCreateSimpleWindow(d,root,0,0,1440,900,0,0,0x21a760)
x.XMapWindow(d,bg)
flush()
out=Path.cwd()
data=out/'env/data'
data.mkdir(parents=True)
(data/'image-save.xml').write_text(f'<ImageSaveHistory><LastFolder>{out}</LastFolder></ImageSaveHistory>')
def shortcut():
    x.XSetInputFocus(d,bg,2,0)
    flush()
    sp.run(["./FlyPin.Save","--capture"], timeout=8, check=True)

def stop(p):
    p.terminate()
    p.wait(4)

p=sp.Popen(['./FlyPin.Save', '--capture'])
try:
    window('选择截图区域')
    shortcut()
    window('选择截图区域')
    key(0xff1b)
    window('保存图片')
    time.sleep(.6)
    assert p.poll() is None
finally:
    stop(p)
print("PASS shortcut cold start, duplicate and Escape", flush=True)
image=out/'初始 图片.png'
Image.new('RGB',(180,96),(121,32,254)).save(image)
p=sp.Popen(['./FlyPin.Save', str(image)])
try:
    window('保存图片')
    time.sleep(.6)
    shortcut()
    window('选择截图区域')
    key(0xff1b)
    w,h,a,b=window('保存图片')
    move(a+w-150,b+h-44)
    button(1)
    button(0)
    time.sleep(.5)
    previous=next(out.glob('FlyPin_*.png'))
    with Image.open(previous) as original:
        assert original.size==(180,96) and original.convert("RGB").getpixel((10,10))==(121,32,254)
    print("PASS background activation after restart preserves loaded file on cancel",flush=True)
    # A competing client holds F1. The first click must fail without
    # breaking the editor, and the next click after release must succeed.
    keycode=x.XKeysymToKeycode(d,0xffbe)
    x.XGrabKey(d,keycode,0,root,0,1,1)
    flush()
    move(a+w-260,b+36)
    button(1)
    button(0)
    x.XUngrabKey(d,keycode,0,root)
    flush()
    print("Checking X11 rebind after conflict",flush=True)
    # Enable global F1, move focus to another process and press the key.
    move(a+w-260,b+36)
    button(1)
    button(0)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    window('选择截图区域')
    key(0xff1b)
    window('保存图片')
    print('PASS X11 global F1 while another application has focus',flush=True)
    move(a+w-260,b+36)
    button(1)
    button(0)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    time.sleep(.8)
    window('保存图片')
    print('PASS X11 global release and local F1 fallback',flush=True)
    key(0xffbe)
    w,h,a,b=window('选择截图区域')
    move(a+w*3//4,b+h*3//4)
    button(1)
    move(a+w//4,b+h//4)
    button(0)
    w,h,a,b=window('保存图片')
    time.sleep(.5)
    move(a+w-150,b+h-44)
    button(1)
    button(0)
    time.sleep(.5)
    saved=next(path for path in out.glob('FlyPin_*.png') if path!=previous)
    im=Image.open(saved).convert("RGBA")
    print(saved,im.size,im.getpixel((20,20)))
    assert im.size==(720,450) and im.getpixel((20,20))==(33,167,96,255)
finally:
    stop(p)
print("PASS X11 F1 Escape reverse-drag save 720x450 RGBA")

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
if len(sys.argv) == 2 or (len(sys.argv) in (3, 4) and sys.argv[1] != '--child'):
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "测试 app"
        shutil.copytree(sys.argv[1], dest, ignore=shutil.ignore_patterns("env"))
        env = os.environ.copy()
        env.pop("WAYLAND_DISPLAY", None)
        env.pop("FLYPIN_XVFB_TEST", None)
        if len(sys.argv) >= 3:
            shutil.copytree(sys.argv[2], dest / "env/recorder")
            if len(sys.argv) == 4:
                (dest/"env/bin").mkdir()
                shutil.copy2(sys.argv[3], dest/"env/bin/ffmpeg")
                env["XDG_SESSION_TYPE"] = "x11"
                if not env.get("FLYPIN_BUNDLED_AUDIO"):
                    env.pop("FLYPIN_TOOLBAR_APP", None)
                    env["PULSE_SERVER"] = "unix:/nonexistent/flypin-pulse"
                for key in ("FLYPIN_XVFB_CAMERA", "FLYPIN_V4L2"):
                    env.pop(key, None)
            else:
                env["FLYPIN_XVFB_TEST"] = "1"
        sp.run(["xvfb-run", "-a", "-s", "-screen 0 1440x900x24 -nolisten tcp",
                "dbus-run-session", "--", sys.executable, str(Path(__file__).resolve()), "--child", tmp],
               cwd=dest, check=True, env=env, timeout=165)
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

if os.getenv("FLYPIN_XVFB_TEST") == "1" or Path("env/bin/ffmpeg").is_file():
    if os.getenv("FLYPIN_BUNDLED_AUDIO") == "1":
        assert os.getenv("FLYPIN_XVFB_TEST") is None and Path("env/bin/ffmpeg").is_file()
        assert os.environ["PULSE_SERVER"] == "unix:" + os.environ["FLYPIN_AUDIO_SESSION"] + "/run/pulse/native"
        assert sp.check_output(["pactl", "get-default-source"]).strip() == b"flypin_capture"
        try:
            sp.check_call(["pactl", "set-default-source", "flypin_test.monitor"])
            with tempfile.TemporaryDirectory() as failed:
                refused = sp.run(["env/recorder/FlyPin.Recording", failed, "False", "--x11", "--mic"],
                                 input=b"start\n", capture_output=True, timeout=10)
                assert refused.returncode == 3 and b"NO_MICROPHONE" in refused.stdout, refused
                assert not list(Path(failed).glob("*.mkv"))
        finally:
            sp.check_call(["pactl", "set-default-source", "flypin_capture"])
        print("PASS system monitor rejected as microphone", flush=True)
    # A contrasting border reveals capture outside the chosen odd-sized area.
    panel = x.XCreateSimpleWindow(d, root, 212, 156, 321, 161, 0, 0, 0x20c030)
    x.XMapWindow(d, panel)
    def color(rgb):
        x.XSetWindowBackground(d, panel, rgb)
        x.XClearWindow(d, panel)
        flush()
    def pick(full=False):
        window("保存图片")
        for code in (0xffe3, 0xffe1):
            t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, code), 1, 0)
        key(ord('r'))
        for code in (0xffe1, 0xffe3):
            t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, code), 0, 0)
        flush()
        window("选择截图区域")
        if full:
            key(0xff0d)
            return window("FlyPin 区域录屏")[2:]
        move(533, 317)
        button(1)
        move(212, 156)
        button(0)
        w,h,a,b = window("FlyPin 区域录屏")
        assert b >= 317 or b+h <= 156 or a >= 533 or a+w <= 212, (w,h,a,b)
        return a,b
    def click(offset):
        move(a+offset, b+30)
        button(1)
        button(0)
    p=sp.Popen(["./FlyPin.Save"])
    try:
        a,b=pick()
        key(0xff1b)
        window("保存图片")
        assert not list(out.glob(".FlyPin-*"))
        a,b=pick()
        click(325)
        time.sleep(1.4)
        click(325)
        time.sleep(.6)
        color(0xf00000)
        time.sleep(.6)
        color(0x2040dc)
        click(325)
        time.sleep(1.3)
        click(460)
        window("保存图片")
        movie, = out.glob("FlyPin_*.mp4")
        assert not list(out.glob(".FlyPin-*"))
        size = sp.check_output(["ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height", "-of", "csv=p=0", movie]).strip()
        assert size == b"322,162", size
        raw = sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,
            "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"])
        step = 322*162*3
        assert len(raw) % step == 0
        colors = []
        for offset in range(0, len(raw), step):
            frame = Image.frombytes("RGB",(322,162),raw[offset:offset+step])
            r,g,blue = frame.getpixel((160,80))
            assert r < 80 and max(blue,g) > 150, (r,g,blue)
            colors.append(g > blue)
            assert max(frame.getpixel((321,161))) < 90
        assert colors == sorted(colors, reverse=True) and min(colors.count(True),colors.count(False)) >= 10
        print("PASS recording toolbar cancel, reverse odd selection, pause, resume, save", len(colors), "frames")
        assert not sp.check_output(["ffprobe", "-v", "error", "-select_streams", "a",
                                    "-show_entries", "stream=index", "-of", "csv=p=0", movie]).strip()
        if os.getenv("FLYPIN_TOOLBAR_APP"):
            from verify_toolbar_audio import run
            for mode in range(0 if os.getenv('FLYPIN_XVFB_CAMERA') == '1' else 1, 4):
                a,b=pick()
                run(mode, click, key, window, color)
        x.XUnmapWindow(d,panel)
        flush()
        f8 = x.XKeysymToKeycode(d,0xffc5)
        x.XGrabKey(d,f8,0,root,0,1,1)
        flush()
        a,b=pick(True)
        click(325)
        window("保存图片")
        assert not list(out.glob(".FlyPin-*"))
        x.XUngrabKey(d,f8,0,root)
        flush()
        print("PASS occupied F8 prevents hidden recording")
        previous_movies = set(out.glob("FlyPin_*.mp4"))
        a,b=pick(True)
        click(325)
        time.sleep(1.35)
        x.XSetInputFocus(d,bg,2,0)
        flush()
        key(0xffc5)
        a,b=window("FlyPin 区域录屏")[2:]
        click(460)
        window("保存图片")
        full, = set(out.glob("FlyPin_*.mp4")) - previous_movies
        size = sp.check_output(["ffprobe", "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=width,height", "-of", "csv=p=0", full]).strip()
        assert size == b"1440,900", size
        # The toolbar would cover this strip if it entered the recording.
        strip = sp.check_output(["ffmpeg","-v","error","-xerror","-i",full,"-vf",
            "crop=514:60:0:0,scale=1:1,format=rgb24","-f","rawvideo","-"])
        assert len(strip) >= 30 and min(strip[1::3]) > 150, list(strip)
        assert not list(out.glob(".FlyPin-*"))
        # A checked grab in a second X connection fails if the recorder kept F8.
        x.XGrabKey(d,f8,0,root,0,1,1)
        flush()
        x.XUngrabKey(d,f8,0,root)
        flush()
        print("PASS full desktop recording, F8 pause, no toolbar in output", len(strip)//3, "frames")

        # Terminate the desktop client with one sealed clip and an open one.
        x.XMapWindow(d,panel)
        color(0x20c030)
        a,b=pick()
        audio = bool(os.getenv("FLYPIN_TOOLBAR_APP"))
        if audio:
            from verify_toolbar_audio import tone
            click(221)
            key(0xff50)
            key(0xff54)
            key(0xff0d)
        click(325)
        time.sleep(1)
        if audio:
            tone(800, "flypin_second")
        time.sleep(.45)
        click(325)
        time.sleep(.7)
        color(0x2040dc)
        click(325)
        time.sleep(1)
        if audio:
            tone(1200, "flypin_second")
        time.sleep(.8)
        p.kill()
        p.wait(5)
        time.sleep(.8)
        session, = out.glob(".FlyPin-*")
        sealed, = session.glob("clip-*.mkv")
        partial, = session.glob("*.part.mkv")
        assert sealed.stat().st_size and partial.stat().st_size
        def snapshot():
            return {f.name: f.read_bytes() for f in session.iterdir()}
        original = snapshot()
        offline = dict(os.environ)
        offline.pop("PULSE_SINK", None)
        offline["PULSE_SERVER"] = "unix:/nonexistent/flypin-pulse"
        p=sp.Popen(["./FlyPin.Save"], env=offline)
        def recovery():
            window("保存图片")
            for code in (0xffe3, 0xffe1):
                t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, code), 1, 0)
            key(ord('e'))
            for code in (0xffe1, 0xffe3):
                t.XTestFakeKeyEvent(d, x.XKeysymToKeycode(d, code), 0, 0)
            flush()
            return window("恢复录屏")
        def click_dialog(where):
            w,h,l,top = where
            move(l+w-72,top+h-39)
            button(1)
            button(0)
        def wait_export(count):
            for _ in range(150):
                if len(list(out.glob("FlyPin_恢复_*.mp4"))) == count and not list(out.glob(".recover-*")):
                    return
                time.sleep(.1)
            raise RuntimeError("Recovery export did not finish")
        recovery()
        key(0xff1b)
        assert snapshot() == original and not list(out.glob("FlyPin_恢复_*"))
        import fcntl
        with (session/"session.lock").open("r+b") as lease:
            fcntl.flock(lease, fcntl.LOCK_EX|fcntl.LOCK_NB)
            click_dialog(recovery())
            window("恢复录屏 · 未完成")
            key(0xff1b)
            assert original == snapshot() and not list(out.glob("FlyPin_恢复_*"))
        duplicate = session/("pending-000001-" + "e"*32 + ".part.mkv")
        shutil.copyfile(partial, duplicate)
        ambiguous = snapshot()
        click_dialog(recovery())
        window("恢复录屏 · 未完成")
        key(0xff1b)
        assert snapshot() == ambiguous and not list(out.glob("FlyPin_恢复_*"))
        duplicate.unlink()
        print("PASS busy and ambiguous sessions rejected without mutation",flush=True)
        click_dialog(recovery())
        wait_export(1)
        restored, = out.glob("FlyPin_恢复_*.mp4")
        def rgb(movie):
            raw = sp.check_output(["ffmpeg","-v","error","-xerror","-i",movie,"-fps_mode",
                "passthrough","-vf","crop=100:100:50:20,scale=1:1,format=rgb24","-f","rawvideo","-"])
            return [raw[i+1] > raw[i+2] for i in range(0,len(raw),3)]
        sequence = rgb(restored)
        assert sequence == sorted(sequence, reverse=True) and min(sequence.count(True),sequence.count(False)) >= 10
        if audio:
            from array import array
            sound = array("h", sp.check_output(["ffmpeg","-v","error","-xerror","-i",restored,
                "-vn","-ac","1","-ar","48000","-f","s16le","-"]))
            split = sequence.count(True)*4000
            assert abs(len(sound) - len(sequence)*4000) <= 1024
            for samples, hz in [(sound[:split],800),(sound[split:],1200)]:
                crossings = sum(a < 0 <= b for a,b in zip(samples,samples[1:]) if abs(a-b)>100)
                assert abs(crossings - hz/2) < 50, (crossings,hz)
        assert snapshot() == original
        print("PASS desktop crash, cancel, offline recovery", len(sequence), "frames audio",audio,flush=True)
        # Supply an undecodable copy and verify the complete-only fallback.
        partial.write_bytes(b"synthetic damaged fragment")
        damaged = snapshot()
        click_dialog(recovery())
        w,h,l,top = window("恢复录屏 · 未完成")
        assert damaged == snapshot() and len(list(out.glob("FlyPin_恢复_*.mp4"))) == 1
        # F1 in a failed recovery must keep the actual error visible in the
        # frozen frame. Compare a crop with a separate X11 read and GTK paste.
        key(0xffbe)
        window("选择截图区域")
        key(0xff1b)
        w,h,l,top = window("恢复录屏 · 未完成")
        move(l+10,top+10)
        time.sleep(.4)
        expected = sp.check_output(["ffmpeg","-nostdin","-v","error","-f","x11grab",
            "-draw_mouse","0","-video_size",f"{w}x{h}","-i",f"{os.environ['DISPLAY']}+{l},{top}",
            "-frames:v","1","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=10)
        key(0xffbe)
        window("选择截图区域")
        move(l+w,top+h)
        button(1)
        move(l,top)
        button(0)
        window("已复制截图")
        pasted = sp.check_output(["/usr/bin/python3","-c","""
import gi,sys
gi.require_version("Gtk","3.0")
gi.require_version("Gdk","3.0")
from gi.repository import Gdk,Gtk
from PIL import Image
data=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD).wait_for_image()
assert data, "GTK clipboard empty"
mode="RGBA" if data.get_has_alpha() else "RGB"
image=Image.frombytes(mode,(data.get_width(),data.get_height()),data.get_pixels(),"raw",mode,data.get_rowstride())
assert image.size==tuple(map(int,sys.argv[1:])),image.size
sys.stdout.buffer.write(image.convert("RGB").tobytes())
""",str(w),str(h)],env=dict(os.environ,GDK_BACKEND="x11"),timeout=10)
        assert pasted == expected and snapshot()==damaged, sum(a!=b for a,b in zip(expected,pasted))
        print("PASS recovery error F1, Escape, F1, external GTK exact crop",w,h,flush=True)
        key(0x20)  # focus moves to the complete-only checkbox on failure
        click_dialog(window("恢复录屏 · 未完成"))
        wait_export(2)
        fallback, = set(out.glob("FlyPin_恢复_*.mp4")) - {restored}
        assert rgb(fallback) == [True] * sequence.count(True)
        assert snapshot() == damaged
        print("PASS invalid pending fragment retained; exported only sealed frames",sequence.count(True),flush=True)
    finally:
        stop(p)
    sys.exit(0)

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
    config = data/"global-f1"
    assert not config.exists(), "failed registration changed preference"
    x.XUngrabKey(d,keycode,0,root)
    flush()
    print("Checking X11 rebind after conflict",flush=True)
    # Enable global F1, move focus to another process and press the key.
    move(a+w-260,b+36)
    button(1)
    button(0)
    assert config.read_bytes()==b"1"
    stop(p)
    # A conflicting grab at startup must not erase the saved choice.
    x.XGrabKey(d,keycode,0,root,0,1,1)
    flush()
    p=sp.Popen(['./FlyPin.Save',str(image)])
    window("保存图片")
    time.sleep(.6)
    x.XUngrabKey(d,keycode,0,root)
    flush()
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    time.sleep(.7)
    window("保存图片")
    assert config.read_bytes()==b"1"
    stop(p)
    p=sp.Popen(['./FlyPin.Save'])
    w,h,a,b=window("保存图片")
    time.sleep(.6)
    print("PASS X11 persisted F1 survived restart under conflict", flush=True)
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
    assert config.read_bytes()==b"0"
    stop(p)
    p=sp.Popen(['./FlyPin.Save'])
    w,h,a,b=window("保存图片")
    time.sleep(.5)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    time.sleep(.8)
    window('保存图片')
    # The secondary image process must not take ownership of F1 or
    # silently edit the primary process's setting.
    secondary=sp.Popen(["./FlyPin.Save",str(image)])
    try:
        for _ in range(60):
            windows = sp.check_output(["xwininfo","-root","-tree"]).decode()
            if windows.count('保存图片')==2:
                break
            time.sleep(.1)
        else:
            raise TimeoutError("second image editor")
        time.sleep(.6)
        move(a+w-260,b+36)
        button(1)
        button(0)
        assert config.read_bytes()==b"0"
        x.XSetInputFocus(d,bg,2,0)
        flush()
        key(0xffbe)
        time.sleep(.8)
        assert "选择截图区域" not in sp.check_output(["xwininfo","-root","-tree"]).decode()
        assert secondary.poll() is None
        print("PASS secondary editor cannot claim global F1",flush=True)
    finally:
        stop(secondary)
    window("保存图片")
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


config.write_bytes(b"1truncated")
p=sp.Popen(["./FlyPin.Save"])
try:
    w,h,a,b=window("保存图片")
    time.sleep(.6)
    x.XSetInputFocus(d,bg,2,0)
    flush()
    key(0xffbe)
    time.sleep(.8)
    window("保存图片")
    assert config.read_bytes()==b"1truncated"
    for value in (b"1", b"0"):
        move(a+w-260,b+36)
        button(1)
        button(0)
        assert config.read_bytes()==value
    assert not list(data.glob("global-f1.*"))
    print("PASS X11 corrupt preference stays inactive until explicit repair",flush=True)
finally:
    stop(p)

# Drive the actual toolbar against a second process with a real GTK TreeView.
from PIL import ImageChops
gtk = Path(__file__).resolve().parents[2] / "tests/alignment/gtk_frames.py"
move(1250, 800)
with sp.Popen(["/usr/bin/python3", "-u", str(gtk), str(out/"table"), "--live"],
              stdin=sp.PIPE, stdout=sp.PIPE, text=True, env=dict(os.environ,GDK_BACKEND="x11")) as table:
    try:
        assert any(line.strip()=="READY" for line in table.stdout)
        cover=x.XCreateSimpleWindow(d,root,0,0,630,320,0,0,0x383741)
        p=sp.Popen(['./FlyPin.Save'])
        try:
            badge=x.XCreateSimpleWindow(d,root,0,244,50,76,0,0,0x285F4B)
            for axis, dynamic in (("vertical",False), ("horizontal",False), ("vertical",True)):
                folder=out/"table"/axis
                values=list(map(int,(folder/"positions.txt").read_text().splitlines()[1:]))
                table.stdin.write("0 0\n")
                table.stdin.flush()
                w,h,a,b=window('保存图片')
                time.sleep(.6)
                move(a+w-354-(53 if axis=="horizontal" else 167), b+h-41)
                button(1)
                button(0)
                window('选择截图区域')
                move(630,320)
                button(1)
                move(0,0)
                button(0)
                bw,bh,bx,by=window('FlyPin 滚动截图')
                if dynamic:
                    # Toggle pointer capture in the live toolbar. Move between
                    # samples so retaining any older stamp fails the pixel check.
                    move(bx+204,by+bh//2)
                    button(1)
                    button(0)
                    move(110, 84)
                else:
                    move(1250,800)
                time.sleep(.8)
                for index, value in enumerate(values[1:len(values)//2+1]):
                    if index == 2:
                        x.XMapRaised(d,cover)
                        flush()
                        time.sleep(.7)
                        x.XUnmapWindow(d,cover)
                        flush()
                        time.sleep(.6)
                    if dynamic:
                        move(295,150)
                        x.XSetWindowBackground(d,badge,0x117840+index*0x153134)
                        x.XClearWindow(d,badge)
                        x.XMapRaised(d,badge)
                        x.XSync(d,0)
                    delta=(value,0) if axis=="horizontal" else (0,value)
                    table.stdin.write("%d %d\n" % delta)
                    table.stdin.flush()
                    time.sleep(.7)
                move(bx+bw-42,by+bh//2)
                button(1)
                button(0)
                w,h,a,b=window('保存图片')
                time.sleep(.5)
                old=set(out.glob("FlyPin_*.png"))
                move(a+w-150,b+h-44)
                button(1)
                button(0)
                time.sleep(.6)
                saved,=set(out.glob("FlyPin_*.png"))-old
                result=Image.open(saved).convert("RGB")
                reference=Image.open(folder/"reference.png").convert("RGB")
                assert result.size==reference.size,(axis,result.size,reference.size)
                if dynamic:
                    # The animation has no single correct color. Check the rest of
                    # the image without ignoring any row or column in the table body.
                    assert ImageChops.difference(result.crop((0,0,50,result.height)),
                                                reference.crop((0,0,50,result.height))).getbbox()
                    pointer=ImageChops.difference(result.crop((50,0,result.width,result.height)),
                                                 reference.crop((50,0,result.width,result.height))).getbbox()
                    assert pointer, "Missing final pointer"
                    x0,y0,x1,y1=pointer
                    end=150+max(values)
                    assert 245-40 <= x0 < x1 <= 245+40 and end-40 <= y0 < y1 <= end+40, pointer
                    print("PASS single pointer at final scroll offset",pointer,flush=True)
                    result.paste(reference.crop((x0+50,y0,x1+50,y1)),(x0+50,y0))
                    visible=(50,0,reference.width,reference.height)
                    result,reference=result.crop(visible),reference.crop(visible)
                difference=ImageChops.difference(result,reference).getbbox()
                assert not difference, (axis,difference)
                print("PASS live GTK scroll, obstruction recovery and save",axis,"dynamic",dynamic,result.size,flush=True)
        finally:
            stop(p)
    finally:
        table.terminate()

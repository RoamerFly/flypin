"""Native input and a disposable WinForms scene on a hosted Windows desktop only."""
import ctypes as c
from ctypes import wintypes as w
import io
import hashlib
import math
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
from xml.sax.saxutils import escape

if sys.platform != "win32" or os.environ.get("GITHUB_ACTIONS") != "true":
    sys.exit("Requires an isolated Windows runner")

import psutil
from imageio_ffmpeg import get_ffmpeg_exe
from PIL import Image
from array import array
from verify_windows_audio import levels

u = c.windll.user32
u.SetProcessDPIAware()
u.FindWindowW.restype = u.GetForegroundWindow.restype = w.HWND
u.FindWindowW.argtypes = [w.LPCWSTR, w.LPCWSTR]
editor = "FlyPin  ·  保存图片"
toolbar = "FlyPin 区域录屏"
width, height = u.GetSystemMetrics(0), u.GetSystemMetrics(1)


def wait(check, stage, seconds=16):
    until = time.monotonic()+seconds
    while time.monotonic() < until:
        value = check()
        if value:
            return value
        time.sleep(.08)
    name = c.create_unicode_buffer(180)
    u.GetWindowTextW(w.HWND(u.GetForegroundWindow()), name, len(name))
    raise TimeoutError((stage, name.value, [p.name for p in output.rglob("*")]))


def visible(title):
    handle = u.FindWindowW(None, title)
    return handle if handle and u.IsWindowVisible(w.HWND(handle)) else None


def window(title):
    handle = wait(lambda: visible(title), title)
    u.SetForegroundWindow(w.HWND(handle))
    time.sleep(.55)
    box = w.RECT()
    assert u.GetWindowRect(w.HWND(handle), c.byref(box))
    return box.left, box.top, box.right, box.bottom


def keys(*codes):
    for flags, seq in ((0, codes), (2, reversed(codes))):
        for code in seq:
            u.keybd_event(code, u.MapVirtualKeyW(code, 0), flags, 0)
            time.sleep(.045)


def mouse(x, y, state):
    assert u.SetCursorPos(x, y)
    time.sleep(.12)
    u.mouse_event(state, 0, 0, 0, 0)
    time.sleep(.14)


def click(x, switch=None):
    left, top, right, bottom = window(toolbar)
    scale = (right-left)/514
    pos = left+round(x*scale), (top+bottom)//2
    mouse(*pos, 2)
    if switch is None:
        mouse(*pos, 4)
    else:
        # Release the mute button and change the independent WinForms scene
        # together. Compare encoded media directly, without using the UI clock.
        u.mouse_event(4, 0, 0, 0, 0)
        set_scene(switch)


def select(full=False):
    window(editor)
    keys(0x11, 0x10, ord("R"))
    window("选择截图区域")
    if full:
        keys(0x0d)
    else:
        mouse(533, 317, 2)
        mouse(212, 156, 4)
    box = window(toolbar)
    if not full:
        assert box[1] >= 317 or box[3] <= 156 or box[0] >= 533 or box[2] <= 212, box


def set_scene(color):
    scene.stdin.write(color+"\n")
    scene.stdin.flush()
    assert scene.stdout.readline().startswith(str(scene.pid)+" ")
    time.sleep(.5)


def start():
    click(325)
    wait(lambda: list(output.glob(".FlyPin-*/*.part.mkv")), "first video")
    time.sleep(1.6)


def inspect(movie, dimensions, full):
    def decode(*options):
        return sp.check_output([encoder, "-nostdin", "-v", "error", "-xerror", "-i", movie, *options], timeout=30)
    data = decode("-frames:v", "1", "-f", "image2pipe", "-c:v", "png", "-")
    with Image.open(io.BytesIO(data)) as first:
        assert first.size == dimensions, first.size
    # For full screen the patch covers the position of the hidden pause toolbar.
    patch = "crop=480:44:12:8" if full else "crop=310:150:4:4"
    raw = decode("-vf", patch+",scale=1:1,format=rgb24", "-fps_mode", "passthrough", "-f", "rawvideo", "-")
    frames = list(zip(raw[::3], raw[1::3], raw[2::3]))
    green = [r < 16 and abs(g-128) < 16 and b < 16 for r,g,b in frames]
    if full:
        assert len(green) >= 10 and all(green), frames
    else:
        assert green == sorted(green, reverse=True) and min(sum(green), len(green)-sum(green)) >= 10, frames
        assert all(r < 16 and g < 16 and b > 235 for r,g,b in frames[sum(green):]), frames
    print("PASS native Windows recording", dimensions, "frames", len(frames), "green", sum(green))


with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    app = root/"便携 软件"
    shutil.copytree(sys.argv[1], app)
    encoder = app/"env/bin/ffmpeg.exe"
    encoder.parent.mkdir(exist_ok=True, parents=True)
    shutil.copy2(get_ffmpeg_exe(), encoder)
    devices = sp.check_output([encoder, "-hide_banner", "-devices"], stderr=sp.STDOUT)
    assert b"gdigrab" in devices, devices
    output = root/"视频 目录"
    output.mkdir()
    history = app/"env/data/image-save.xml"
    history.parent.mkdir(exist_ok=True, parents=True)
    history.write_text(f"<ImageSaveHistory><LastFolder>{escape(str(output))}</LastFolder></ImageSaveHistory>", encoding="utf-8")
    with sp.Popen([Path(os.environ["RUNNER_TEMP"])/"PinTarget.exe"], stdin=sp.PIPE, stdout=sp.PIPE, text=True) as scene:
        try:
            set_scene("green")
            with sp.Popen([app/"FlyPin.Save.exe"], cwd=root, env=dict(os.environ, FLYPIN_WINDOWS_TONES="1")) as desktop:
                try:
                    select()
                    keys(0x1b)
                    window(editor)
                    assert not list(output.iterdir())
                    select()
                    start()
                    click(325)
                    wait(lambda: list(output.glob(".FlyPin-*/clip-*.mkv")), "pause")
                    set_scene("red")
                    set_scene("blue")
                    start()
                    click(460)
                    window(editor)
                    movie, = output.glob("*.mp4")
                    assert not list(output.glob(".FlyPin-*"))
                    inspect(movie, (322,162), False)
                    set_scene("green")
                    assert u.RegisterHotKey(None, 710, 0, 0x77)
                    try:
                        select(True)
                        click(325)
                        window(editor)
                        assert not list(output.glob(".FlyPin-*"))
                    finally:
                        u.UnregisterHotKey(None, 710)
                    print("PASS F8 conflict before recording")
                    select(True)
                    start()
                    assert not visible(toolbar)
                    keys(0x77)
                    window(toolbar)
                    click(460)
                    window(editor)
                    other, = set(output.glob("*.mp4")) - {movie}
                    inspect(other, (width, height), True)
                    def sound(movie):
                        return sp.check_output([encoder, "-v", "error", "-i", movie, "-map", "0", "-c", "copy",
                            "-frames:v", "1", "-f", "framecrc", "-"], timeout=15)
                    assert b": audio" not in sound(movie) and b": audio" not in sound(other)
                    select()
                    click(180)
                    keys(0x23)  # End selects mixed audio
                    keys(0x0d)
                    start()
                    click(180, "blue")  # mute microphone
                    time.sleep(1)
                    click(325)
                    part, = wait(lambda: list(output.glob(".FlyPin-*/clip-*.mkv")), "audio pause")
                    split = int(part.stem.split("-")[-1])/12
                    start()
                    click(180, "green")  # unmute after resume
                    time.sleep(1.4)
                    click(460)
                    window(editor)
                    mixed, = set(output.glob("*.mp4")) - {movie, other}
                    pcm = array("h", sp.check_output([encoder, "-nostdin", "-v", "error", "-xerror", "-i", mixed,
                        "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"], timeout=20))
                    markers = [.6, split-.75, split+.6, len(pcm)/48000-.75]
                    values = [levels(pcm, t) for t in markers]
                    for i, (system, mic) in enumerate(values):
                        assert system > 3000 and (mic > 3000 if i in (0,3) else mic < 100), values
                    print("PASS Windows toolbar defaults silent, mixed synthetic sources and retained mute", values)
                    raw = sp.check_output([encoder,"-nostdin","-v","error","-xerror","-i",mixed,"-vf",
                        "crop=310:150:4:4,scale=1:1,format=rgb24","-fps_mode","passthrough",
                        "-f","rawvideo","-"], timeout=20)
                    video = [g>b for g,b in zip(raw[1::3],raw[2::3])]
                    assert abs(len(pcm)-4000*len(video)) <= 1024
                    edges = [i/12 for i in range(1,len(video)) if video[i]!=video[i-1]]
                    phase = math.tau*1200/48000
                    filters = [[fn(i*phase) for i in range(960)] for fn in (math.sin, math.cos)]
                    active = [math.hypot(*(sum(a*b for a,b in zip(pcm[i:i+960],f)) for f in filters))
                              > 3000*480 for i in range(0,len(pcm)-959,960)]
                    audio_edges = [i/50 for i in range(1,len(active)) if active[i]!=active[i-1] and
                                   min(abs(i/50-t) for t in (0,split,len(pcm)/48000))>.5]
                    print("Windows mute markers video", edges, "audio", audio_edges, "pause",split)
                    assert len(edges)==len(audio_edges)==2
                    assert all(abs(a-v)<=1/12+.02 for a,v in zip(audio_edges,edges))
                    print("PASS Windows toolbar relative audio/video timing ms",
                          [round(1000*(a-v)) for a,v in zip(audio_edges,edges)])
                    assert u.RegisterHotKey(None, 710, 0, 0x77)
                    u.UnregisterHotKey(None, 710)
                    select()
                    start()
                    children = psutil.Process(desktop.pid).children(recursive=True)
                    assert {"ffmpeg.exe","flypin.recording.exe"} <= {p.name().lower() for p in children}
                    desktop.kill()
                    desktop.wait(10)
                    gone, alive = psutil.wait_procs(children, timeout=10)
                    assert not alive, alive
                    fragment, = output.glob(".FlyPin-*/*.part.mkv")
                    print("PASS F8 release and crash cleanup of recorder and encoder")
                    original = {p.name: hashlib.sha256(p.read_bytes()).digest() for p in fragment.parent.iterdir()}
                    # The last cluster can be incomplete. Use every decodable source
                    # frame as the reference, without requiring a finalized index.
                    def frames(path):
                        return sp.check_output([encoder, "-nostdin", "-v", "error", "-i", path,
                            "-vf", "crop=310:150:4:4,scale=1:1,format=rgb24", "-fps_mode", "passthrough",
                            "-f", "rawvideo", "-"], timeout=20)
                    reference = frames(fragment)
                    assert len(reference) >= 30 and len(reference)%3 == 0
                    assert all(r < 16 and abs(g-128) < 16 and b < 16
                               for r,g,b in zip(reference[::3], reference[1::3], reference[2::3]))
                    with sp.Popen([app/"FlyPin.Save.exe"], cwd=root) as restarted:
                        try:
                            window(editor)
                            keys(0x11, 0x10, ord("E"))
                            left, top, right, bottom = window("恢复录屏 · F1 截图并复制")
                            scale = (right-left)/540
                            pos = right-round(70*scale), bottom-round(43*scale)
                            mouse(*pos, 2)
                            mouse(*pos, 4)
                            recovered, = wait(lambda: list(output.glob("FlyPin_恢复_*.mp4")), "restart recovery", 30)
                            window(editor)
                            decoded = frames(recovered)
                            assert len(decoded) == len(reference), (len(decoded), len(reference))
                            assert all(r < 16 and abs(g-128) < 16 and b < 16
                                       for r,g,b in zip(decoded[::3], decoded[1::3], decoded[2::3]))
                            assert not list(output.glob(".recover-*"))
                            assert original == {p.name: hashlib.sha256(p.read_bytes()).digest()
                                                for p in fragment.parent.iterdir()}
                            print("PASS Windows restart recovered all readable frames", len(decoded)//3)
                        finally:
                            if restarted.poll() is None:
                                restarted.kill()
                finally:
                    if desktop.poll() is None:
                        desktop.kill()
        finally:
            scene.stdin.close()

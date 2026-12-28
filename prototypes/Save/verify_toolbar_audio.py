"""Drive the X11 recording controls, then inspect both tones in the saved AAC."""
from array import array
from concurrent.futures import ThreadPoolExecutor
import math
import os
from pathlib import Path
import subprocess as sp
import time


def tone(hz, sink):
    samples = array("h", (int(10500*math.sin(2*math.pi*hz*i/48000)) for i in range(24000)))
    sp.run(["pacat", "--device="+sink, "--playback", "--raw", "--channels=1",
            "--format=s16le", "--rate=48000", "--latency-msec=20"],
           input=samples.tobytes(), timeout=4, check=True)


def pulse(color, sink):
    color(0xffffff)
    with ThreadPoolExecutor(2) as pool:
        mic = pool.submit(tone, 1200, "flypin_mic")
        tone(800, sink)
        mic.result()
    color(0)
    time.sleep(.25)


def check(path, mode):
    def raw(*args):
        return sp.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", path, *args, "-"], timeout=15)
    video = raw("-fps_mode", "passthrough", "-vf", "crop=100:100:50:20,scale=1:1,format=gray",
                "-f", "rawvideo")
    pcm = array("h", raw("-vn", "-ac", "1", "-ar", "48000", "-f", "s16le"))
    assert abs(len(pcm) - len(video)*4000) <= 1024
    starts = [i for i in range(1,len(video)) if video[i-1] < 30 and video[i] > 220]
    expected = {1: [(True,False)], 2: [(False,True),(False,False),(False,True)],
                3: [(True,True),(True,False),(True,False),(True,True)]}[mode]
    print("toolbar audio", mode, "frames", len(video), "pulses", starts, flush=True)
    assert len(starts) == len(expected), starts
    for frame, pair in zip(starts, expected, strict=True):
        center = frame*4000 + 17000
        section = pcm[center-4800:center+4800]
        assert len(section) == 9600
        def level(hz):
            return round(2*math.hypot(*(sum(x*f(2*math.pi*hz*i/48000) for i,x in enumerate(section))
                                        for f in (math.sin, math.cos))) / len(section))
        levels = (level(800), level(1200))
        print("toolbar levels", levels, "expected", pair, flush=True)
        for amplitude, present in zip(levels, pair, strict=True):
            assert (amplitude > 2500 if present else amplitude < 100), levels


def check_picture(path, corner):
    # The 321x161 selection is padded to 322x162 after composition.
    raw = sp.check_output(["ffmpeg", "-v", "error", "-xerror", "-i", path, "-fps_mode",
                           "passthrough", "-pix_fmt", "rgb24", "-f", "rawvideo", "-"])
    from PIL import Image, ImageChops
    size = 322*162*3
    footprints, pictures = [], set()
    for pos in range(0, len(raw), size):
        frame = Image.frombytes("RGB", (322,162), raw[pos:pos+size])
        r, g, b = frame.split()
        chroma = ImageChops.lighter(ImageChops.difference(r,g), ImageChops.difference(g,b))
        bounds = chroma.point(lambda value: 255 if value > 55 else 0).getbbox()
        if bounds is None:
            continue
        x, y, right, bottom = bounds
        assert 44 <= right-x <= 58 and 34 <= bottom-y <= 44, bounds
        assert (x <= 3 if corner in (1, 3) else right >= 317), bounds
        assert (bottom >= 157 if corner < 2 else y <= 3), bounds
        footprints.append(bounds)
        pictures.add(frame.crop(bounds).resize((12,9)).tobytes())
    assert len(footprints) >= .85*(len(raw)//size) and len(pictures) >= 5, (corner, len(footprints), len(pictures))
    print("PASS animated PiP", corner, footprints[0], len(footprints), "frames", flush=True)


def run(mode, click, key, window, color):
    assert os.environ["PULSE_SINK"] == "flypin_test"
    old = set(Path.cwd().glob("FlyPin_*.mp4"))
    camera = os.getenv("FLYPIN_XVFB_CAMERA") == "1"
    if camera:
        click(616)
        key(0xff50)
        for _ in range(mode + 1):
            key(0xff54)
        key(0xff0d)
    click(221)
    key(0xff50)  # Home
    for _ in range(mode):
        key(0xff54)  # Down
    key(0xff0d)
    color(0)
    click(325)
    time.sleep(.95)
    sink = "flypin_test"
    pulse(color, sink)
    if mode >= 2:
        if mode == 3:
            sink = "flypin_second"
            env = dict(os.environ)
            env.pop("PULSE_SINK", None)
            sp.run(["pactl", "set-default-sink", sink], env=env, check=True)
            time.sleep(.6)
        click(186)  # mute while recording
        pulse(color, sink)
        click(325)  # pause
        time.sleep(.65)
        if mode == 2:
            click(186)  # unmute while paused
        click(325)
        time.sleep(.95)
        pulse(color, sink)
        if mode == 3:
            click(186)  # mute survived pause and resume
            pulse(color, sink)
    click(460)
    window("保存图片")
    movie, = set(Path.cwd().glob("FlyPin_*.mp4")) - old
    if camera:
        check_picture(movie, mode)
    if mode:
        check(movie, mode)
    else:
        assert not sp.check_output(["ffprobe", "-v", "error", "-select_streams", "a",
                                   "-show_entries", "stream=index", "-of", "csv=p=0", movie]).strip()
    assert not list(Path.cwd().glob(".FlyPin-*"))
    print("PASS toolbar audio mode", mode, flush=True)

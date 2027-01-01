"""Verify the Mac toolbar on a disposable native desktop."""
import os
import signal
import time
import ctypes
import math
import wave
from array import array
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
from imageio_ffmpeg import get_ffmpeg_exe
from PIL import Image

assert sys.platform == "darwin" and os.environ.get("GITHUB_ACTIONS") == "true"
app = Path(sys.argv[1]).resolve()
tool = app/"env/bin/ffmpeg"
tool.parent.mkdir(exist_ok=True)
shutil.copy2(get_ffmpeg_exe(), tool)
tool.chmod(0o755)
def check_tone(samples, offset, voiced=False):
    segment = samples[offset+32000:offset+51200]
    assert len(segment)==19200
    def amplitude(hz):
        return round(2*math.hypot(*(sum(x*f(math.tau*hz*i/48000) for i,x in enumerate(segment))
                                     for f in (math.sin,math.cos))) / len(segment))
    a,b=amplitude(800),amplitude(1300)
    print("system tone 800 Hz and control 1300 Hz",a,b)
    voice=amplitude(1200)
    print("mic tone 1200 Hz",voice,"expected",voiced)
    assert (voice>1500 and voice>8*b) if voiced else voice<150
    if system:
        assert a>200 and a>10*b
    elif not voiced:
        assert max(map(abs,segment))<150
        return
    # Independent amplitude windows detect silence hidden by an average.
    peaks=[max(map(abs,samples[i:i+960])) for i in range(offset+19200,offset+62400,960)]
    print("minimum 20ms peak", min(peaks))
    assert min(peaks)>200, peaks


pip = "--pip" in sys.argv[2:]
mode = next((m for m in sys.argv[2:] if m != "--pip"), "")
corner = ["","--monitor","--mic","--mix"].index(mode) if pip else None
system = mode in ("--monitor","--mix")
mic = mode in ("--mic","--mix")
os.environ["FLYPIN_TEST_MIC"]="tone"
with tempfile.TemporaryDirectory() as tmp:
    original = Path(tmp)/"input.png"
    Image.new("RGB", (80, 80), "purple").save(original)
    target = Path(tmp)/"录制 测试"
    if pip:
        os.environ["FLYPIN_TEST_CORNER"]=str(corner)
        if corner==3:
            os.environ["FLYPIN_TEST_DROP"]=str(Path(tmp)/"disconnect")
        helper = app/"env/recorder/FlyPin.Camera"
        assert sp.run([helper,"av:bm9uZQ=="],capture_output=True,timeout=5).returncode==2
    player = None
    if system:
        sp.run(["system_profiler", "SPAudioDataType"],timeout=20)
        sound = Path(tmp)/"test.wav"
        with wave.open(str(sound), "wb") as out:
            out.setparams((1,2,48000,0,"NONE",""))
            block = array("h", (round(10000*math.sin(math.tau*800*i/48000)) for i in range(48000)))
            out.writeframes(block.tobytes()*110)
        player = sp.Popen(["afplay",sound])
    try:
        result = sp.run([app/"FlyPin.Save", "--mac-record-smoke", original, target], timeout=95,
                        env=dict(os.environ, FLYPIN_TEST_MODE=mode, FLYPIN_TEST_PEAKS="1"),
                        stderr=sp.PIPE, text=True, errors="replace")
        reports = []
        for line in result.stderr.splitlines():
            if line.startswith("AUDIO_PEAKS "):
                reports.append([list(map(int,data.split(","))) for data in line.split()[1:]])
            else:
                print(line)
    finally:
        if player:
            print("afplay status before cleanup",player.poll())
            player.terminate()
            player.wait(5)
    if (target/"failure.txt").exists():
        print((target/"failure.txt").read_text())
    result.check_returncode()
    movie, = target.glob("*.mp4")
    raw = sp.check_output([tool, "-v", "error", "-xerror", "-i", movie, "-fps_mode",
                           "passthrough", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"], timeout=25)
    width, height = map(int, (target/'crop.txt').read_text().split())
    length = width*height*3
    assert len(raw)%length == 0
    colors = []
    camera = []
    unexpected = []
    for pos in range(0, len(raw), length):
        image = Image.frombytes("RGB", (width, height), raw[pos:pos+length]).resize((320, 160))
        if pip:
            # The two fixture devices share a label. Only the second has green.
            x,y = (0 if corner%2 else 266), (0 if corner>=2 else 120)
            # Green and blue desktop markers extend inside the overlay.
            # Both test cameras have red in every pixel, the desktop has none.
            bounds = image.getchannel("R").point(lambda v: 255 if v>150 else 0).getbbox()
            if bounds is None:
                camera.append(None)
            else:
                assert all(abs(a-b)<=3 for a,b in zip(bounds,(x,y,x+54,y+40))), (pos//length,bounds)
                r,g,b = image.crop((x+6,y+6,x+48,y+34)).resize((1,1)).getpixel((0,0))
                camera.append((r,g,b))
                assert min(r,g)>205 and (b<50 or b>205),camera[-1]
            # Exclude the overlay when measuring the underlying crop.
            image.paste((0,0,0), (max(0,x-4),max(0,y-4),min(320,x+58),min(160,y+44)))
        box = image.convert("L").point(lambda x: 255 if x > 18 else 0).getbbox()
        if not box or not all(abs(a-b)<=3 for a,b in zip(box,(32,24,288,136))):
            unexpected.append((pos//length,box))
            if len(unexpected)==1 or unexpected[-1][1]!=unexpected[-2][1]:
                print("Unexpected crop",unexpected[-1])
                for y in range(0,160,16):
                    print(y,[image.getpixel((x,y)) for x in range(0,320,32)])
        rgb = image.crop((40,32,280,128)).resize((1, 1)).getpixel((0, 0))
        if max(rgb)<=200 or sorted(rgb)[1]>=55: unexpected.append((pos//length,rgb))
        colors.append(rgb.index(max(rgb)))
    print("Mac capture frames", colors)
    assert not unexpected, unexpected
    assert colors == sorted(colors) and 0 not in colors
    assert colors.count(1)>=18 and colors.count(2)>=18
    assert not list(target.glob(".FlyPin-*"))
    print("PASS ScreenCaptureKit crop, static frames, pause, resume and MP4 export")

    if mode:
        samples = array("h",sp.check_output([tool,"-v","error","-xerror","-i",movie,"-vn","-ar","48000",
                                            "-ac","1","-f","s16le","-"],timeout=20))
        assert abs(len(samples)-len(colors)*4000)<=1024, (len(samples),len(colors))
        assert len(reports)==2, reports
        for part,index in enumerate((0,colors.index(2))):
            before,after = reports[part]
            assert len(before)==len(after)==45
            offset=index*4000
            decoded=[max(map(abs,samples[j:j+960])) for j in range(offset+19200,offset+62400,960)]
            print("20ms minimum peaks: part, system input, mixed PCM, decoded AAC",
                  part,min(before),min(after),min(decoded))
            for j,(src,mix,out) in enumerate(zip(before,after,decoded)):
                if (system and src<=200) or (out<=200 and (system or part==0)):
                    print("20ms diagnostic: ms, input, mix, output",400+j*20,src,mix,out)
            if not system:
                assert max(before)==0
            if not mic or part==1:
                assert before==after, "unexpected change while microphone disabled"
            check_tone(samples,offset,mic and index==0)
        print("PASS audio on both sides of pause",len(samples))
    else:
        check=sp.run([tool,"-v","error","-i",movie,"-map","0:a:0","-f","null","-"],capture_output=True)
        assert check.returncode!=0 and b"matches no streams" in check.stderr,check.stderr

    if pip:
        split=colors.index(2)
        for i,part in enumerate((camera[:split],camera[split:])):
            print("camera",corner,i,[None if v is None else v[2] for v in part])
            assert {v[2]>128 for v in part if v}=={False,True}
            if corner==3 and i==0:
                assert part[-6:]==[None]*6 and sum(v is not None for v in part)>=6
            else:
                assert all(part[5:-2]) and sum(v is not None for v in part)>=14
        print("PASS picture in picture selection, motion and resume",corner)
        sys.exit(0)

    # On a disposable Mac, interrupt the helper with the parent still waiting
    # for input. It must stop reporting a live recording without a pause click.
    class Bounds(ctypes.Structure):
        _fields_ = [(key, ctypes.c_double) for key in ("x", "y", "w", "h")]
    cg = ctypes.CDLL("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")
    cg.CGDisplayBounds.restype = Bounds
    b = cg.CGDisplayBounds(cg.CGMainDisplayID())
    width, height = str(int(b.w)), str(int(b.h))
    worker = app/"env/recorder/FlyPin.Recording"
    session = Path(tmp)/"interrupted"
    args = [worker, session, "False", "--mac", "0", "0", width, height, width, height,
            *([mode] if mode else []), "--region", "80", "80", "320", "160"]
    if mic:
        denial = sp.run([worker, Path(tmp)/"denied", *args[2:]], input="start\n", text=True,
                        env=dict(os.environ, FLYPIN_TEST_MIC="deny"), capture_output=True, timeout=10)
        assert denial.returncode==3 and "NO_MICROPHONE" in denial.stdout, denial
        assert not list((Path(tmp)/"denied").rglob("*.mkv"))
        print("PASS unavailable mic before first segment")
    with sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE, text=True) as proc:
        player = sp.Popen(["afplay",sound]) if system else None
        try:
            assert proc.stdout.readline().startswith("READY")
            if player:
                time.sleep(1)
                assert player.poll() is None
            print("start", file=proc.stdin, flush=True)
            assert proc.stdout.readline().strip()=="RECORDING"
            time.sleep(2)
            entries = sp.check_output(["ps", "-axo", "ppid=,pid=,comm="], text=True).splitlines()
            helper, = [int(parts[1]) for line in entries if len(parts:=line.split(None,2))==3
                       and parts[0]==str(proc.pid) and Path(parts[2]).name=="FlyPin.Capture"]
            if mic:
                microphone, = [int(parts[1]) for line in entries if len(parts:=line.split(None,2))==3
                               and parts[0]==str(proc.pid) and Path(parts[2]).name=="FlyPin.Microphone"]
                os.kill(microphone, signal.SIGKILL)
                time.sleep(2.5)
                assert proc.poll() is None
            os.kill(helper, signal.SIGKILL)
            assert proc.wait(timeout=8)==4
            assert "INTERRUPTED" in proc.stdout.read()
        finally:
            if proc.poll() is None:
                proc.kill()
            if player:
                player.terminate()
                player.wait(5)
    restored = sp.run([worker,session,"False","--restore","--region","0","0","320","160"],
                      input="recover\nexport\nquit\n", text=True, capture_output=True, timeout=20)
    print(restored.stdout, restored.stderr)
    restored.check_returncode()
    count = int(restored.stdout.split("EXPORTED ")[1].split()[0])
    decoded = sp.check_output([tool,"-v","error","-xerror","-i",session/"output.mp4",
                               "-vf","scale=1:1,format=gray","-fps_mode","passthrough","-f","rawvideo","-"])
    assert len(decoded)==count and count>=18, (count,len(decoded))
    if mode:
        pcm=sp.check_output([tool,"-v","error","-i",session/"output.mp4","-vn","-ar","48000","-ac","1","-f","s16le","-"])
        assert abs(len(pcm)//2-count*4000)<=1024
        check_tone(array("h",pcm),0,mic)
        if mic:
            assert count>=45, count
            check_tone(array("h",pcm),(count-18)*4000)
            print("PASS continues after losing microphone")
    print("PASS capture process loss and offline export")

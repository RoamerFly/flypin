"""Exchange interrupted recordings from disposable test scenes. No physical inputs."""
from array import array
from contextlib import ExitStack
import json
import math
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
import wave

from PIL import Image, ImageChops
from verify_recording_matrix import targets, rid, suffix, hashes, env, install_encoder, ff


def playback(stack, folder, hz, sink=None):
    sound = folder / f"{hz}.wav"
    with wave.open(str(sound), "wb") as out:
        out.setparams((1, 2, 48000, 0, "NONE", ""))
        signal = array("h", (round(10000*math.sin(math.tau*hz*i/48000)) for i in range(48000)))
        out.writeframes(signal.tobytes()*110)
    args = ["paplay", "--device="+sink, sound] if sink else ["afplay", sound]
    player = stack.enter_context(sp.Popen(args))
    stack.callback(player.terminate)


def capture(app, folder):
    with ExitStack() as stack:
        if sys.platform == "darwin":
            assert os.getenv("GITHUB_ACTIONS") == "true"
            original = folder / "input.png"
            Image.new("RGB", (80,80), "purple").save(original)
            playback(stack, folder, 800)
            settings = dict(os.environ, FLYPIN_TEST_MODE="--mix", FLYPIN_TEST_MIC="tone",
                            FLYPIN_TEST_CORNER="0", FLYPIN_TEST_EXCHANGE="1")
            settings.pop("FLYPIN_TEST_DROP", None)
            destination = folder / "新建会话"
            result = sp.run([app/"FlyPin.Save", "--mac-record-smoke", original, destination],
                            env=settings, timeout=90)
            if (destination/"failure.txt").exists():
                print((destination/"failure.txt").read_text())
            result.check_returncode()
            session, = destination.glob(".FlyPin-*")
            return session
        session = folder / "session"
        settings = dict(os.environ, FLYPIN_XVFB_CAMERA="1", FLYPIN_XVFB_TEST="1", FLYPIN_CAMERA_DROP="0")
        if sys.platform == "linux":
            assert os.environ["XDG_RUNTIME_DIR"] == os.environ["FLYPIN_AUDIO_SESSION"]+"/run"
            assert os.environ["PULSE_SINK"] == "flypin_test"
            playback(stack, folder, 800, "flypin_test")
            playback(stack, folder, 1200, "flypin_mic")
            time.sleep(1)
            backend = []
        else:
            assert sys.platform == "win32"
            backend = ["--windows-pattern"]
        args = [app/"env/recorder"/("FlyPin.Recording"+suffix), session, "False", *backend,
                "--mix", "--pip", "0", "--camera", "fixture", "--region", "0", "0", "320", "160"]
        with sp.Popen(args, env=settings, stdin=sp.PIPE, stdout=sp.PIPE, text=True) as process:
            def expect(state, command=None):
                if command:
                    print(command, file=process.stdin, flush=True)
                while True:
                    line = process.stdout.readline().strip()
                    if not line.startswith("MONITOR "):
                        assert line.startswith(state), (state,line,process.poll())
                        return
            try:
                expect("READY")
                for part in range(2):
                    if sys.platform == "linux":
                        sp.run(["xsetroot", "-solid", "blue" if part else "green"], check=True)
                    expect("RECORDING", "start")
                    time.sleep(3)
                    if not part:
                        expect("PAUSED", "pause")
                        expect("MUTED", "mute")
                process.stdin.close()
                assert process.wait(timeout=15) == 0
            finally:
                if process.poll() is None:
                    process.kill()
        return session


def frames(tool, movie, source, segment, expected=None):
    # A killed Matroska writer can end mid-cluster. Count every decodable frame.
    raw = sp.check_output([tool, "-v", "error", "-nostdin", "-i", movie, "-vf", "scale=320:160",
                           "-fps_mode", "passthrough", "-f", "rawvideo", "-pix_fmt", "rgb24", "-"],
                          timeout=35)
    size = 320*160*3
    count, remainder = divmod(len(raw),size)
    assert not remainder and 20 <= count <= 360, (movie,count)
    if expected:
        assert sum(expected)==count, (expected,count)
    motion = [set(),set()]
    for i in range(count):
        part = int(i>=expected[0]) if expected else segment
        image = Image.frombytes("RGB",(320,160),raw[i*size:(i+1)*size])
        blue = part and source != "win-x64"
        center = image.crop((45,35,255,115))
        low,high = center.getextrema()[2 if blue else 1]
        assert low>95 and high-low<30, (source,part,i,center.getextrema())
        # The only allowed content is a uniform desktop (Mac has a black border)
        # and a changing camera in the lower right corner.
        ref = Image.new("RGB",(320,160), "black")
        box = (32,24,288,136) if source.startswith("osx") else (0,0,320,160)
        ref.paste(image.getpixel((160,80)),box)
        delta = ImageChops.difference(image,ref)
        delta.paste("black",(262,116,320,160))
        if source.startswith("osx"):
            for x in (32,288):
                delta.paste("black",(x-3,0,x+3,160))
            for y in (24,136):
                delta.paste("black",(0,y-3,320,y+3))
        assert max(top for _,top in delta.getextrema())<55, (source,i,delta.getextrema())
        crop = image.crop((270,124,316,156))
        if source.startswith("osx"):
            r,g,b = crop.resize((1,1)).getpixel((0,0))
            if r>205 and g>205:
                motion[part].add(b>125)
        elif max(hi-lo for lo,hi in crop.getextrema())>100:
            motion[part].add(crop.resize((10,8)).tobytes())
    for part in ((0,1) if expected else (segment,)):
        assert len(motion[part])>=2, (source,part,"no camera motion")
    return count


def check_audio(tool, movie, counts):
    pcm = array("h", ff(tool,"-i",movie,"-vn","-ac","1","-ar","48000","-f","s16le","-"))
    assert abs(len(pcm)-4000*sum(counts))<=1024, (len(pcm),counts)
    for part, offset in enumerate((0,counts[0]*4000)):
        # Independent windows avoid phase cancellation across resampler boundaries.
        def amplitude(hz):
            values = []
            for start in range(offset+24000,offset+57600,4800):
                chunk = pcm[start:start+4800]
                values.append(round(2*math.hypot(*(sum(x*f(math.tau*hz*i/48000)
                    for i,x in enumerate(chunk)) for f in (math.sin,math.cos)))/len(chunk)))
            return sorted(values)[3]
        system,mic,control = map(amplitude,(800,1200,1500))
        print("audio",part,system,mic,control)
        assert system>500 and system>8*control
        assert (mic>500 and mic>8*control) if not part else mic<160


def restore(app, tool, sample, source):
    meta = json.loads((sample/"origin.json").read_text())
    assert meta["source"] == source
    with tempfile.TemporaryDirectory() as tmp:
        folder = Path(tmp)/"跨机 恢复"
        session = folder/(".FlyPin-"+"b"*32)
        shutil.copytree(sample,session,ignore=shutil.ignore_patterns("origin.json"))
        original = hashes(session)
        assert original==meta["hashes"]
        assert not list((app/"env/recorder").glob("FlyPin.Camera*"))
        result = sp.run([app/("FlyPin.Save"+suffix),"--recovery-smoke",folder],env=env,
                        timeout=60,capture_output=True)
        assert result.returncode==0, result.stderr.decode("utf-8",errors="replace")
        assert hashes(session)==original
        movie, = folder.glob("FlyPin_*.mp4")
        assert set(folder.iterdir()) == {movie,session}
        counts = meta["frames"]
        frames(tool,movie,source,None,counts)
        check_audio(tool,movie,counts)
        print("PASS exchange",source,"to",rid,counts,"original files unchanged")


def main():
    action,base,package,*sources = sys.argv[1:]
    base = Path(base).resolve()
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"测试 FlyPin"
        shutil.copytree(package,app)
        tool = install_encoder(app)
        if action=="capture":
            work = Path(tmp)/"测试 录制"
            work.mkdir()
            session = capture(app,work)
            sealed, = session.glob("clip-000000-*.mkv")
            pending, = session.glob("pending-000001-*.part.mkv")
            sample = Path(tmp)/"recording"
            sample.mkdir()
            counts = [frames(tool,file,rid,i) for i,file in enumerate((sealed,pending))]
            assert counts[0] == int(sealed.stem.split("-")[-1])
            for file in (sealed,pending,session/"size.txt",session/"format.txt",session/"session.lock"):
                shutil.copyfile(file,sample/file.name)
            info = dict(source=rid,frames=counts,hashes=hashes(sample))
            (sample/"origin.json").write_text(json.dumps(info))
            print("captured",info)
        else:
            assert action=="restore"
        for name in ("FlyPin.Camera","FlyPin.Microphone","FlyPin.Capture"):
            (app/"env/recorder"/name).unlink(missing_ok=True)
        if action=="capture":
            restore(app,tool,sample,rid)
            shutil.copytree(sample,base/("live-"+rid))
        else:
            for source in sources or targets:
                restore(app,tool,base/("live-"+source),source)


if __name__=="__main__":
    main()

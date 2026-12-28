"""Run the ordinary Windows editor in an isolated portable copy, without sending global input."""
from array import array
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
from xml.etree import ElementTree as ET

from PIL import Image
sys.path.insert(0,str(Path(__file__).resolve().parents[2]/"tests"))
from verify_drift_recovery import verify as verify_drift
from verify_recording_matrix import hashes


def verify(package, lecture=None):
    if os.name != "nt" or not __debug__:
        sys.exit("Use Windows Python with assertions enabled")
    with tempfile.TemporaryDirectory(prefix="FlyPin-ui-") as temp:
        root = Path(temp)
        app = root/"便携 应用"
        shutil.copytree(package, app, ignore=shutil.ignore_patterns("env"))
        shutil.copytree(package/"env/recorder", app/"env/recorder")
        tool = app/"env/bin/ffmpeg.exe"
        tool.parent.mkdir()
        shutil.copy2(shutil.which("ffmpeg"), tool)
        data = app/"env/data"
        data.mkdir()
        folder = root/"恢复 录屏"
        session = folder/(".FlyPin-"+"c"*32)
        session.mkdir(parents=True)
        history = ET.Element("ImageSaveHistory")
        ET.SubElement(history, "LastFolder").text = str(folder)
        ET.ElementTree(history).write(data/"image-save.xml",encoding="utf-8")
        picture = root/"测试.png"
        Image.new("RGB",(80,60),"teal").save(picture)
        before = picture.read_bytes()
        if lecture:
            manifest = json.loads((lecture/"origin.json").read_text())
            markers = [.5, 30, *range(60,2701,60)]
            assert manifest["markers"]==markers
            shutil.copytree(lecture/"混录恢复",session,dirs_exist_ok=True)
            assert hashes(session)==manifest["hashes"]
        else:
            (session/"session.lock").touch()
            (session/"format.txt").write_text("ffv1-12-pcm48-mono")
            (session/"size.txt").write_text("1280x720")
            source = session/("pending-000000-"+"d"*32+".part.mkv")
            sp.run([tool,"-nostdin","-v","error","-f","lavfi","-i","testsrc2=s=1280x720:r=12:d=90",
                    "-f","lavfi","-i","sine=frequency=800:sample_rate=48000:duration=90",
                    "-c:v","ffv1","-c:a","pcm_s16le",source],timeout=90,check=True)
        original = hashes(session)
        script = Path(__file__).with_name("cancel_windows.ps1").resolve()
        command = ["pwsh","-NoProfile","-NonInteractive","-File",script,root]
        sp.run(command+["-Interrupt"],cwd=root,timeout=150,check=True)
        assert hashes(session)==original and not list(folder.glob("*.mp4"))
        stale, = folder.glob(".recover-*")
        assert (stale/".flypin-recovery").is_file()
        assert len(list((data/"recovery").glob("*.work")))==1
        legacy = folder/(".recover-"+"b"*32)
        legacy.mkdir()
        shutil.copy2(stale/".flypin-recovery",legacy)
        (legacy/"output.mp4").write_bytes(b"not FlyPin work")
        untouched = hashes(legacy)
        sp.run(command,cwd=root,timeout=480 if lecture else 240,check=True)
        movie, = folder.glob("*.mp4")
        assert set(folder.iterdir()) == {session,movie,legacy}
        assert hashes(legacy)==untouched and not list((data/"recovery").iterdir())
        print("PASS reclaimed only registered crash workspace, copied marker ignored")
        assert hashes(session)==original and picture.read_bytes()==before
        if lecture:
            verify_drift(tool,movie,manifest,markers)
            return
        frames = sp.check_output([tool,"-nostdin","-v","error","-xerror","-i",movie,
            "-fps_mode","passthrough","-vf","scale=1:1,format=gray","-f","rawvideo","-"],timeout=40)
        assert len(frames)==1080 and len(set(frames))>1
        pcm = array("h", sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", "-i", movie,
            "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"],timeout=40))
        assert abs(len(pcm)-90*48000)<=1024, len(pcm)
        for second in range(90):
            section = pcm[second*48000+12000:second*48000+36000]
            cycles = sum(a<0<=b for a,b in zip(section,section[1:]))
            assert abs(cycles-400)<=3, (second,cycles)
        print("PASS empty PATH, 1080 dynamic frames, 90 seconds of 800 Hz, recording and input PNG unchanged")


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package",type=Path)
    parser.add_argument("--lecture",type=Path,help="Use the interrupted 45-minute recording fixture")
    verify(**vars(parser.parse_args()))

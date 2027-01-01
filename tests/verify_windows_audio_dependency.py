"""Missing capture libraries must not block offline recovery of existing audio."""
import hashlib
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
from array import array
from verify_windows_audio import levels


def verify(package, encoder):
    assert sys.platform == "win32"
    for missing in ("NAudio.Core.dll", "NAudio.Wasapi.dll"):
        with tempfile.TemporaryDirectory() as tmp:
            app = Path(tmp)/"组件 缺失"
            shutil.copytree(package,app,ignore=shutil.ignore_patterns(missing))
            backend = app/"env/recorder"
            assert not (backend/missing).exists()
            tool = app/"env/bin/ffmpeg.exe"
            tool.parent.mkdir(exist_ok=True,parents=True)
            shutil.copy2(encoder,tool)
            env = dict(os.environ,PATH="",FLYPIN_RESTORE_TEST="1")
            target = Path(tmp)/"现有录屏"
            session = target/(".FlyPin-"+"c"*32)
            session.mkdir(parents=True)
            (session/"session.lock").touch()
            (session/"size.txt").write_text("320x160")
            (session/"format.txt").write_text("ffv1-12-pcm48-mono")
            clip = session/"clip-000000-0000000012.mkv"
            def ff(*args):
                return sp.check_output([tool,"-nostdin","-v","error","-xerror",*args],timeout=20)
            ff("-f","lavfi","-i","color=black:s=320x160:r=12:d=1","-f","lavfi","-i",
               "sine=f=800:r=48000:d=1","-c:v","ffv1","-c:a","pcm_s16le",clip)
            original = hashlib.sha256(clip.read_bytes()).digest()
            sp.run([app/"FlyPin.Save.exe","--recovery-smoke",target],env=env,check=True,timeout=30)
            movie, = target.glob("*.mp4")
            assert set(target.iterdir())=={session,movie}
            assert hashlib.sha256(clip.read_bytes()).digest()==original
            pcm = array("h",ff("-i",movie,"-vn","-ar","48000","-ac","1","-f","s16le","-"))
            assert abs(len(pcm)-48000)<=1024 and levels(pcm,.35)[0]>2500
            print("PASS existing audio restored without",missing)
            work = Path(tmp)/"capture"
            failed = sp.run([backend/"FlyPin.Recording.exe",work,"False","--windows-pattern","--mix",
                             "--region","0","0","320","160"], input=b"start\nquit\n", env=env,
                            capture_output=True,timeout=20)
            assert failed.returncode == 3 and b"NO_WINDOWS_AUDIO" in failed.stdout, failed
            assert not list(work.glob("*.mkv"))
            print("PASS missing",missing,"refused new capture before first frame")


if __name__ == "__main__":
    verify(Path(sys.argv[1]),sys.argv[2])

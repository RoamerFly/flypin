"""Check a small Xvfb region with a slow diagnostic camera, including resume."""
import json
import os
from pathlib import Path
import select
import shutil
import subprocess as sp
import tempfile
import time

import numpy as np

assert __debug__ and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.getenv("GITHUB_ACTIONS")=="true"
assert os.environ["DISPLAY"].startswith(":") and "xvfb-run." in os.environ["XAUTHORITY"]
assert not os.getenv("WAYLAND_DISPLAY") and os.environ["CLOCK_CAMERA"]=="1"
out=Path("artifacts/parity/wayland-input/small-x11").resolve()
out.mkdir(parents=True)
with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as work:
    home=Path(work)
    worker=home/"env/recorder"
    shutil.copytree("artifacts/focus/bin/FlyPin.Recording/release",worker)
    (home/"env/bin").mkdir()
    shutil.copy2(shutil.which("ffmpeg"),home/"env/bin/ffmpeg")
    session=home/"take"
    env=dict(os.environ,HOME=work,TMPDIR=work,XDG_RUNTIME_DIR=work,FLYPIN_XVFB_TEST="1",FLYPIN_XVFB_CAMERA="1")
    sp.run(["xsetroot","-solid","#163dea"],check=True,env=env)
    with (out/"camera.log").open("wb") as log, sp.Popen([worker/"FlyPin.Recording",session,"False",
            "--pip","3","--camera","fixture","--region","80","80","60","44"],
            cwd=home,env=env,stdin=sp.PIPE,stdout=sp.PIPE,stderr=log,text=True) as app:
        def reply(cmd,prefix):
            if cmd: print(cmd,file=app.stdin,flush=True)
            assert select.select([app.stdout],[],[],15)[0],cmd
            value=app.stdout.readline().strip()
            assert value.startswith(prefix),(cmd,value)
            return value
        try:
            reply(None,"READY 0 0 0")
            counts=[]
            for part in (1,2):
                start=time.monotonic()
                reply("start","RECORDING")
                assert time.monotonic()-start>=.7
                time.sleep(1.6)
                total=int(reply("pause",f"PAUSED {part} ").split()[2])
                counts.append(total-sum(counts))
                assert counts[-1]>=12
            reply("export",f"EXPORTED {total}")
            print("quit",file=app.stdin,flush=True)
            assert app.wait(timeout=6)==0
        finally:
            if app.poll() is None: app.kill()
    clips=sorted(session.glob("clip-*.mkv"))
    assert len(clips)==2
    for movie,n in zip([*clips,session/"output.mp4"],[*counts,total]):
        shutil.copy2(movie,out/movie.name)
        raw=sp.check_output(["ffmpeg","-nostdin","-v","error","-i",movie,
            "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],timeout=10)
        frames=np.frombuffer(raw,np.uint8).reshape(n,44,60,3)
        camera=frames[:,2:8,2:10].mean(axis=(1,2))
        assert ((camera[:,0]>220)&(camera[:,1]<30)&(camera[:,2]<30)).all(),(movie,camera)
        for x,y in ((46,2),(2,32),(46,32),(24,20)):
            desktop=frames[:,y:y+6,x:x+8].mean(axis=(1,2))
            assert np.max(abs(desktop-[22,61,234]))<18,(movie,desktop)
    (out/"result.json").write_text(json.dumps(dict(frames=counts,corner=3,width=60,height=44)))
    print(f"::notice title=F09-08 X11::60x44 camera upper left from first frame of each clip, {counts}, exported {total} frames")

"""Decode each camera corner on an isolated synthetic recording surface."""
import os, sys, time, shutil, tempfile, threading, socket, subprocess as sp
from pathlib import Path
from concurrent.futures import ThreadPoolExecutor

win=sys.platform=="win32"
mac=sys.platform=="darwin"
linux=sys.platform=="linux"
assert __debug__ and (win or mac or linux)
repo=Path(__file__).resolve().parents[2]
if win:
    home=repo/"artifacts/verification/restore101/pip-ratio"
    proof=home/"results"
else:
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if mac:
        home=repo/"artifacts/checks/bin/FlyPin.Save/release"
        proof=repo/"artifacts/parity"/os.environ["RID"]/"capture-retake"
    else:
        assert "xvfb-run." in os.environ["XAUTHORITY"]
        home=Path(tempfile.mkdtemp(dir=os.environ["RUNNER_TEMP"]))
        proof=repo/"artifacts/parity/wayland-input/pip"
        shutil.copytree(repo/"artifacts/focus/bin/FlyPin.Recording/release",home/"env/recorder")
        (home/"env/bin").mkdir()
        shutil.copy2(shutil.which("ffmpeg"),home/"env/bin/ffmpeg")
        sp.run(["xsetroot","-solid","#163dea"],check=True)
proof.mkdir(parents=True,exist_ok=False)
exe=home/"env/recorder"/("FlyPin.Recording.exe" if win else "FlyPin.Recording")
ff=home/"env/bin"/("ffmpeg.exe" if win else "ffmpeg")
env=dict(os.environ,FLYPIN_XVFB_CAMERA="1",FLYPIN_XVFB_TEST="1",FLYPIN_CHECK_INCREMENT="capture-retake")
if mac:
    (proof/"frame-id").write_text("42")
    assert b"FLYPIN_TEST_CAMERA_SHAPE" in (exe.parent/"FlyPin.Camera").read_bytes()
if linux:
    env.update(HOME=str(home),TMPDIR=str(home),XDG_RUNTIME_DIR=str(home))

def measure(movie,corner,shape,count):
    raw=sp.check_output([ff,"-v","error","-nostdin","-i",movie,"-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],timeout=15)
    assert len(raw)==count*320*180*3 and count>=6
    w=78 if shape=="wide" else 25
    x=0 if corner&1 else 320-w
    y=136 if corner<2 else 0
    boxes=set()
    for off in range(0,len(raw),320*180*3):
        data=raw[off:off+320*180*3]
        red=[i for i,(r,g,b) in enumerate(zip(data[::3],data[1::3],data[2::3])) if r>165 and g<90 and b<90]
        assert red,(movie,off,"missing camera")
        box=(min(i%320 for i in red),red[0]//320,max(i%320 for i in red)+1,red[-1]//320+1)
        # Chroma subsampling can move a threshold crossing by one pixel.
        assert max(abs(a-b) for a,b in zip(box,(x,y,x+w,y+44)))<=1,(movie,box,x,y,w)
        assert len(red)>=(w-2)*42
        boxes.add(box)
    return sorted(boxes)

def feed(listener):
    try:
        with listener,listener.accept()[0] as s:
            while True:
                s.sendall(bytes([210,60,30,255])*320*180)
                time.sleep(1/12)
    except OSError:
        pass

def check(kind,shape,corner):
    name=f"{kind}-{shape}-{corner}"
    session=home/name
    assert not session.exists()
    args=["--windows-pattern"] if win else ["--mac","0","0","960","540","960","540"] if mac else []
    start="40"
    if kind=="portal":
        path=Path(tempfile.mkdtemp(prefix="flypin-window-",dir=home))/"v"
        server=socket.socket(socket.AF_UNIX)
        server.bind(str(path))
        server.listen()
        threading.Thread(target=feed,args=(server,),daemon=True).start()
        args=["--portal-window",str(path)]
        start="0"
    cmd=[exe,session,"False",*args,"--pip",str(corner),"--camera","av:b25l" if mac else "fixture",
         "--region",start,start,"320","180"]
    with ThreadPoolExecutor(1) as pool,(proof/(name+".log")).open("wb") as log,sp.Popen(cmd,cwd=home,env=dict(env,FLYPIN_TEST_CAMERA_SHAPE=shape),
            text=True,stdin=sp.PIPE,stdout=sp.PIPE,stderr=log) as proc:
        def expect(prefix,command=None):
            if command: print(command,file=proc.stdin,flush=True)
            result=pool.submit(proc.stdout.readline).result(timeout=20).strip()
            assert result.startswith(prefix),(name,result,prefix)
            return result
        try:
            expect("READY 0 0 0")
            expect("RECORDING","start")
            time.sleep(.85)
            n=int(expect("PAUSED 1 ","pause").split()[2])
            expect("EXPORTED "+str(n),"export")
            print("quit",file=proc.stdin,flush=True)
            assert proc.wait(timeout=8)==0
        finally:
            if proc.poll() is None: proc.kill()
    clip,=session.glob("clip-*.mkv")
    boxes=measure(clip,corner,shape,n)
    movie=shutil.copy2(session/"output.mp4",proof/(name+".mp4"))
    result=measure(movie,corner,shape,n)
    return f"{name} {n} frames original={boxes} export={result}"

with (proof/"checks.txt").open("w") as log:
    for kind in (["x11","portal"] if linux else ["mac" if mac else "windows"]):
        for shape in ("wide","tall"):
            for corner in range(4):
                line=check(kind,shape,corner)
                print(line,file=log,flush=True)
                print("::notice::"+line,flush=True)
    print("PASS",file=log)

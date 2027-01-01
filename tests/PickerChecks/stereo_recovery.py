"""Verify copy-only recovery of mono and stereo sessions in a disposable tree."""
import hashlib, math, os, shutil, subprocess as sp, tempfile
from array import array
from pathlib import Path

root=Path(__file__).resolve().parents[2]/"artifacts/verification/restore101/stereo-recovery"
assert os.name=="nt" and __debug__
worker=root/"env/recorder/FlyPin.Recording.exe"
ff=root/"env/bin/ffmpeg.exe"
assert worker.is_file() and ff.is_file()
out=Path(tempfile.mkdtemp(prefix="offline-",dir=root))
def run(*args):
    return sp.check_output([ff,"-v","error","-nostdin",*args],timeout=20)
def make(file,layout):
    signal="0.15*sin(2*PI*800*t)"
    if layout=="stereo":
        signal+="+0.07*sin(2*PI*400*t)|0.15*sin(2*PI*1200*t)-0.07*sin(2*PI*400*t)"
    run("-f","lavfi","-i","color=s=160x90:d=1:r=12","-f","lavfi","-i",f"aevalsrc={signal}:s=48000:d=1",
        "-c:v","ffv1","-c:a","pcm_s16le",file)
def inspect(movie,layout,length):
    headers=run("-i",movie,"-map","0:a","-c","copy","-f","framecrc","-")
    assert ("#channel_layout_name 0: "+layout).encode() in headers,headers[:220]
    pcm=array("h",run("-i",movie,"-vn","-f","s16le","-"))
    channels=2 if layout=="stereo" else 1
    assert abs(len(pcm)//channels-48000*length)<1025
    for part in range(length):
        def projection(ch,hz):
            start=part*48000+9600
            window=pcm[start*channels+ch:(start+9600)*channels:channels]
            return round(sum(x*math.sin(math.tau*hz*i/48000) for i,x in enumerate(window))/4800)
        assert projection(0,800)>4000
        if channels==2:
            levels=[projection(c,h) for c in (0,1) for h in (800,1200,400)]
            a,b,c,d,e,f=levels
            assert a>4000 and abs(b)<130 and c>1700 and abs(d)<130 and e>4000 and f< -1700,levels
            print(movie.name,part,levels,file=log)
def check(layout,bad=None):
    folder=out/(layout+"-"+str(bad))
    folder.mkdir()
    (folder/"size.txt").write_text("160x90")
    (folder/"format.txt").write_text("ffv1-12-pcm48-"+layout)
    first=folder/"clip-000000-0000000012.mkv"
    pending=folder/("pending-000001-"+"a"*32+".part.mkv")
    for i,path in enumerate((first,pending)):
        make(path,layout if i!=bad else ("mono" if layout=="stereo" else "stereo"))
    def original():
        return [(hashlib.sha256(p.read_bytes()).hexdigest(),p.stat().st_mtime_ns) for p in (first,pending)]
    before=original()
    result=sp.run([worker,folder,"False","--restore","--region","0","0","160","90"],cwd=root,
        env=dict(os.environ,PATH="",FLYPIN_RESTORE_CAPABILITY="COPY_SEAL_V1"),
        input=b"recover-copy\nseal\nexport\nquit\n",capture_output=True,timeout=32)
    assert before==original()
    reply=result.stdout.decode().splitlines()
    if bad is not None:
        assert result.returncode==5 and reply==["INVALID_STREAMS"] and not (folder/"output.mp4").exists(),result
    else:
        assert result.returncode==0 and reply[:3]==["READY 1 12 1 COPY_SEAL_V1","REBUILT","RECOVERED 2 24"] and reply[-1].startswith("EXPORTED 24"),result
        inspect(folder/"clip-000001-0000000012.mkv",layout,1)
        inspect(folder/"output.mp4",layout,2)
    print(layout,bad,reply,"originals unchanged",file=log,flush=True)
print(out)
with (out/"checks.txt").open("w") as log:
    for layout in ("mono","stereo"):
        for bad in (None,0,1):
            check(layout,bad)
    print("PASS",file=log)

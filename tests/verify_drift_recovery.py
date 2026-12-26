"""Restore a two-minute interrupted mixed recording without live input devices."""
from array import array
import hashlib
import json
import math
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile

from verify_recording_matrix import env, ff, hashes, install_encoder, rid, suffix


def intervals(flags):
    edges = [i for i, active in enumerate(flags) if active and (i == 0 or not flags[i-1])]
    ends = [i+1 for i, active in enumerate(flags) if active and (i+1==len(flags) or not flags[i+1])]
    return list(zip(edges, ends, strict=True))


def verify(tool, movie, info):
    gray = ff(tool, "-i", movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray",
              "-f", "rawvideo", "-")
    assert len(gray)==info["frames"]>=1440, (len(gray),info["frames"])
    assert all(v<30 or v>225 for v in gray)
    video = intervals([v>225 for v in gray])
    print("video frames",len(gray),"markers",video)
    markers = info["markers"]
    assert markers==[.5,30,60,90,120] and len(video)==len(markers)
    for (start,end),expected in zip(video,markers,strict=True):
        assert 4<=end-start<=10 and abs(start/12-expected)<1, (start,end,expected)
    audio = array("h",ff(tool,"-i",movie,"-vn","-ac","1","-ar","48000","-f","s16le","-"))
    assert abs(len(audio)-len(gray)*4000)<=1024, len(audio)
    blocks = [audio[i:i+960] for i in range(0,len(audio)-959,960)]
    peaks = [max(map(abs,b)) for b in blocks]
    for hz in (800,1200):
        trig = [[f(2*math.pi*hz*i/48000) for i in range(960)] for f in (math.cos,math.sin)]
        def power(block):
            return math.hypot(*(sum(v*w for v,w in zip(block,table)) for table in trig))/480
        # Blocks too quiet to reach the threshold do not need a frequency transform.
        level = [power(b) if peak>1000 else 0 for b,peak in zip(blocks,peaks)]
        sound = intervals([v>2400 for v in level])
        print("frequency",hz,"20ms windows",sound)
        assert len(sound)==len(video)
        for start,end in sound:
            assert 21<=end-start<=29, (hz,start,end)
            assert 3000<level[(start+end)//2]<7000
        errors = [(tick*.02-frame/12)*1000 for pair,clip in zip(sound,video,strict=True)
                  for tick,frame in zip(pair,clip,strict=True)]
        print("audio minus video ms",hz,[round(v,2) for v in errors])
        assert max(map(abs,errors))<=150,errors
    print("PASS drift recovery",rid,"frames",len(gray),"samples",len(audio),
          "SHA256",hashlib.sha256(movie.read_bytes()).hexdigest())


def main(root, package):
    manifest = json.loads((root/"origin.json").read_text())
    original = root/"混录恢复"
    assert hashes(original)==manifest["hashes"]
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"FlyPin 测试"
        shutil.copytree(package,app)
        tool = install_encoder(app)
        folder = Path(tmp)/"长录屏 恢复"
        session = folder/(".FlyPin-"+"c"*32)
        shutil.copytree(original,session)
        assert hashes(session)==manifest["hashes"]
        result = sp.run([app/("FlyPin.Save"+suffix),"--recovery-smoke",folder],env=env,
                        capture_output=True,timeout=100)
        assert result.returncode==0,result.stderr.decode("utf-8",errors="replace")
        assert hashes(session)==hashes(original)==manifest["hashes"]
        movie, = folder.glob("FlyPin_*.mp4")
        assert set(folder.iterdir())=={session,movie}
        verify(tool,movie,manifest)


if __name__=="__main__":
    main(Path(sys.argv[1]),Path(sys.argv[2]))

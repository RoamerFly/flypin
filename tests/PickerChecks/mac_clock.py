"""F09-25. Decode the native SCK segments and exported MP4 independently."""
from array import array
from pathlib import Path
import hashlib
import json
import math
import operator
import os
import re
import statistics
import subprocess as sp
import sys
import traceback
import wave

RATE=48000
FPS=12
WINDOW=960
MIX=os.getenv("FLYPIN_MAC_CLOCK_MIX")=="1"
STALL=os.getenv("FLYPIN_MAC_CLOCK_STALL")=="1"
FREQ=(800,1800,2400,1200) if MIX else (800,1800,2400)
BASIS=[([math.cos(math.tau*f*i/RATE) for i in range(WINDOW)],
        [math.sin(math.tau*f*i/RATE) for i in range(WINDOW)]) for f in FREQ]


def prepare(app):
    def block(*freq):
        return array("h",(round(sum(9000*math.sin(math.tau*f*i/RATE) for f in freq))
                          for i in range(RATE))).tobytes()
    plain,mark,muted=block(800),block(800,1800),block(2400)
    for name,data in (("active",b"".join(mark if i in (10,21,32) else plain for i in range(60))),
                      ("paused",muted*10)):
        with wave.open(str(app/(name+".wav")),"wb") as handle:
            handle.setparams((1,2,RATE,0,"NONE",""))
            handle.writeframes(data)


def transitions(values):
    return [i for i in range(1,len(values)) if values[i]!=values[i-1]]


def analyze(tool,source,out,count,parts,cut=None):
    def decode(*args):
        return sp.check_output([tool,"-nostdin","-v","error","-xerror","-copyts","-protocol_whitelist","file",
                                "-i",source,*args,"pipe:1"],timeout=35)
    # Sample all four quadrants separately. Every one must carry the same pulse.
    video=decode("-map","0:v:0","-vf","scale=2:2:flags=area","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo")
    assert len(video)==count*12,(source,len(video),count)
    green=[]
    for i in range(count):
        colors=[tuple(video[k:k+3]) for k in range(i*12,i*12+12,3)]
        if all(b>190 and max(r,g)<80 for r,g,b in colors): green.append(False)
        elif all(g>190 and max(r,b)<80 for r,g,b in colors): green.append(True)
        else: raise AssertionError((source,"unexpected color or paused frame",i,colors))
    pcm=array("h",decode("-map","0:a:0","-f","s16le"))[::2]
    exported=source.suffix==".mp4"
    assert abs(len(pcm)-4000*count)<=(1024 if exported else 0),("sample count",source,count,len(pcm))
    # Confirm the on-disk clock, including the edit list. MKV timestamps are
    # quantized to milliseconds, MP4 timestamps are checked in sample units.
    crc=decode("-map","0:v:0","-map","0:a:0","-vf","scale=1:1,format=gray","-fps_mode","passthrough",
               "-enc_time_base:v","1:48000","-enc_time_base:a","1:48000","-f","framecrc")
    (out/(source.stem+".framecrc")).write_bytes(crc)
    ticks=[0,0]
    for row in crc.splitlines():
        if row.startswith(b"#"): continue
        track,_,pts,duration,size=map(int,row.split(b",")[:5])
        step=4000 if track==0 else size//4
        tolerance=0 if exported else 48
        assert abs(pts-ticks[track])<=tolerance and abs(duration-step)<=tolerance and duration>0,(
            "PTS/duration",source.name,row,ticks,step)
        ticks[track]+=step
    assert ticks==[4000*count,len(pcm)],ticks
    def level(samples,cos,sin):
        return round(math.hypot(sum(map(operator.mul,samples,cos)),sum(map(operator.mul,samples,sin)))*2/WINDOW)
    def measure(start):
        block=pcm[start:start+WINDOW]
        assert len(block)==WINDOW
        return [level(block,*basis) for basis in BASIS]
    levels=[measure(i) for i in range(0,len(pcm)-WINDOW+1,WINDOW)]
    if STALL and not exported:
        number=int(source.stem.split("-")[1])
        trace=out.parents[2]/"checks"/("mix-sck.log."+("one","two")[number])
        raw=array("h",trace.read_bytes())[::2]
        (trim,)=json.loads((out/"pressure.json").read_text())[number]["initialTrim"]
        assert 0<=trim and trim+len(pcm)<=len(raw),(trim,len(raw),len(pcm))
        values=[level(raw[trim+i:trim+i+WINDOW],*BASIS[0]) for i in range(0,len(pcm)-WINDOW+1,WINDOW)]
        holes=[i for i,v in enumerate(values) if v<=1200 and 8<=i<len(values)-8]
        drops=[i for i,v in enumerate(levels) if v[0]<=600 and 8<=i<len(values)-8]
        delta=[abs(x-y[0]*2) for x,y in zip(values,levels)]
        line=dict(inputCount=len(raw),trim=trim,windows=len(delta),inputLow=holes,outputLow=drops,
                  newLow=sorted(set(drops)-set(holes)),maxDelta=max(delta),medianDelta=statistics.median(delta))
        (out/(source.stem+".input.json")).write_text(json.dumps(line))
        print(f"::notice title=SCK input vs mix {number}::"+json.dumps(line)[:800],flush=True)
        assert not line["newLow"],line
    header="sample,carrier800,marker1800,paused2400"+(",microphone1200" if MIX else "")
    (out/(source.stem+".csv")).write_text(header+"\n"+
        "".join(",".join(map(str,[i*WINDOW,*values]))+"\n" for i,values in enumerate(levels)))
    carrier,marker,paused,*extra=zip(*levels)
    # PcmClock.Read writes (system + microphone) / 2. Compare the system
    # tones at their input scale and keep measured amplitudes in the CSV.
    gain=2 if MIX else 1
    audio=transitions([x*gain>3500 for x in marker])
    video=transitions(green)
    offsets=[round(a*20-v*1000/FPS,2) for a,v in zip(audio,video)]
    live=levels[8:-8]
    seam=[]
    if MIX and cut is not None:
        # The two players restart with independent phase. A single Fourier
        # bin spanning their splice can cancel even with uninterrupted audio.
        # Replace that bin with two full windows touching the actual cut.
        at=cut*4000
        live=[v for i,v in enumerate(live,8) if not i*WINDOW<at<(i+1)*WINDOW]
        seam=[measure(at-WINDOW),measure(at)]
        live.extend(seam)
    row=dict(file=source.name,frames=count,samples=len(pcm),videoFrames=video,audioWindows=audio,
             offsetsMs=offsets,carrierMin=min(v[0] for v in live),pausedMax=max(paused))
    if MIX:
        row.update(micMin=min(v[3] for v in live),micMedian=statistics.median(extra[0]),
                   systemMedian=statistics.median(carrier),seam800_1200=[[v[0],v[3]] for v in seam],
                   pairedWindows=len(live),peakSample=max(map(abs,pcm)))
    (out/(source.stem+".json")).write_text(json.dumps(row,indent=2))
    mode="mixed" if MIX else "system"
    print(f"::notice title=F09-25 {mode} clock::"+json.dumps(row),flush=True)
    assert not green[0] and not green[-1] and len(video)==len(audio)==6*parts,("pulse count",row)
    assert row["pausedMax"]*gain<1500 and row["carrierMin"]*gain>1200,("pause/carrier",row)
    if MIX:
        assert 4500<row["micMedian"]<6500 and row["micMin"]>2000,("1200 Hz microphone",row)
        assert row["systemMedian"]>1800 and row["peakSample"]<32767,("system level or clipping",row)
    for i in range(0,len(video),2):
        assert 10<=video[i+1]-video[i]<=14 and 45<=audio[i+1]-audio[i]<=55,("width",i,row)
        if i%6: assert abs(video[i]-video[i-2]-132)<=2 and abs(audio[i]-audio[i-2]-550)<=5,("spacing",i,row)
    return row


def verify(tool,out):
    clips=sorted(out.glob("clip-*.mkv"))
    assert len(clips)==2
    counts=[int(p.stem.split("-")[-1]) for p in clips]
    assert all(300<=n<=540 for n in counts),counts
    rows,errors=[],[]
    # Inspect the export even when one raw clip failed. A public Actions log
    # must distinguish source drift from a muxer or edit-list discrepancy.
    for path,n,parts in [*( (p,k,1) for p,k in zip(clips,counts) ),(out/"output/clock.mp4",sum(counts),2)]:
        try:
            rows.append(analyze(tool,path,out,n,parts,counts[0] if parts==2 else None))
        except Exception as exc:
            errors.append(path.name)
            annotate(path.name,exc)
    if errors:
        raise AssertionError(("measurements failed",errors))
    first,second,final=rows
    expected=first["videoFrames"]+[counts[0]+v for v in second["videoFrames"]]
    assert final["videoFrames"]==expected,("export edges",expected,final["videoFrames"])
    for row in rows:
        d=row["offsetsMs"]
        peak=max(map(abs,d))
        spread=max(max(x)-min(x) for x in (d[::2],d[1::2]))
        assert peak<250 and spread<150,("peak/spread ms",peak,spread,row)
    d=final["offsetsMs"]
    mode="SCK + 1200 Hz fixture microphone" if MIX else "SCK system only"
    print(f"::notice title=F09-25 {os.getenv('RID')}::{mode} {counts}, 12 edges, "
          f"max {max(map(abs,d))} ms, last-first rise/fall {d[-2]-d[0]:.2f}/{d[-1]-d[1]:.2f} ms")


def annotate(name,exc):
    where=traceback.extract_tb(exc.__traceback__)[-1]
    detail=f"{name} {where.name} line {where.lineno} {type(exc).__name__} {exc}"
    print("::error title=F09-25 Mac clock::"+detail[:1250].replace("%","%25").replace("\n"," / ").replace("\r"," "),flush=True)


def main():
    rid=os.environ["RID"]
    assert sys.platform=="darwin" and os.geteuid()!=0 and rid in ("osx-arm64","osx-x64")
    assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.environ["GITHUB_ACTIONS"]=="true"
    assert not STALL or MIX,"Use pipe pressure only on the isolated mixed route"
    root=Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    app=root/"artifacts/checks/bin/FlyPin.Save/release"
    tools=app/"env/recorder"
    out=root/"artifacts/parity"/rid/"capture-mac-clock"
    assert not out.exists() and out.resolve()==out and tools.resolve(strict=True)==tools
    files=[tools/n for n in ("FlyPin.Capture","FlyPin.Microphone")]
    assert (tools/"mac-pause-fixtures.txt").read_text().splitlines()==[hashlib.sha256(p.read_bytes()).hexdigest() for p in files]
    prepare(app)
    env=dict(os.environ,FLYPIN_CHECK_INCREMENT="capture-mac-clock",FLYPIN_TEST_MIC="tone",FLYPIN_CI_MAC_PAUSE="native")
    run=sp.run(["dotnet",app/"FlyPin.Save.dll",out],env=env,timeout=155,stdin=sp.DEVNULL,stderr=sp.PIPE)
    stderr=run.stderr.decode(errors="replace")
    trace=root/"artifacts/checks/mix-sck.log"
    if MIX and trace.is_file():
        stderr+="\n"+trace.read_text(errors="replace")
    if out.is_dir(): (out/"capture.log").write_text(stderr)
    traces=[line for line in stderr.splitlines() if "SCK clock" in line or "ScreenCaptureKit underrun" in line]
    print("::notice title=F09-25 capture clock::"+(" / ".join(traces[:8]) or "no alignment trace"),flush=True)
    quiet=[line for line in stderr.splitlines() if "ScreenCaptureKit input quiet" in line]
    print(f"::notice title={rid} SCK inputs::quiet periods >=20ms {len(quiet)} {quiet[:5]}",flush=True)
    if STALL:
        segments=stderr.split("SCK clock arm ")[1:]
        pressure=[]
        for part in segments:
            writes=re.findall(r"SCK write completed=(\d+) inject=(\d) waitUs=(\d+)",part)
            trims=[int(n) for n in re.findall(r"SCK clock timed=.+? trim=(-?\d+)",part)]
            queued=[int(n) for n in re.findall(r"SCK paired waitSamples=(\d+)",part)]
            pressure.append(dict(injected=[[int(n),int(us)] for n,flag,us in writes if flag=="1"],
                slowWrites=len(writes),maxWriteUs=max([0]+[int(us) for _,_,us in writes]),
                queuedOverFrame=len(queued),maxQueueMs=round(max([0]+queued)/48,2),
                initialTrim=trims[:1],laterTrims=trims[1:],underruns=part.count("ScreenCaptureKit underrun"),
                sourceQuiet=part.count("ScreenCaptureKit input quiet"),catchups=part.count("SCK catchup")))
        print("::notice title=F09-25 writer pressure::"+json.dumps(pressure),flush=True)
        if out.is_dir(): (out/"pressure.json").write_text(json.dumps(pressure,indent=2))
    if run.returncode:
        error = (out/"error.txt").read_text() if (out/"error.txt").exists() else stderr[-850:]
        raise RuntimeError(f"app exit {run.returncode} {error[:850]}")
    if MIX:
        assert stderr.count("SCK clock arm ")==2,("missing SCK segment traces",traces)
    assert (out/"checks.txt").read_text().endswith("PASS\n")
    verify(app/"env/bin/ffmpeg",out)
    if STALL:
        first,second=pressure
        (at,delay),=first["injected"]
        assert at==150 and delay>=550000 and not second["injected"],("stall witness",pressure)
        assert first["queuedOverFrame"]>0,("no independently buffered pair",pressure)
        assert all(not p["laterTrims"] and not p["underruns"] for p in pressure),("lost PCM",pressure)


if __name__=="__main__":
    try:
        main()
    except Exception as error:
        annotate(os.getenv("RID"),error)
        raise

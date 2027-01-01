"""Mac helper overflow and truncated-pipe pause. No screen or device access."""
from array import array
import hashlib
import json
import os
from pathlib import Path
import select
import shutil
import subprocess as sp
import sys
import tempfile
import time


def check_media(tool,path,n):
    def decode(kind,opts):
        return sp.check_output([tool,"-nostdin","-xerror","-v","error","-i",path,"-map","0:"+kind,
                                *opts,"pipe:1"],timeout=10)
    rgb=decode("v:0",["-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo"])
    stride=320*160*3
    assert len(rgb)==stride*n,(path,len(rgb),n)
    for i in range(n):
        frame=rgb[i*stride:(i+1)*stride]
        target=20+i*14
        assert min(frame)>=target-3 and max(frame)<=target+3,(path,i,min(frame),max(frame))
    pcm=array("h",decode("a:0",["-f","s16le"]))
    assert len(pcm)==8000*n,(path,len(pcm),n)
    for i in range(n):
        block=pcm[i*8000:(i+1)*8000]
        assert min(block)==max(block)==1000+i,(path,i,min(block),max(block))


def wait_file(path):
    end=time.monotonic()+12
    while not path.is_file():
        if time.monotonic()>end: raise TimeoutError(path.name)
        time.sleep(.01)


def read(child):
    if not select.select([child.stdout],[],[],15)[0]: raise TimeoutError("recording protocol")
    line=child.stdout.readline().decode().strip()
    print("worker",line,flush=True)
    return line


def run_case(tmp,worker,tool,out,mode):
    path=tmp/mode
    path.mkdir()
    session=path/"session"
    test_env=dict(os.environ,FLYPIN_TEST_OVERFLOW=mode)
    base=[worker,session,"False"]
    region=["--region","0","0","320","160"]
    command=base+["--mac","0","0","320","160","320","160","--monitor"]+region
    log=out/(mode+".log")
    with log.open("wb") as err, sp.Popen(command,cwd=path,env=test_env,stdin=sp.PIPE,
            stdout=sp.PIPE,stderr=err,bufsize=0) as child:
        try:
            assert read(child)=="READY 0 0 0"
            child.stdin.write(b"start\n")
            assert read(child)=="RECORDING"
            wait_file(path/"prefix-ready")
            start=time.monotonic()
            (path/"fill-queue").touch()
            wait_file(path/"overflow")
            if mode=="watchdog":
                child.stdin.write(b"pause\n")
            result=read(child)
            assert result.startswith("INTERRUPTED") and child.wait(timeout=7)==4,result
            elapsed=time.monotonic()-start
            assert elapsed<6 and (mode!="watchdog" or elapsed>=1.90),(mode,elapsed)
        finally:
            if child.poll() is None: child.kill()
    trace=log.read_text(errors="replace")
    assert "draining paired output" in trace and "Unhandled exception" not in trace,trace[-500:]
    if mode=="watchdog":
        assert "Mac pause transfer: EndOfStreamException" in trace,trace[-500:]
    assert not list(session.glob("clip-*.mkv"))
    original,=session.glob("pending-*.part.mkv")
    digest=hashlib.sha256(original.read_bytes()).hexdigest()
    n=12 if mode=="watchdog" else 14
    check_media(tool,original,n)
    restored=sp.run(base+["--restore"]+region,input=b"recover\nquit\n",cwd=path,
                    stdout=sp.PIPE,stderr=sp.PIPE,timeout=20)
    assert restored.returncode==0 and restored.stdout.splitlines()==[
        b"READY 0 0 1",f"RECOVERED 1 {n}".encode()],(restored.returncode,restored.stdout,restored.stderr[-450:])
    sealed,=session.glob("clip-*.mkv")
    check_media(tool,sealed,n)
    assert hashlib.sha256(original.read_bytes()).hexdigest()==digest
    report=dict(case=mode,interrupted=result,elapsedMs=round(1000*elapsed),frames=n,samples=4000*n,
                originalSha256=digest,recovery=restored.stdout.decode().splitlines())
    (out/(mode+".json")).write_text(json.dumps(report,indent=2))
    print("::notice title=Mac bounded drain::"+json.dumps(report),flush=True)


def main():
    rid=os.environ["RID"]
    assert sys.platform=="darwin" and os.geteuid()!=0 and rid in ("osx-arm64","osx-x64")
    assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and os.environ["GITHUB_ACTIONS"]=="true"
    root=Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    app=root/"artifacts/checks/bin/FlyPin.Save/release/env"
    out=root/"artifacts/parity"/rid/"capture-mac-overflow"
    assert out.resolve()==out and not out.exists() and app.resolve(strict=True)==app
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-overflow-",dir=os.environ["RUNNER_TEMP"]) as work:
        tmp=Path(work)
        worker=tmp/"recorder/FlyPin.Recording"
        shutil.copytree(app/"recorder",worker.parent,ignore=shutil.ignore_patterns("FlyPin.Capture","FlyPin.Microphone"))
        (tmp/"bin").mkdir()
        tool=shutil.copy2(app/"bin/ffmpeg",tmp/"bin/ffmpeg")
        # Keep only FrameSource and its dependencies; exclude the capture main
        # entirely so the fixture cannot ask for access or open a display.
        src=(root/"prototypes/Recording/mac_capture.m").read_text(encoding="utf-8-sig")
        head,tail=src.split("int main(int argc, char **argv) {")
        assert "CGRequestScreenCaptureAccess" not in head and "[stream startCapture" in tail
        (tmp/"mac_capture.m").write_text(head)
        sp.run(["xcrun","clang","-fobjc-arc","-mmacosx-version-min=13.0","-I",tmp,
                "-framework","Cocoa","-framework","CoreMedia","-framework","CoreVideo",
                "-framework","CoreGraphics","-framework","ScreenCaptureKit",
                Path(__file__).with_suffix(".m"),"-o",worker.parent/"FlyPin.Capture"],check=True,timeout=90)
        for mode in ("drain","watchdog"):
            try: run_case(tmp,worker,tool,out,mode)
            except Exception:
                log=out/(mode+".log")
                if log.exists(): print(log.read_text(errors="replace")[-750:])
                raise


if __name__=="__main__":
    try: main()
    except Exception as error:
        print(f"::error title=Mac bounded drain::{type(error).__name__} {str(error)[:650]}".replace("\n"," / "))
        raise

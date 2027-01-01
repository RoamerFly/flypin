"""F11-04. Real capture, pause and frame trim from an offline original Mac ZIP."""
from array import array
import ctypes
import json
import math
import os
from pathlib import Path
import platform
import select
import signal
import subprocess as sp
import sys
import tempfile
import time
import wave

sys.path.insert(0,str(Path(__file__).resolve().parent))
from mac_portable_offline import TESTS, PROFILE, OFFLINE, network_check, require, sha, snapshot


def level(pcm, hz):
    basis = [complex(math.cos(i*math.tau*hz/48000),math.sin(i*math.tau*hz/48000))
             for i in range(80)]
    return round(2*abs(sum(sum(pcm[i::80])*v for i,v in enumerate(basis)))/len(pcm),2)


def verify(sink, counts, ffmpeg, env, home):
    def decode(*args):
        return sp.check_output(OFFLINE+[ffmpeg,"-nostdin","-v","error","-xerror","-i",sink,
                               *args,"pipe:1"],env=env,cwd=home,timeout=25)
    frames, cut = sum(counts)-7, counts[0]-3
    video = decode("-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo")
    stride = 320*160*3
    require(len(video)==frames*stride,f"trim mismatch: {counts}, {len(video)/stride}")
    blue, green = video[:stride*cut], video[stride*cut:]
    peak = max(max(blue[0::3]),max(blue[1::3]),255-min(blue[2::3]),
               max(green[0::3]),255-min(green[1::3]),max(green[2::3]))
    pcm = array("h",decode("-map","0:a:0","-ar","48000","-ac","1","-f","s16le"))
    require(abs(len(pcm)-frames*4000)<=1024,f"unexpected AAC length {len(pcm)} for {frames} frames")
    boundary = cut*4000
    before = level(pcm[boundary-12000:boundary-4800],600)
    after = level(pcm[boundary+4800:boundary+12000],1200)
    paused = max(level(pcm[i:i+2400],2400) for i in range(0,len(pcm)-2399,1200))
    result = dict(frames=frames,cut=cut,peak=peak,samples=len(pcm),before=before,after=after,
                  pauseMax=paused,sha256=sha(sink))
    print("decoded",result)
    require(peak<=12 and min(before,after)>1000 and paused<300,"Unexpected capture pixels or audio")
    return result


def children(pid):
    raw = sp.run(["/usr/bin/pgrep","-P",str(pid)],capture_output=True,timeout=4)
    require(raw.returncode in (0,1),"pgrep failed")
    lib = ctypes.CDLL("/usr/lib/libproc.dylib")
    found = {}
    for child in map(int,raw.stdout.split()):
        buf = ctypes.create_string_buffer(4096)
        if lib.proc_pidpath(child,buf,len(buf))>0:
            found[Path(os.fsdecode(buf.value)).resolve()] = child
    return found


def run(work, home, binary, env, report):
    for hz in (600,1200,2400):
        with wave.open(str(work/f"{hz}.wav"),"wb") as audio:
            audio.setparams((1,2,48000,0,"NONE","not compressed"))
            audio.writeframes(array("h",(round(15000*math.sin(math.tau*i*hz/48000))
                                         for i in range(80)))*18000)
    peer = sp.Popen([work/"peer"],cwd=work,stdin=sp.PIPE,stdout=sp.PIPE,text=True)
    app = None
    session = None
    movies = home/"Movies"
    ffmpeg = binary/"env/bin/ffmpeg"
    recorder = binary/"env/recorder/FlyPin.Recording"
    capture = binary/"env/recorder/FlyPin.Capture"

    def read():
        require(select.select([peer.stdout],[],[],8)[0],"Input peer unresponsive")
        reply = peer.stdout.readline().strip()
        if not reply:
            raise RuntimeError(f"Input peer exited {peer.wait(3)}")
        return reply

    def request(*args):
        peer.stdin.write(" ".join(map(str,args))+"\n")
        peer.stdin.flush()
        return read()

    def stage(name):
        print("stage",name,flush=True)
        report["steps"].append(name)

    def state(step):
        result = request("state",app.pid)
        data = json.loads(result) if result.startswith("{") else {"status":result}
        report.setdefault("ax",{})[step] = data
        print("AX",step,data,flush=True)
        return data

    def wait(test, name, timeout=18):
        end = time.monotonic()+timeout
        while time.monotonic()<end:
            result = test()
            if result:
                return result
            require(app.poll() is None,f"FlyPin exited {app.returncode} during {name}")
            time.sleep(.16)
        raise TimeoutError(f"{name}, last reply {last[0]}")

    def ok(*args):
        reply = request(*args)
        require(reply=="ok",f"{args}: {reply}")
        time.sleep(.28)

    last = [""]
    def ready(*args):
        last[0] = request(*args)
        return last[0]=="ok"

    def window(name,width,height):
        target = (app.pid,name,width,height)
        wait(lambda:ready("find",*target),name,28)
        stage(name)
        time.sleep(1.1)
        return target

    def live():
        def active():
            pid = children(app.pid).get(recorder)
            if not pid:
                return None
            tools = children(pid)
            last[0] = [p.name for p in tools]
            if capture in tools and ffmpeg in tools:
                return pid, tools[capture], tools[ffmpeg]
        ids = wait(active,"packaged recorder, ScreenCaptureKit helper and FFmpeg")
        args = sp.check_output(["/bin/ps","-ww","-p",str(ids[0]),"-o","command="],text=True,timeout=4)
        require("--mac" in args.split() and "--monitor" in args.split() and "--region 180 180 320 160" in args,
                f"Unexpected capture region or sound: {args}")
        pending, = wait(lambda:list(home.rglob("pending-*.part.mkv")),"live FFV1 stream")
        time.sleep(2.6)
        require(pending.exists() and float(request("clock"))>2,"No live playback or clip")
        report["workers"].append(dict(recorder=ids[0],capture=ids[1],ffmpeg=ids[2],monitor=True))
        stage("live")
        return pending.parent

    try:
        width,height = map(int,read().split())
        time.sleep(.55)
        with (work/"app.log").open("wb") as log:
            app = sp.Popen(OFFLINE+[binary/"FlyPin.Save","--capture"],env=env,cwd=home,
                           stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT,start_new_session=True)
        picker = window("picker",width,height)
        ok("drag",*picker,180,180)
        time.sleep(.4)
        ok("keys",*picker,5)
        opts = window("options",455,406)
        ok("click",*opts,44,68)
        ok("play",600)
        ok("click",*opts,360,365)
        bar = window("bar",446,192)
        session = live()
        ok("click",*bar,43,45)
        wait(lambda:list(session.glob("clip-*.mkv")),"first sealed clip")
        # The worker remains alive across pauses, but must close both input
        # and encoder processes before allowing the second playback.
        def paused():
            pid = children(app.pid).get(recorder)
            return pid and not {capture,ffmpeg}.intersection(children(pid))
        wait(paused,"stop first capture and encoder")
        ok("play",2400)
        time.sleep(1)
        require(float(request("clock"))>.85 and paused(),"pause not observed")
        stage("paused")
        ok("play",1200)
        ok("click",*bar,43,45)
        require(live()==session,"resumed into another draft")
        ok("click",*bar,230,45)
        editor = window("editor",680,541)
        ok("stop")
        counts = [int(p.stem.split("-")[-1]) for p in sorted(session.glob("clip-*.mkv"))]
        report["sckAudioStarts"] = (work/"app.log").read_bytes().count(b"ScreenCaptureKit system audio 48000 Hz stereo")
        require(report["sckAudioStarts"]>=2,"Expected ScreenCaptureKit audio on both segments")
        report["clips"] = counts
        require(len(counts)==2 and min(counts)>=18,f"Unexpected clips {counts}")
        ok("click",*editor,300,355)
        ok("keys",*editor,115,124,124,124)
        ok("click",*editor,62,402)
        ok("click",*editor,355,355)
        ok("keys",*editor,119,123,123,123,123)
        ok("click",*editor,168,402)
        time.sleep(.8)
        stage("trim 3+4")
        ok("click",*editor,603,506)
        wait(lambda:ready("folder",app.pid),"native save panel with recording filename")
        time.sleep(.65)
        state("go-to-folder")
        wait(lambda:ready("path",app.pid),"enter private Movies path")
        time.sleep(.85)
        state("typed")
        wait(lambda:ready("confirm",app.pid),"verify exact private Movies path")
        time.sleep(1)
        def filename():
            reply = request("state",app.pid)
            last[0] = reply
            return reply.startswith("{") and json.loads(reply).get("filename")
        name = wait(filename,"return to native save panel")
        require(Path(name).name==name and name.startswith("录屏-"),"Unexpected output filename")
        sink = movies/(name if name.lower().endswith(".mp4") else name+".mp4")
        require(not os.path.lexists(sink) and movies.resolve(strict=True)==movies,"Expected fresh private destination")
        report["expectedPath"] = str(sink.relative_to(home))
        state("before-save")
        ok("save",app.pid)
        stage("save")
        time.sleep(.6)
        state("after-save")
        wait(lambda:sink.is_file() and not session.exists(),"MP4 and cleanup",30)
        require(sink.resolve(strict=True)==sink and sink.stat().st_size>0,"Unexpected MP4 output")
        report["actualPath"] = str(sink.relative_to(home))
        report["output"] = verify(sink,counts,ffmpeg,env,home)
    except Exception as exc:
        report["error"] = str(exc)
        if app and peer.poll() is None:
            try:
                state("failure")
            except Exception as error:
                report["stateError"] = str(error)
        def listing(directory):
            if not directory or not directory.is_dir() or directory.is_symlink():
                return None
            return {p.name:p.lstat().st_size for p in list(directory.iterdir())[:24]}
        report["session"] = listing(session)
        report["movies"] = listing(movies)
        print("draft and output",report["session"],report["movies"])
        if (work/"app.log").exists():
            report["logTail"] = (work/"app.log").read_text(errors="replace")[-1800:]
            print(report["logTail"])
        raise
    finally:
        peer.stdin.close()
        if app and app.poll() is None:
            try:
                os.killpg(app.pid,signal.SIGTERM)
                app.wait(4)
            except sp.TimeoutExpired:
                os.killpg(app.pid,signal.SIGKILL)
                app.wait(3)
            except ProcessLookupError:
                pass
        try:
            peer.wait(3)
        except sp.TimeoutExpired:
            peer.kill()
            peer.wait(3)


def main():
    folder,version,rid = sys.argv[1:]
    require(sys.platform=="darwin" and os.geteuid()!=0 and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.getenv("RID")==rid
            and rid=={"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine())
            and sp.check_output(["/usr/sbin/sysctl","-in","sysctl.proc_translated"]).strip()!=b"1",
            "Requires a hosted native Mac")
    root = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    packages = Path(folder).resolve(strict=True)
    require(packages==root/"artifacts/ci-desktop"/rid,"Expected local candidate")
    catalog = json.loads((packages/"candidate.json").read_bytes())
    require(catalog["commit"]==os.environ["GITHUB_SHA"] and catalog["rid"]==rid
            and catalog["version"]==version and "signingRequest" not in catalog,"Unexpected candidate")
    archive = packages/f"FlyPin-{version}-{rid}.zip"
    entry, = (row for row in catalog["artifacts"] if row["path"]==archive.name)
    require(archive.resolve(strict=True)==archive and sha(archive)==entry["sha256"],"Candidate ZIP changed")
    out = root/"artifacts/parity"/rid/"mac-portable-record"
    out.mkdir(parents=True)
    report = dict(rid=rid,version=version,commit=catalog["commit"],archive=entry,offlineProfile=PROFILE,
                  steps=[],workers=[],passed=False)
    try:
        with tempfile.TemporaryDirectory(prefix="fprec-",dir="/private/tmp") as tmp:
            work = Path(tmp)
            home, scratch, dest = work/"home", work/"tmp", work/"测试 离线 包"
            for p in (home,home/"Pictures",home/"Desktop",home/"Movies",scratch,dest):
                p.mkdir(mode=0o700)
            sp.run(["xcrun","clang","-fobjc-arc","-DFLYPIN_BUFFERED_CLOCK=1","-framework","Cocoa",
                    "-framework","ApplicationServices","-framework","AVFoundation",
                    TESTS/"mac_portable_record.m",TESTS/"mac_clock.m","-o",work/"peer"],check=True,timeout=65)
            sp.run(["/usr/bin/ditto","-x","-k",archive,dest],check=True,timeout=120)
            bundle = dest/"FlyPin.app"
            binary = bundle/"Contents/MacOS"
            for rel in ("FlyPin.Save","env/recorder/FlyPin.Recording","env/recorder/FlyPin.Capture","env/bin/ffmpeg"):
                require((binary/rel).resolve(strict=True)==binary/rel,"Unexpected link in candidate")
            before = snapshot(bundle)
            env = dict(PATH="",HOME=str(home),CFFIXED_USER_HOME=str(home),TMPDIR=str(scratch)+"/",
                       LANG="en_US.UTF-8",DOTNET_MULTILEVEL_LOOKUP="0")
            report["connections"] = network_check(home,env)
            run(work,home,binary,env,report)
            require(snapshot(bundle)==before,"Application bundle changed")
            report.update(bundleUnchanged=True,passed=True)
            print(f"::notice title=Mac offline recording::{rid} PASS {report['output']}")
    finally:
        (out/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")


if __name__=="__main__":
    main()

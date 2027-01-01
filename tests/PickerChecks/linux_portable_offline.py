"""Native hosted Linux portable first launch, plus X11 desktop capture and editor trim."""
from contextlib import contextmanager
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import select
import subprocess as sp
import sys
import tempfile
import time
from array import array


def digest(path):
    with path.open("rb") as data:
        return hashlib.file_digest(data, "sha256").hexdigest()


def namespace():
    return os.readlink("/proc/self/ns/net")


def launch(products, version):
    assert os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and os.getenv("GITHUB_ACTIONS") == "true"
    assert platform.machine() == "x86_64" and os.geteuid() != 0 and sys.platform == "linux"
    archive = (products/f"FlyPin-{version}-linux-x64.tar.gz").resolve(strict=True)
    doc = json.loads((products/"candidate.json").read_bytes())
    entry, = [v for v in doc["artifacts"] if v["path"] == archive.name]
    assert doc["commit"] == os.environ["GITHUB_SHA"] and digest(archive) == entry["sha256"]
    output = Path("artifacts/parity/linux-x64/portable-offline").resolve()
    output.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="flypin-offline-", dir=os.environ["RUNNER_TEMP"]) as tmp:
        root = Path(tmp)
        failed = []
        seats = sys.argv[3:] or ["x11","wayland","missing"]
        assert set(seats) <= {"x11","wayland","missing","audio","editor","mix"}
        if set(seats) & {"x11","audio"}:
            sp.run(["dotnet","publish",Path(__file__).with_name("LinuxPortableTrim"),"-r","linux-x64",
                    "-c","Release","--self-contained","true","-p:NuGetAudit=false","--artifacts-path",
                    root/"build","-o",root/"probe"],check=True,timeout=180)
        for seat in seats:
            folder = root/seat
            folder.mkdir(mode=0o700)
            (folder/"runtime").mkdir(mode=0o700)
            (folder/"home").mkdir(mode=0o700)
            # Only unshare gets elevated rights. Drop them before extracting
            # or launching any code. No interface, address or host rules changed.
            cmd = ["sudo","-n","/usr/bin/unshare","--net","--","/usr/bin/setpriv",
                   "--reuid",str(os.getuid()),"--regid",str(os.getgid()),"--clear-groups","--no-new-privs",
                   "/usr/bin/env","-i","PATH=/usr/bin:/bin","LANG=C.UTF-8","GITHUB_ACTIONS=true",
                   "RUNNER_ENVIRONMENT=github-hosted","HOME="+str(folder/"home"),"XDG_RUNTIME_DIR="+str(folder/"runtime"),
                   "LD_LIBRARY_PATH="+str(Path(sys.prefix)/"lib"),"XDG_SESSION_TYPE="+("wayland" if seat=="wayland" else "x11"),
                   "xvfb-run","-a","-s","-screen 0 1440x900x24 -dpi 96 -noreset -nolisten tcp","dbus-run-session","--",
                   sys.executable,"-Bu",Path(__file__).resolve(),"--seat",seat,namespace(),str(os.getuid()),
                   archive,output,doc["commit"],entry["sha256"]]
            if sp.run(cmd,cwd=folder,timeout=150).returncode:
                failed.append(seat)
        if failed:
            raise RuntimeError(f"Failed isolated desktops: {failed}")


@contextmanager
def running(argv, **options):
    p = sp.Popen(argv,**options)
    try:
        yield p
    finally:
        if p.poll() is None:
            p.terminate()
            try:
                p.wait(4)
            except sp.TimeoutExpired:
                p.kill()
                p.wait(4)


def loaded(p, root, exe, libraries):
    proc = Path(f"/proc/{p.pid}")
    assert (proc/"exe").resolve(strict=True) == root/exe and os.readlink(proc/"ns/net") == namespace()
    paths = {Path(row.split(maxsplit=5)[5]) for row in (proc/"maps").read_text().splitlines()
             if len(row.split(maxsplit=5)) == 6}
    for lib in libraries:
        assert {path for path in paths if path.name == Path(lib).name} == {root/lib}, (lib,paths)
    return [exe,*libraries]


def preview(app, env, seat, weston_log):
    from PIL import Image, ImageGrab
    sample = Path.cwd()/"原生 双色.png"
    a,b = (217,41,135),(21,137,219)
    image = Image.new("RGB",(400,240),a)
    image.paste(b,(200,0,400,240))
    image.save(sample)
    title = "FlyPin · 截图与复拍"
    with running([app/"FlyPin.Save",sample],env=env) as editor:
        start = time.monotonic()
        while time.monotonic()-start < 30:
            assert editor.poll() is None,editor.returncode
            time.sleep(.22)
            if seat == "wayland":
                text = weston_log.read_text(errors="replace")
                visible = any("set_title(" in line and title in line for line in text.splitlines())
            else:
                from linux_missing_encoder import visible_window
                visible = bool(visible_window(title))
            if not visible:
                continue
            screen = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).convert("RGB")
            pixels = screen.load()
            for y in range(50,screen.height-60,15):
                for x in range(40,screen.width-190,15):
                    if all(pixels[x+dx,y+dy]==color for dx,color in ((0,a),(160,b)) for dy in (0,30,60)):
                        backend = "Avalonia.X11.dll" if seat=="x11" else "Avalonia.Wayland.dll"
                        modules = loaded(editor,app,"FlyPin.Save",["FlyPin.Save.dll","FlyPin.Core.dll",
                            "libcoreclr.so","libSkiaSharp.so",backend])
                        return dict(title=title,renderSample=[x,y],loaded=modules,display=env.get("DISPLAY"),
                                    wayland=env.get("WAYLAND_DISPLAY"),profile=(app/"env/data").is_dir())
        if seat=="wayland":
            print([s for s in text.splitlines() if "set_title" in s][-8:])
        raise TimeoutError((seat,"workbench and rendered preview",visible))


def capture(app, env, pulse=None):
    session = Path.cwd()/".FlyPin-采屏 验证"
    worker = "env/recorder/FlyPin.Recording"
    ffmpeg = app/"env/bin/ffmpeg"
    trim = Path.cwd().parent/"probe/LinuxPortableTrim"
    def ff(*args):
        return sp.check_output([ffmpeg,"-nostdin","-v","error","-xerror",*args],env=env,timeout=22)

    def paint(color):
        sp.run(["xsetroot","-solid",color],check=True)
        time.sleep(.35)

    mode=["--x11"] if pulse is None else ["--selected-audio","--x11","--monitor"]
    with running([app/worker,session,"False",*mode,"--region","140","100","320","160"],env=env,
                 stdin=sp.PIPE,stdout=sp.PIPE,text=True) as p:
        def command(expected,cmd=None):
            if cmd:
                print(cmd,file=p.stdin,flush=True)
            assert select.select([p.stdout],[],[],18)[0],expected
            line = p.stdout.readline().strip()
            print(line)
            assert line.startswith(expected),(expected,line)
            return line.split()

        command("READY 0 0 0")
        counts=[]
        for i,color in enumerate(("#0000ff","#00ff00")):
            if i:
                paint("#ff00ff")
                if pulse:
                    pulse.play(2400)
                    pulse.check_paused()
            paint(color)
            if pulse:
                pulse.play(600+i*600)
            command("RECORDING","start")
            time.sleep(2)
            if pulse:
                pulse.verify_route(p.pid)
            modules=loaded(p,app,worker,["env/recorder/FlyPin.Recording.dll","env/recorder/libcoreclr.so"])
            children=set()
            for path in Path(f"/proc/{p.pid}/task").glob("*/children"):
                try:
                    children.update(map(int,path.read_text().split()))
                except FileNotFoundError:
                    pass  # .NET pool threads may retire during enumeration.
            assert any(Path(f"/proc/{pid}/exe").resolve()==ffmpeg for pid in children),children
            total=int(command(f"PAUSED {i+1} ","pause")[2])
            if pulse:
                pulse.stop()
            counts.append(total-sum(counts))
        assert min(counts)>=18,counts
        clips=sorted(session.glob("clip-*.mkv"))
        assert len(clips)==2
        original=[(digest(path),path.stat().st_mtime_ns) for path in clips]
        frames,cut=total-7,counts[0]-3
        results=[]
        if pulse:
            pulse.verify_clips(clips,counts,ff)
        for sound in ((True,) if pulse else (False,True)):
            folder=session
            if sound and not pulse:
                folder=Path.cwd()/"受控 音轨"
                folder.mkdir()
                for i,path in enumerate(clips):
                    ff("-i",path,"-f","lavfi","-i",f"sine=frequency={600+i*600}:sample_rate=48000",
                       "-map","0:v:0","-map","1:a:0","-c:v","copy","-c:a","pcm_s16le",
                       "-af",f"atrim=end_sample={counts[i]*4000}",folder/path.name)
            movie=Path.cwd()/f"实际 裁剪 {sound}.mp4"
            sp.run([trim,app,folder,movie,str(total),str(sound)],env=env,check=True,timeout=26)
            raw=ff("-i",movie,"-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1")
            assert len(raw)==frames*320*160*3
            blue,green=raw[:cut*320*160*3],raw[cut*320*160*3:]
            peak=max(max(blue[0::3]),max(blue[1::3]),255-min(blue[2::3]),
                     max(green[0::3]),255-min(green[1::3]),max(green[2::3]))
            assert peak<=12,peak
            pcm=array("h")
            levels=[]
            if sound:
                pcm.frombytes(ff("-i",movie,"-map","0:a:0","-ac","1","-ar","48000","-f","s16le","pipe:1"))
                assert abs(len(pcm)-frames*4000)<=1024,len(pcm)
                for i,mid in enumerate((cut*2000,(cut+frames)*2000)):
                    block=pcm[mid-12000:mid+12000]
                    def level(hz):
                        return abs(sum(v*complex(math.cos(j*math.tau*hz/48000),math.sin(j*math.tau*hz/48000))
                                       for j,v in enumerate(block)))/12000
                    value=level(600+600*i)
                    assert value>100 and value>5*level(1200-600*i),value
                    levels.append(round(value,2))
            if pulse:
                pulse.verify_export(pcm,cut)
            results.append(dict(frames=frames,peak=peak,controlledPCM=sound and not pulse,samples=len(pcm),tones=levels))
        assert original==[(digest(path),path.stat().st_mtime_ns) for path in clips]
        print("quit",file=p.stdin,flush=True)
        assert p.wait(6)==0
        return dict(clips=counts,loaded=modules+["env/bin/ffmpeg"],trim=[3,4],results=results)


def run(seat, outer, uid, archive, output, commit, sha):
    assert os.geteuid()==int(uid)!=0 and namespace()!=outer
    import errno, socket as net, fcntl, struct
    links = [name for _,name in net.if_nameindex()]
    routes = Path("/proc/net/route").read_text().splitlines()[1:]
    # The hosted kernel can create dormant tunnel adapters in a fresh namespace.
    with net.socket(net.AF_INET,net.SOCK_DGRAM) as probe:
        flags={name:struct.unpack_from("H",fcntl.ioctl(probe,0x8913,struct.pack("256s",name.encode())),16)[0] for name in links}
    print("isolated interfaces", flags, "routes", routes)
    assert "lo" in links and all(not value & 1 for value in flags.values()) and not routes, (flags,routes)
    for family,address in [(net.AF_INET,"192.0.2.1"),(net.AF_INET6,"2001:db8::1")]:
        with net.socket(family,net.SOCK_DGRAM) as probe:
            # UDP connect checks route selection without sending any packet.
            code=probe.connect_ex((address,9))
            print("route check",address,errno.errorcode.get(code,code))
            assert code in (errno.ENETUNREACH,errno.EHOSTUNREACH) or (
                family==net.AF_INET6 and code==errno.EADDRNOTAVAIL and
                not Path("/proc/net/if_inet6").read_text().strip()), (address,code)
    base=Path.cwd()/"中文 空格便携版"
    base.mkdir()
    sp.run(["tar","--no-same-owner","-xzf",archive,"-C",base],check=True)
    app=base/"flypin"
    assert not (app/"env/data").exists() and (app/"FlyPin.Save").resolve(strict=True)==app/"FlyPin.Save"
    env=dict(os.environ)
    del env["LD_LIBRARY_PATH"]
    env.update(PATH="",XDG_CACHE_HOME=str(Path.cwd()/"cache"),XDG_DATA_HOME=str(Path.cwd()/"data"),
               XDG_CONFIG_HOME=str(Path.cwd()/"config"))
    report=dict(seat=seat,commit=commit,archive=sha,uid=int(uid),hostNamespace=outer,namespace=namespace(),links=links,flags=flags,routes=routes)
    result=Path(output)/(seat+".json")
    log=Path.cwd()/"weston.log"
    if seat in {"editor","mix"}:
        from linux_portable_audio import private_monitor
        from linux_portable_editor import exercise
        with private_monitor(env,running,mix=seat=="mix") as pulse:
            report["editor"]=exercise(app,pulse,running,Path(output))
            report["pulse"]=pulse.report
    elif seat=="audio":
        from linux_portable_audio import private_monitor
        with private_monitor(env,running) as pulse:
            report["capture"]=capture(app,pulse.env,pulse)
            report["pulse"]=pulse.report
    elif seat=="missing":
        from linux_missing_encoder import check
        report["missing"]=check(app,env,running)
    elif seat=="wayland":
        socket="flypin-private"
        with log.open("wb") as trace, running(["weston","--backend=x11-backend.so","--renderer=pixman",
              "--width=1280","--height=800","--no-config","--socket="+socket,"--idle-time=0"],
              env=dict(os.environ,WAYLAND_DEBUG="server"),stdout=trace,stderr=trace) as weston:
            for _ in range(120):
                if (Path(env["XDG_RUNTIME_DIR"])/socket).is_socket():
                    break
                assert weston.poll() is None,log.read_text(errors="replace")[-900:]
                time.sleep(.05)
            else:
                raise TimeoutError("Weston startup")
            del env["DISPLAY"]
            env["WAYLAND_DISPLAY"]=socket
            report["workbench"]=preview(app,env,seat,log)
    else:
        report["workbench"]=preview(app,env,seat,log)
        result.write_text(json.dumps(report,ensure_ascii=False))
        report["capture"]=capture(app,env)
    result.write_text(json.dumps(report,ensure_ascii=False,indent=2))
    print(f"::notice title=Linux portable {seat}::{report}")


if __name__=="__main__":
    if not __debug__:
        raise RuntimeError("Assertions required")
    if sys.argv[1]=="--seat":
        run(*sys.argv[2:])
    else:
        launch(Path(sys.argv[1]),sys.argv[2])

"""F11-04: offline Mac ZIP, first --capture-copy with FFmpeg absent."""
import hashlib
import json
import os
from pathlib import Path
import platform
import select
import subprocess as sp
import sys
import tempfile
import time

sys.path.insert(0,str(Path(__file__).resolve().parent))
from mac_portable_offline import TESTS, PROFILE, OFFLINE, network_check, require, sha, snapshot


def check(work, home, launcher, env, report):
    peer = sp.Popen([work/"peer",launcher],cwd=work,stdin=sp.PIPE,stdout=sp.PIPE,text=True)
    app = None

    def read(*args):
        if args:
            peer.stdin.write(" ".join(map(str,args))+"\n")
            peer.stdin.flush()
        require(select.select([peer.stdout],[],[],7)[0],"Native observer stalled")
        value = peer.stdout.readline().strip()
        if not value:
            raise RuntimeError(f"Observer exited {peer.wait(3)}")
        return value

    def wait(command,expected,timeout):
        deadline = time.monotonic()+timeout
        while time.monotonic()<deadline:
            require(app.poll() is None,f"FlyPin exited {app.returncode}")
            status = read(command,app.pid)
            if status in expected:
                return status
            require(status not in ("wrong-process","bad-clipboard"),status)
            time.sleep(.12)
        raise TimeoutError(f"{command}: {status}")

    try:
        require(read()=="ready","Observer not ready")
        time.sleep(.7)
        sp.run(["/usr/sbin/screencapture","-x","-R180,180,320,160","-t","png",work/"source.png"],
               check=True,timeout=10)
        require(read("source")=="ok","Invalid screen capture")
        source = (work/"source.rgba").read_bytes()
        red, blue, green = (bytes.fromhex(v) for v in ("ff0000ff","0000ffff","00ff00ff"))
        expected = (red*160+blue*160)*120+green*320*40
        require(source==expected,f"Screen pattern mismatch ({sum(a!=b for a,b in zip(source,expected))} channels)")
        report["sourceSha256"] = hashlib.sha256(source).hexdigest()
        print("Confirmed 320x160 source",report["sourceSha256"])
        profile = home/"Library/Application Support/FlyPin"
        require(not profile.exists(),"Not a first launch")
        with (work/"app.log").open("wb") as log:
            app = sp.Popen(OFFLINE+[launcher,"--capture-copy"],env=env,cwd=home,
                           stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT)
        wait("find",{"ok"},27)
        time.sleep(.95)
        require((profile/".bundle-active").is_file() and (profile/"data").is_dir(),"Missing private profile")
        print("Confirmed original executable and picker",app.pid)
        status = read("drag",app.pid)
        require(status=="ok",f"Native drag: {status}")
        kind = wait("copy",{"png","tiff"},14)
        actual = (work/"clipboard.rgba").read_bytes()
        report.update(clipboardType=kind,clipboardSha256=hashlib.sha256(actual).hexdigest(),
                      exactPixels=sum(actual[i:i+4]==source[i:i+4] for i in range(0,len(source),4)))
        require(source==actual,f"Clipboard mismatch {report}")
    except Exception:
        if (work/"app.log").exists():
            print((work/"app.log").read_text(errors="replace")[-1000:])
        raise
    finally:
        peer.stdin.close()
        if app and app.poll() is None:
            app.terminate()
            try:
                app.wait(5)
            except sp.TimeoutExpired:
                app.kill()
                app.wait(4)
        try:
            peer.wait(4)
        except sp.TimeoutExpired:
            peer.kill()
            peer.wait(4)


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
    out = root/"artifacts/parity"/rid/"mac-portable-missing"
    out.mkdir(parents=True)
    report = dict(rid=rid,version=version,commit=catalog["commit"],archive=entry,offlineProfile=PROFILE,
                  command="--capture-copy",region=[180,180,320,160],pixelFormat="sRGB RGBA8",passed=False,
                  scope="Internal unsigned ZIP, 1x desktop, direct copy only. No Gatekeeper, repair or recording.")
    try:
        with tempfile.TemporaryDirectory(prefix="fpnog-",dir="/private/tmp") as tmp:
            work = Path(tmp)
            home, scratch, dest = work/"home", work/"tmp", work/"测试 离线 包"
            for p in (home,home/"Pictures",scratch,dest):
                p.mkdir(mode=0o700)
            sp.run(["xcrun","clang","-fobjc-arc","-framework","Cocoa","-framework","ApplicationServices",
                    TESTS/"mac_portable_missing.m","-o",work/"peer"],check=True,timeout=65)
            sp.run(["/usr/bin/ditto","-x","-k",archive,dest],check=True,timeout=120)
            bundle = dest/"FlyPin.app"
            binary = bundle/"Contents/MacOS"
            encoder, launcher = binary/"env/bin/ffmpeg", binary/"FlyPin.Save"
            for path in (encoder,launcher):
                require(path.resolve(strict=True)==path and os.access(path,os.X_OK),"Unexpected executable")
            before = snapshot(bundle)
            env = dict(PATH="",HOME=str(home),CFFIXED_USER_HOME=str(home),TMPDIR=str(scratch)+"/",
                       LANG="en_US.UTF-8",DOTNET_MULTILEVEL_LOOKUP="0")
            report["connections"] = network_check(home,env)
            held = work/"held-encoder.bin"
            require(not os.path.lexists(held),"Unexpected existing backup")
            report["encoderBefore"] = sha(encoder)
            encoder.rename(held)
            try:
                require(not os.path.lexists(encoder) and sha(held)==report["encoderBefore"],"Encoder still present")
                check(work,home,launcher,env,report)
                require(not os.path.lexists(encoder),"Encoder reappeared")
                report["missingBeforeAndAfter"] = True
            finally:
                require(not os.path.lexists(encoder),"Refusing to overwrite new encoder")
                held.rename(encoder)
                report["encoderRestored"] = sha(encoder)
                # Moving a file necessarily changes its parent directory mtime.
                after = snapshot(bundle)
                parent = str(encoder.parent.relative_to(bundle))
                require(after[parent][1:]==before[parent][1:],"Encoder directory changed")
                require(sha(encoder)==report["encoderBefore"] and os.access(encoder,os.X_OK)
                        and {**after,parent:before[parent]}==before,"Bundle restoration failed")
            report["passed"] = True
            print(f"::notice title=Mac offline direct copy::{rid} PASS {report['clipboardType']} "
                  f"320x160 exact 51200 pixels {report['clipboardSha256']} restored {report['encoderRestored']}")
    finally:
        (out/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")


if __name__=="__main__":
    main()

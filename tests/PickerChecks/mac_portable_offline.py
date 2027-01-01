"""First document launch and OCR using only a freshly extracted Mac desktop ZIP."""
import hashlib
import json
import os
from pathlib import Path
import platform
import shutil
import socket
import subprocess as sp
import sys
import tempfile
import time


# Restrict IP connections for these processes and their descendants. Preserve
# local Unix sockets used by the desktop activation channel and WindowServer.
PROFILE = '(version 1) (allow default) (deny network* (remote ip "*:*"))'
OFFLINE = ["/usr/bin/sandbox-exec", "-p", PROFILE]
TESTS = Path(__file__).resolve().parent


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def sha(path):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def snapshot(bundle):
    # A runtime write inside .app is a failure even if no file is added.
    return {str(p.relative_to(bundle)): (p.stat().st_mtime_ns, p.stat().st_mode,
                                         sha(p) if p.is_file() else None) for p in bundle.rglob("*")}


def run(command, home, env, timeout=40):
    result = sp.run(command, cwd=home, env=env, stdin=sp.DEVNULL, capture_output=True, timeout=timeout)
    require(result.returncode == 0, f"{Path(command[0]).name} {result.returncode}: "+
            result.stderr.decode(errors="replace")[-900:])
    return result.stdout.decode("utf-8")


def network_check(home, env):
    # Only loopback, with a known live server as a positive control. A
    # refusal, missing listener or generic timeout cannot count as a denial.
    checks = {}
    probe = ("import errno,socket,sys; s=socket.socket(getattr(socket,sys.argv[1])); s.settimeout(2); "
             "n=s.connect_ex((sys.argv[2],int(sys.argv[3]))); print(errno.errorcode.get(n,str(n)))")
    for family, host in [(socket.AF_INET,"127.0.0.1"),(socket.AF_INET6,"::1")]:
        with socket.socket(family) as server:
            server.bind((host,0))
            server.listen(2)
            command = [sys.executable,"-I","-B","-c",probe,family.name,host,str(server.getsockname()[1])]
            require(run(command,home,env).strip()=="0", "Loopback control failed")
            status = run(OFFLINE+command,home,env).strip()
            require(status in ("EPERM","EACCES"), f"Child sandbox did not block {host}: {status}")
            checks[host] = status
    print("::notice title=Mac child IP isolation::"+json.dumps(checks))
    return checks


def observe(process, observer, launcher, profile, log):
    deadline = time.monotonic()+26
    stable = None
    while True:
        require(process.poll() is None, f"Desktop exited {process.returncode}: "+log.read_text(errors="replace")[-720:])
        observation = sp.run([observer,str(process.pid),launcher], timeout=5, capture_output=True, text=True)
        if observation.returncode == 0 and (profile/".bundle-active").is_file() and (profile/"data").is_dir():
            if stable == observation.stdout:
                break
            stable = observation.stdout
        else:
            stable = None
        if time.monotonic() > deadline:
            raise RuntimeError(f"Window probe={observation.returncode} profile={profile.is_dir()} "
                               f"data={(profile/'data').is_dir()} stderr={observation.stderr[:200]} "
                               f"app={log.read_text(errors='replace')[-580:]}")
        time.sleep(.4)
    pid, number, width, height, api = stable.split()
    require(int(pid)==process.pid and int(number)>0, "Wrong window owner")
    print(f"::notice title=Mac ZIP workbench::PID {pid} window {number} {width}x{height} via {api} private data")
    # Inspect mappings only for this exact process. Do not retain unrelated
    # system libraries or absolute runner paths in the report.
    output = sp.check_output(["/usr/sbin/lsof","-nP","-p",pid,"-Fn"],timeout=12)
    paths = [Path(os.fsdecode(line[1:])) for line in output.splitlines() if line.startswith(b"n/")]
    required = {"libcoreclr.dylib","libSkiaSharp.dylib","libAvaloniaNative.dylib"}
    optional = {"FlyPin.Core.dll","FlyPin.Save.dll","libhostfxr.dylib","libhostpolicy.dylib","System.Private.CoreLib.dll"}
    loaded = set()
    for p in paths:
        if p.name in required | optional:
            require(p.resolve()==launcher.parent/p.name, f"External runtime loaded: {p.name}")
            loaded.add(p.name)
    require(required <= loaded, f"Missing bundle mapping {sorted(required-loaded)}. Observed {sorted(loaded)}")
    require(process.poll() is None, "Desktop exited during observation")
    return dict(pid=int(pid), window=int(number), size=[int(width),int(height)], title="FlyPin · 截图与复拍",
                titleSource=api, executable="FlyPin.app/Contents/MacOS/FlyPin.Save", loaded=sorted(loaded),
                profile="~/Library/Application Support/FlyPin/data")


def check_ocr(binary, image, home, env):
    node = binary/"env/bin/node"
    script = binary/"env/ocr/ocr.cjs"
    cells = home/"表格 六格.json"
    cells.write_text(json.dumps([[[180*x,90*y,180,90] for x in range(3)] for y in range(2)]))
    command = OFFLINE+[node,script,image]
    plain = run(command,home,env)
    table = json.loads(run(command+[cells],home,env))
    require("".join(plain.split()) == "120350814720560948" and table == [["120","350","814"],["720","560","948"]],
            f"Offline OCR result: {plain[:120]!r}, {table!r}")
    return dict(plain=plain, cells=table, node=run(OFFLINE+[node,"--version"],home,env).strip(),
                engine="env/ocr/ocr.cjs", executable="env/bin/node")


def main():
    folder, version, rid = sys.argv[1:]
    require(sys.platform=="darwin" and os.geteuid()!=0 and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and os.getenv("RID")==rid
            and rid=={"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine())
            and sp.check_output(["/usr/sbin/sysctl","-in","sysctl.proc_translated"]).strip()!=b"1",
            "Requires a hosted native Mac")
    root = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    packages = Path(folder).resolve(strict=True)
    require(packages == root/"artifacts/ci-desktop"/rid, "Expected local candidate directory")
    out = root/"artifacts/parity"/rid/"mac-portable-offline"
    out.mkdir(parents=True)
    catalog = json.loads((packages/"candidate.json").read_bytes())
    require(catalog["commit"] == os.environ["GITHUB_SHA"] and catalog["rid"] == rid
            and catalog["version"]==version and "signingRequest" not in catalog, "Unexpected candidate origin")
    archive = packages/f"FlyPin-{version}-{rid}.zip"
    entry, = (row for row in catalog["artifacts"] if row["path"]==archive.name)
    require(archive.resolve(strict=True)==archive and sha(archive)==entry["sha256"], "Candidate ZIP changed")
    report = dict(rid=rid,version=version,commit=catalog["commit"],archive=entry,offlineProfile=PROFILE,
                  scope="Direct document launch and separate original Node OCR CLI. No Finder install or UI OCR.")
    # Keep TMPDIR short enough for the runtime's local named pipes.
    with tempfile.TemporaryDirectory(prefix="fpzip-",dir="/private/tmp") as tmp:
        work = Path(tmp)
        home, scratch, dest = work/"home", work/"tmp", work/"测试 离线 包"
        for p in (home,scratch,dest):
            p.mkdir(mode=0o700)
        observer = work/"window"
        sp.run(["xcrun","clang","-fobjc-arc","-framework","Cocoa","-framework","ApplicationServices",
                TESTS/"mac_portable_window.m","-o",observer],check=True,timeout=65)
        sp.run(["/usr/bin/ditto","-x","-k",archive,dest],check=True,timeout=120)
        bundle = dest/"FlyPin.app"
        binary = bundle/"Contents/MacOS"
        launcher = binary/"FlyPin.Save"
        for path in (launcher,binary/"env/bin/node",binary/"env/ocr/ocr.cjs",binary/"env/bin/ffmpeg"):
            require(path.resolve(strict=True)==path, "Unexpected link in candidate")
        before = snapshot(bundle)
        env = dict(PATH="", HOME=str(home), CFFIXED_USER_HOME=str(home), TMPDIR=str(scratch)+"/",
                   LANG="en_US.UTF-8", DOTNET_MULTILEVEL_LOOKUP="0")
        report["connections"] = network_check(home,env)
        image = home/"首次 打开.png"
        shutil.copyfile(TESTS/"ocr-cell-sample.png",image)
        profile = home/"Library/Application Support/FlyPin"
        require(not profile.exists(), "Expected empty user profile")
        log = work/"app.log"
        with log.open("wb") as handle:
            app = sp.Popen(OFFLINE+[launcher,image],env=env,cwd=home,stdin=sp.DEVNULL,stdout=handle,stderr=sp.STDOUT)
            try:
                report["desktop"] = observe(app,observer,launcher,profile,log)
            finally:
                if app.poll() is None:
                    app.terminate()
                    try:
                        app.wait(5)
                    except sp.TimeoutExpired:
                        app.kill()
                        app.wait(5)
        report["ocr"] = check_ocr(binary,image,home,env)
        report["ffmpeg"] = run(OFFLINE+[binary/"env/bin/ffmpeg","-version"],home,env).splitlines()[0]
        require(report["ffmpeg"].startswith("ffmpeg version "), "No packaged FFmpeg version")
        require(snapshot(bundle)==before, "Application tree changed on first launch or OCR")
        report["bundleUnchanged"] = True
        (out/"report.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
        print(f"::notice title=Mac offline ZIP::{rid} {version} PASS {entry['sha256']} "
              f"loads={report['desktop']['loaded']} OCR={report['ocr']['cells']} {report['ocr']['node']} "
              f"{report['ffmpeg'][:64]} empty PATH, bundle unchanged")


if __name__=="__main__":
    main()

"""Two non-listening loopback queues on a fresh Mac runner. Never submit a job."""
import os
from pathlib import Path
import platform
import socket
import subprocess as sp
import sys
import time

import traceback
def report(kind, error, tb):
    print("::error::" + " ".join("".join(traceback.format_exception(kind,error,tb))[-610:].split()))
    sys.__excepthook__(kind,error,tb)
sys.excepthook = report
env = os.environ
rid = env["RID"]
if not __debug__ or sys.platform != "darwin" or os.getuid() == 0:
    raise SystemExit("Isolated unprivileged Mac check with assertions required")
assert env.get("RUNNER_ENVIRONMENT") == "github-hosted" and env.get("GITHUB_ACTIONS") == "true"
assert env.get("RUNNER_OS") == "macOS" and {"arm64":"osx-arm64","x86_64":"osx-x64"}[platform.machine()] == rid
workspace = Path(env["GITHUB_WORKSPACE"]).resolve(strict=True)
assert workspace == Path.cwd() and not env.get("CUPS_SERVER") and not env.get("LPDEST") and not env.get("PRINTER")
root = workspace/"artifacts/parity"/rid
out = root/"mac-print-selection"
ax = Path(env["RUNNER_TEMP"])/"mac-print-cancel"
app = workspace/"artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
assert ax.is_file() and app.is_file() and not out.exists()
root.mkdir(parents=True,exist_ok=True)
server = "/private/var/run/cupsd"
child = dict(env, LC_ALL="C", CUPS_SERVER=server, FLYPIN_CHECK_INCREMENT="hosted-print",
             FLYPIN_PRINT_LOCAL="1", FLYPIN_MAC_PRINT_CANCEL="1", FLYPIN_PRINT_ENTRY="selection")
queues = ("FlyPinLetter", "FlyPinA4")
created = []
sockets = []

def run(*cmd):
    p = sp.run(cmd, env=child, capture_output=True, text=True, timeout=15)
    if p.stderr.strip():
        print(p.stderr.strip()[:600])
    if p.returncode:
        raise RuntimeError(f"{cmd[0]} {cmd[1:]} failed ({p.returncode}) {p.stdout[:300]}")
    return p.stdout.strip()

def admin(*args):
    run("/usr/bin/sudo","-n","/usr/sbin/lpadmin","-h",server,*args)

def status(*args):
    return run("/usr/bin/lpstat","-h",server,*args)

def verify(stage):
    devices = status("-v").splitlines()
    assert sorted(devices) == sorted(f"device for {q}: {uri}" for q,uri in created),devices
    assert status("-d").split()[-1] == queues[0]
    jobs = [status("-W","all","-o",q) for q in queues]
    assert not any(jobs), "unexpected CUPS job"
    print(f"::notice title=Mac F03-23::{stage} {devices} default={queues[0]} jobs=0/0")

try:
    assert "running" in status("-r") and Path(server).is_socket()
    assert not status("-e") and not status("-W","all","-o"),"Expected fresh runner without printers or jobs"
    for q,paper in zip(queues,("Letter","A4")):
        sock = socket.socket()
        sockets.append(sock)
        sock.bind(("127.0.0.1",0)) # occupy port, never listen or accept
        uri = "socket://127.0.0.1:"+str(sock.getsockname()[1])
        admin("-p",q,"-E","-D",q,"-v",uri,"-m","drv:///sample.drv/generic.ppd",
              "-o","printer-is-shared=false","-o","PageSize="+paper)
        created.append((q,uri))
    admin("-d",queues[0])
    verify("before")
    with sp.Popen(["dotnet",app,out],env=child,stdin=sp.DEVNULL) as p:
        try:
            with (root/"mac-print-ax.txt").open("x") as log:
                driver = sp.run([ax,str(p.pid)],env=child,stdout=log,stderr=sp.STDOUT,timeout=42)
            trace = (root/"mac-print-ax.txt").read_text()
            print("::notice::" + " ".join(trace[-1150:].split()))
            driver.check_returncode()
            assert "CANCELLED FlyPinA4" in trace
            assert p.wait(timeout=15) == 0
        finally:
            if p.poll() is None:
                p.kill()
                p.wait(timeout=5)
    time.sleep(1)
    verify("after AX cancellation")
    checks = (out/"checks.txt").read_text().splitlines()
    assert checks[-1:] == ["PASS"] and any("selection returned to original UI" in s for s in checks)
    print("::notice title=Mac F03-23::selection changed to FlyPinA4, cancelled, returned, no jobs")
finally:
    for q,uri in reversed(created):
        if status("-v",q) == f"device for {q}: {uri}":
            admin("-x",q)
    for sock in sockets:
        sock.close()

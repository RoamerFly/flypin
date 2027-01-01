"""Real AppKit controls, only two private, local CUPS queues on a fresh hosted Mac."""
import os
from pathlib import Path
import platform
import select
import socket
import subprocess as sp
import sys
import threading
import time
import traceback


def report(kind, error, tb):
    print("::error::" + " ".join("".join(traceback.format_exception(kind,error,tb))[-790:].split()))
    sys.__excepthook__(kind,error,tb)


sys.excepthook = report
env = os.environ
if not __debug__ or sys.platform != "darwin" or os.getuid() == 0:
    raise SystemExit("Isolated unprivileged Mac check with assertions required")
assert env.get("RUNNER_ENVIRONMENT") == "github-hosted" and env.get("GITHUB_ACTIONS") == "true"
rid = env["RID"]
assert env.get("RUNNER_OS") == "macOS" and {"arm64":"osx-arm64","x86_64":"osx-x64"}[platform.machine()] == rid
entry = env["FLYPIN_PRINT_ENTRY"]
assert entry in ("selection","board","pin")
skip_cancel = env.get("FLYPIN_MAC_PRINT_SKIP_CANCEL","0")
assert skip_cancel in ("0","1")
workspace = Path(env["GITHUB_WORKSPACE"]).resolve(strict=True)
assert workspace == Path.cwd() and not any(env.get(k) for k in ("CUPS_SERVER","LPDEST","PRINTER"))
root = workspace/"artifacts/parity"/rid
ax = Path(env["RUNNER_TEMP"])/"mac-print-cancel"
app = workspace/"artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
assert ax.is_file() and not ax.is_symlink() and app.is_file()
root.mkdir(parents=True,exist_ok=True)
server = "/private/var/run/cupsd"
child = dict(env, LC_ALL="C", CUPS_SERVER=server, FLYPIN_CHECK_INCREMENT="hosted-print",
             FLYPIN_PRINT_LOCAL="1", FLYPIN_MAC_PRINT_LOOPBACK="1")
queues = ("FlyPinLetter","FlyPinA4")
created = []
sockets = []
received = [[],[]]
errors = []

# PDF-capable local printer. No executable filters, shell commands, drivers or remote URLs.
ppd = """*PPD-Adobe: "4.3"
*FormatVersion: "4.3"
*FileVersion: "1.0"
*LanguageVersion: English
*LanguageEncoding: ISOLatin1
*PCFileName: "FLYPIN.PPD"
*Manufacturer: "FlyPin"
*Product: "(FlyPin Local)"
*ModelName: "FlyPin Local"
*NickName: "FlyPin Local Color PDF"
*ShortNickName: "FlyPin PDF"
*ColorDevice: True
*DefaultColorSpace: RGB
*FileSystem: False
*LanguageLevel: "3"
*PSVersion: "(3010.000) 0"
*cupsFilter: "application/vnd.cups-pdf 0 -"
*OpenUI *PageSize/Media Size: PickOne
*OrderDependency: 10 AnySetup *PageSize
*DefaultPageSize: MEDIA
*PageSize A4/A4: "<</PageSize[595 842]>>setpagedevice"
*PageSize Letter/US Letter: "<</PageSize[612 792]>>setpagedevice"
*CloseUI: *PageSize
*OpenUI *PageRegion/Media Region: PickOne
*OrderDependency: 10 AnySetup *PageRegion
*DefaultPageRegion: MEDIA
*PageRegion A4/A4: "<</PageSize[595 842]>>setpagedevice"
*PageRegion Letter/US Letter: "<</PageSize[612 792]>>setpagedevice"
*CloseUI: *PageRegion
*DefaultImageableArea: MEDIA
*ImageableArea A4: "0 0 595 842"
*ImageableArea Letter: "0 0 612 792"
*DefaultPaperDimension: MEDIA
*PaperDimension A4: "595 842"
*PaperDimension Letter: "612 792"
*DefaultResolution: 300dpi
"""


def run(*cmd):
    p = sp.run(cmd,env=child,capture_output=True,text=True,timeout=12)
    if p.stderr.strip():
        print(p.stderr.strip()[:600])
    if p.returncode:
        raise RuntimeError(f"{cmd[0]} {cmd[1:]} failed ({p.returncode}) {p.stdout[:300]}")
    return p.stdout.strip()


def admin(*args):
    run("/usr/bin/sudo","-n","/usr/sbin/lpadmin","-h",server,*args)


def status(*args):
    return run("/usr/bin/lpstat","-h",server,*args)


def verify(stage, count=0):
    assert len(created)==len(sockets)==2 and not errors,errors
    expected = []
    for sock,(q,uri) in zip(sockets,created):
        ip,port = sock.getsockname()
        assert ip=="127.0.0.1" and sock.fileno() >= 0
        with socket.create_connection((ip, port), timeout=2) as probe:
            assert probe.getpeername() == sock.getsockname()
        assert uri==f"socket://127.0.0.1:{port}"
        expected.append(f"device for {q}: {uri}")
    assert sorted(status("-e").splitlines())==sorted(queues)
    # macOS can select the most recently used printer after a confirmed job.
    default = status("-d").split()[-1]
    assert default in queues and (count == 1 or default == queues[0]), default
    jobs = status("-W","all","-o").splitlines()
    assert len(jobs)==count and all(j.startswith(queues[1]+"-") for j in jobs),jobs
    assert [len(r) for r in received]==[0,count]
    devices = status("-v").splitlines()
    assert sorted(devices)==sorted(expected),devices
    print(f"::notice title=Mac F03-23::{entry} {stage} {devices} default={default} jobs=0/{count}")


def receive(index,sock):
    try:
        while True:
            connection,peer = sock.accept()
            with connection:
                assert peer[0]=="127.0.0.1"
                connection.settimeout(2)
                body = bytearray()
                while True:
                    try:
                        chunk = connection.recv(65536)
                    except socket.timeout:
                        break
                    if not chunk:
                        break
                    body.extend(chunk)
                    assert len(body)<=16*1024*1024
                if body:
                    received[index].append(bytes(body))
    except Exception as error:
        errors.append(repr(error))


def drive(pid,mode):
    path = root/f"mac-print-{entry}-{mode}-ax.txt"
    with path.open("x") as log, sp.Popen([ax,str(pid),mode],env=child,stdout=sp.PIPE,stdin=sp.PIPE,
                                         stderr=log,text=True) as driver:
        try:
            if mode=="submit":
                assert select.select([driver.stdout],[],[],39)[0],"AX ready timeout"
                assert driver.stdout.readline().strip()==f"READY {pid} FlyPinA4","no exact AX selection"
                # The driver cannot press Print without this one-use reply from its owning parent.
                verify("immediately before confirmation")
                driver.stdin.write(f"LOCAL {pid} FlyPinA4\n")
                driver.stdin.flush()
            assert driver.wait(timeout=40 if mode=="cancel" else 12)==0,"AX driver failed"
        finally:
            if driver.poll() is None:
                driver.kill()
                driver.wait(timeout=5)
            trace=path.read_text()
            orientation=" | ".join(line for line in trace.splitlines() if line.startswith("orientation "))
            print(f"::notice title=Mac F03-23 AX::{orientation[:1200]}")
            print("::notice::"+" ".join(trace[-1450:].split()))
    assert ("CANCELLED" if mode=="cancel" else "SUBMITTED")+" FlyPinA4" in trace


def exercise(mode):
    out = root/f"mac-print-{entry}-{mode}"
    assert not out.exists()
    verify("before "+mode)
    log=root/f"mac-print-{entry}-{mode}-result.txt"
    with log.open("x") as output, sp.Popen(["dotnet",app,out],env=child,stdin=sp.DEVNULL,stdout=output) as p:
        try:
            drive(p.pid,mode)
            assert p.wait(timeout=25)==0
        finally:
            if p.poll() is None:
                p.kill()
                p.wait(timeout=5)
    native=log.read_text()
    print(native)
    if mode=="submit":
        expected_dir = "0" if entry=="pin" else "1"
        assert all(f"{stage}={expected_dir}(" in native for stage in ("initial","before","after")),native
    checks=(out/"checks.txt").read_text().splitlines()
    assert checks[-1:]==["PASS"] and any(entry+" returned to original UI" in s for s in checks)
    if mode=="cancel":
        time.sleep(1)
        verify("after cancellation")
        return
    limit=time.monotonic()+25
    while time.monotonic()<limit and (not received[1] or status("-W","not-completed","-o")):
        time.sleep(.4)
    print("::notice::"+" ".join((status("-p")+" "+status("-W","all","-o")).split())[:450])
    assert not status("-W","not-completed","-o"),"Pending local job"
    verify("after submission",1)
    payload=received[1][0]
    assert payload.startswith(b"%PDF-"),repr(payload[:32])
    (out/"received.pdf").write_bytes(payload)
    check=sp.run([ax,"--verify-pdf",out/"received.pdf",entry],env=child,capture_output=True,text=True,timeout=12)
    details=" ".join(check.stdout.split())
    print(f"::notice title=Mac F03-23 page::{entry} {details} bytes={len(payload)}")
    if check.returncode:
        raise RuntimeError(f"Native PDF check {check.returncode}: {details} {check.stderr[:250]}")


try:
    assert "running" in status("-r") and Path(server).is_socket()
    assert not status("-e") and not status("-W","all","-o"),"Expected fresh runner without printers or jobs"
    for index,(q,paper) in enumerate(zip(queues,("Letter","A4"))):
        sock=socket.socket()
        sockets.append(sock)
        sock.bind(("127.0.0.1",0))
        sock.listen(3)
        threading.Thread(target=receive,args=(index,sock),daemon=True).start()
        uri="socket://127.0.0.1:"+str(sock.getsockname()[1])
        path=root/f"mac-print-{q}.ppd"
        path.write_text(ppd.replace("MEDIA",paper),encoding="ascii")
        admin("-p",q,"-E","-D",q,"-v",uri,"-P",str(path),"-o","printer-is-shared=false","-o","PageSize="+paper)
        created.append((q,uri))
    admin("-d",queues[0])
    if entry!="selection" and skip_cancel!="1":
        exercise("cancel")
    exercise("submit")
finally:
    for q,uri in reversed(created):
        if status("-v",q)==f"device for {q}: {uri}":
            admin("-x",q)
    for sock in sockets:
        sock.close()

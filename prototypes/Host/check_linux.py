"""Use an isolated Xvfb desktop with disposable offline packages."""
from pathlib import Path
import hashlib
import re
import os
import shutil
import signal
import subprocess as sp
import sys
import tarfile
import tempfile
import time

base = Path(sys.argv[1]).resolve()
assert os.environ.get("DISPLAY") and "xvfb-run." in os.environ.get("XAUTHORITY","")
source = Path("artifacts/linux-test-0.0.9/FlyPin-0.0.9-linux-x64.tar.gz").resolve()


def wait_for(test, seconds=40):
    until = time.monotonic()+seconds
    while not test():
        if time.monotonic()>until:
            raise TimeoutError("condition not reached")
        time.sleep(.025)


def start_ticks(pid):
    ticks = int(Path(f"/proc/{pid}/stat").read_text().rsplit(")",1)[1].split()[19])
    return str(ticks)


def run(root):
    os.environ.update(HOME=str(root), FLYPIN_XVFB_TEST="1")
    os.environ.pop("WAYLAND_DISPLAY",None)
    app=root/"FlyPin"
    program=app/"FlyPin.Save"
    host=root/"host/FlyPin.Host"
    shutil.copytree(base/"linux-x64",host.parent)
    host.chmod(0o755)
    shutil.copytree(base/"fixtures/linux",root/"incoming")
    with source.open("rb") as f:
        assert hashlib.file_digest(f,"sha256").hexdigest()=="3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81"
        f.seek(0)
        with tarfile.open(fileobj=f) as tar:
            tar.extractall(root,filter="data")
    (root/"flypin").rename(app)
    profile=app/"env/data/switch.txt"
    profile.parent.mkdir(exist_ok=True)
    profile.write_text("saved")
    original=(app/"FlyPin.Save.dll").read_bytes()
    groups=[]

    def call(name,*args,env=None):
        log=root/(name+".log")
        with log.open("wb") as output:
            proc=sp.Popen([host,*args],stdout=output,stderr=sp.STDOUT,cwd=root,env=env,start_new_session=True)
        groups.append(proc)
        return proc,log

    def finish(job,code,expected):
        proc,log=job
        result=proc.wait(65)
        text=log.read_text(errors="replace")
        print(log.name,result,text[:520],flush=True)
        assert result==code and expected in text

    def unchanged():
        assert original==(app/"FlyPin.Save.dll").read_bytes() and profile.read_text()=="saved"

    try:
        finish(call("identity","--apply-after",str(os.getpid()),start_ticks(os.getpid())),1,"身份不符")
        cat=root/"incoming/catalog.json"
        good=cat.read_bytes()
        cat.write_bytes(b"{}")
        finish(call("invalid","--apply"),1,"InvalidDataException")
        cat.write_bytes(good)
        unchanged()
        env=dict(os.environ,DISPLAY=":65533")
        finish(call("early-exit","--apply",env=env),1,"Started candidate")
        unchanged()
        assert list(root.glob("*.reverted"))
        print("PASS early desktop failure rolled back")
        job=call("interrupted","--apply")
        wait_for(lambda: list(root.glob("unpack-*")) or job[0].poll() is not None)
        assert job[0].poll() is None
        job[0].kill()
        job[0].wait()
        finish(call("recover","--recover"),0,"Recovered previous installation")
        unchanged()
        assert list(root.glob("*.interrupted"))
        finish(call("repeat","--recover"),0,"No pending")
        job=call("lost-host","--apply")
        wait_for(lambda: "Started candidate " in job[1].read_text() or job[0].poll() is not None)
        assert job[0].poll() is None, job[1].read_text()
        job[0].send_signal(signal.SIGSTOP)
        child=int(re.search(r"Started candidate (\d+)",job[1].read_text())[1])
        assert Path(f"/proc/{child}/exe").resolve()==program
        time.sleep(2)
        assert (root/".FlyPin.flypin-pending").exists()
        job[0].kill()
        job[0].wait()
        wait_for(lambda: not Path(f"/proc/{child}/exe").exists(),25)
        finish(call("recover-started","--recover"),0,"Recovered previous installation")
        unchanged()
        print("PASS unconfirmed editor exited after host loss, previous installation restored")
        with (root/"old.log").open("wb") as out:
            owner=sp.Popen([program],stdout=out,stderr=out,cwd=app,start_new_session=True)
            groups.append(owner)
        time.sleep(2)
        assert owner.poll() is None
        finish(call("active-legacy","--apply"),1,"仍在运行")
        finish(call("wrong-time","--apply-after",str(owner.pid),"1"),1,"身份不符")
        unchanged()
        job=call("handoff","--apply-after",str(owner.pid),start_ticks(owner.pid))
        wait_for(lambda: "Waiting for" in job[1].read_text() or job[0].poll() is not None)
        assert job[0].poll() is None,job[1].read_text()
        unchanged()
        finish(call("busy","--recover"),1,"IOException")
        owner.terminate()
        owner.wait(10)
        finish(job,0,"Committed 1.0.1")
        assert original!=(app/"FlyPin.Save.dll").read_bytes() and profile.read_text()=="saved"
        time.sleep(1)
        finish(call("active","--recover"),1,"IOException")
        os.killpg(job[0].pid,signal.SIGTERM)
        time.sleep(.6)
        finish(call("current","--apply"),0,"Current")
        start=call("launch","--launch")
        finish(start,0,"Launched FlyPin")
        time.sleep(1.2)
        finish(call("launch-active","--recover"),1,"IOException")
        print("PASS owner exit, real editor confirmation, committed profile and running lock")
        finish(call("backup-active","--backup"),1,"IOException")
        os.killpg(start[0].pid,signal.SIGTERM)
        time.sleep(1)
        profile.write_text("post-upgrade")
        clip=app/"env/temp/after-upgrade.bin"
        clip.parent.mkdir(parents=True,exist_ok=True)
        clip.write_bytes(b"new recording")
        preview=call("preview","--backup")
        finish(preview,0,"仅保留")
        token=re.search(r"Backup ([0-9a-f]{32})",preview[1].read_text())[1]
        finish(call("stale","--rollback","0"*32),1,"重新检查")
        finish(call("undo","--rollback",token),0,"Restored backup")
        unchanged()
        archived=root/(".FlyPin.flypin-"+token+".newer")
        assert (archived/profile.relative_to(app)).read_text()=="post-upgrade"
        assert (archived/clip.relative_to(app)).read_bytes()==b"new recording"
        assert not clip.exists()
        finish(call("repeat-undo","--rollback",token),1,"没有可核验")
        finish(call("after-undo","--recover"),0,"No pending")
        restored=call("open-restored","--launch")
        finish(restored,0,"Launched FlyPin")
        time.sleep(2)
        assert sp.run(["pgrep","-s",str(restored[0].pid),"-x","FlyPin.Save"]).returncode==0
        unchanged()
        print("PASS rollback retained newer profile and recording, old editor reopened")
    finally:
        for proc in groups:
            try:
                os.killpg(proc.pid,signal.SIGKILL)
            except ProcessLookupError:
                pass
            proc.wait()


with tempfile.TemporaryDirectory(prefix="FlyPin host 测试 ") as name:
    run(Path(name))

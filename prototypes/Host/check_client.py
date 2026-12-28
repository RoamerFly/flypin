"""Drive the packaged editor in a private Xvfb session, with no desktop instance outside it."""
import ctypes as c
import fcntl
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess as sp
import sys
import tarfile
import tempfile
import time
from PIL import ImageGrab

base=Path(sys.argv[1]).resolve()
if not os.environ.get("DISPLAY") or "xvfb-run." not in os.environ.get("XAUTHORITY",""):
    raise SystemExit("requires xvfb-run")
os.environ.pop("WAYLAND_DISPLAY",None)
x=c.CDLL("libX11.so.6")
t=c.CDLL("libXtst.so.6")
x.XOpenDisplay.restype=c.c_void_p
d=c.c_void_p(x.XOpenDisplay(None))
assert d
dialog="FlyPin 便携更新"


def window(title):
    for line in sp.check_output(["xwininfo","-root","-tree"],text=True).splitlines():
        if title not in line:
            continue
        xid=int(line.split()[0],16)
        # A picker can disappear between listing the tree and querying the window.
        info=sp.run(["xwininfo","-id",str(xid)],text=True,capture_output=True)
        if info.returncode and str(xid) in sp.check_output(["xwininfo","-root","-tree","-int"],text=True).split():
            info.check_returncode()
        if "IsViewable" in info.stdout:
            return xid, list(map(int,re.search(r"(\d+)x(\d+)\+(-?\d+)\+(-?\d+)",line).groups()))


def wait(test,timeout=45):
    until=time.monotonic()+timeout
    while time.monotonic()<until:
        result=test()
        if result:
            return result
        time.sleep(.1)
    raise TimeoutError(str(test))


def focus(name):
    xid,bounds=wait(lambda:window(name))
    x.XSetInputFocus(d,xid,2,0)
    x.XSync(d,0)
    time.sleep(.4)
    return bounds


def update(key="u"):
    focus("保存图片")
    keys=[0xffe3,0xffe1,ord(key)]
    for state,order in [(1,keys),(0,reversed(keys))]:
        for code in order:
            t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),state,0)
    x.XSync(d,0)


def click(accept,rollback=False):
    title="FlyPin 版本回退" if rollback else dialog
    w,h,left,top=focus(title)
    ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/("rollback.png" if rollback else "confirmation.png"))
    print("confirmation",w,h,"apply" if accept else "cancel",flush=True)
    dx,dy=left+w-(57 if accept else 145),top+h-36
    t.XTestFakeMotionEvent(d,0,dx,dy,0)
    x.XSync(d,0)
    time.sleep(.2)
    for state in (1,0):
        t.XTestFakeButtonEvent(d,1,state,0)
        x.XSync(d,0)
        time.sleep(.1)
    x.XSync(d,0)
    try:
        wait(lambda:not window(title),6)
    except TimeoutError:
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"click-failed.png")
        raise


def locked(path):
    with path.open("r") as f:
        try:
            fcntl.flock(f,fcntl.LOCK_EX|fcntl.LOCK_NB)
            return False
        except BlockingIOError:
            return True


def editors(app,session):
    ids=sp.run(["pgrep","-s",str(session),"-x","FlyPin.Save"],text=True,capture_output=True).stdout.split()
    entries=[Path("/proc")/pid/"exe" for pid in ids]
    found=[]
    for entry in entries:
        try:
            if entry.resolve(strict=True)==app/"FlyPin.Save":
                found.append(entry)
        except (FileNotFoundError,ProcessLookupError):
            continue
    return found


def run(folder):
    os.environ.update(HOME=str(folder),FLYPIN_XVFB_TEST="1")
    with tarfile.open(base/"FlyPin-internal-linux-x64.tar.gz") as archive:
        archive.extractall(folder,filter="data")
    root=folder/"移动 便携"
    (folder/"FlyPin-portable").rename(root)
    app=root/"FlyPin"
    profile=app/"env/data/client.txt"
    profile.parent.mkdir(exist_ok=True)
    profile.write_text("kept")
    payload=base/"fixtures/linux"
    host_lock=root/".FlyPin.host-lock"
    log=folder/"editor.log"
    with log.open("wb") as out:
        launcher=sp.Popen([root/"Start-FlyPin.sh"],stdout=out,stderr=out,start_new_session=True,cwd=folder)
    try:
        assert launcher.wait(10)==0
        focus("保存图片")
        old,=editors(app,launcher.pid)
        print("PASS moved launcher",old.parent.name,flush=True)
        update()
        time.sleep(2)
        assert old.exists() and not window(dialog) and not locked(host_lock)
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"missing.png")
        shutil.copytree(payload,root/"incoming",dirs_exist_ok=True)
        package=next((root/"incoming").glob("*.tar.gz"))
        with package.open("r+b") as f:
            first=f.read(1)
            f.seek(0)
            f.write(bytes([first[0]^1]))
        update()
        wait(lambda:locked(host_lock))
        wait(lambda:not locked(host_lock))
        time.sleep(.5)
        assert old.exists() and not window(dialog)
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"damaged.png")
        print("PASS missing and damaged packages kept original process",flush=True)
        with package.open("r+b") as f:
            f.write(first)
        # A sparse clip consumes almost no blocks here but snapshotting it
        # would exceed the actual free space. Never approve a switch with it.
        clip=app/"env/temp/recording-test/sparse.bin"
        clip.parent.mkdir(parents=True,exist_ok=True)
        with clip.open("xb") as f:
            f.truncate(shutil.disk_usage(root).free+4096)
        try:
            assert clip.stat().st_blocks*512<1048576
            ticks=(old.parent/"stat").read_text().rsplit(")",1)[1].split()[19]
            result=sp.run([root/"host/FlyPin.Host","--client",old.parent.name,ticks],
                          input="",text=True,capture_output=True,timeout=15)
            assert result.returncode==1 and result.stdout.startswith("ERROR 便携更新空间不足"),result
            update()
            time.sleep(2)
            assert old.exists() and profile.read_text()=="kept" and not window(dialog) and not locked(host_lock)
            assert not list(root.glob("unpack-*")) and not (root/".FlyPin.flypin-pending").exists()
            ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"space.png")
            print("PASS sparse recording refused before restart",result.stdout.strip(),flush=True)
        finally:
            clip.unlink()
        # Keep the input pipe open independently of the editor. EOF alone
        # must not be required to release the host when its owner exits.
        for phase in ("extract","ready"):
            pid=old.parent.name
            ticks=(old.parent/"stat").read_text().rsplit(")",1)[1].split()[19]
            with sp.Popen([root/"host/FlyPin.Host","--client",pid,ticks],stdin=sp.PIPE,
                          stdout=sp.PIPE,stderr=sp.PIPE,text=True) as host:
                try:
                    if phase=="extract":
                        wait(lambda:list(root.glob("unpack-*")),12)
                    else:
                        assert host.stdout.readline().startswith("READY ")
                    os.kill(int(pid),signal.SIGKILL)
                    assert host.wait(timeout=7)==1
                    output=host.stdout.read()
                    assert "READY " not in output and "ERROR " in output,output
                finally:
                    if host.poll() is None:
                        host.kill()
            assert not locked(host_lock) and not list(root.glob("unpack-*"))
            assert not list(root.glob("*.old")) and not (root/".FlyPin.flypin-pending").exists()
            assert profile.read_text()=="kept" and not editors(app,launcher.pid)
            with log.open("ab") as out:
                launcher=sp.Popen([root/"Start-FlyPin.sh"],stdout=out,stderr=out,start_new_session=True,cwd=folder)
            assert launcher.wait(10)==0
            focus("保存图片")
            old,=editors(app,launcher.pid)
            print("PASS owner lost during",phase,"host released and original reopened",old.parent.name,flush=True)
        update()
        click(False)
        wait(lambda:not locked(host_lock))
        assert old.exists() and not (root/".FlyPin.flypin-pending").exists() and not list(root.glob("*.old"))
        print("PASS cancel without switching",flush=True)

        def offer():
            image=ImageGrab.grab(xdisplay=os.environ["DISPLAY"])
            # The update strip has a distinct background. Locate it from
            # actual rendered pixels so the click also checks panel placement.
            mask=image.convert("RGB")
            import numpy as np
            pixels=np.asarray(mask)
            yy,xx=np.where((pixels==[229,245,240]).all(axis=2))
            if len(xx)<4000:
                return None
            image.save(base/"offer.png")
            return int(xx.max())-148,int((yy.min()+yy.max())/2)

        dx,dy=wait(offer,10)
        t.XTestFakeMotionEvent(d,0,dx,dy,0)
        x.XSync(d,0)
        time.sleep(.2)
        for state in (1,0):
            t.XTestFakeButtonEvent(d,1,state,0)
            x.XSync(d,0)
            time.sleep(.1)
        skipped=app/"env/data/update-skip.txt"
        wait(lambda:skipped.exists() and skipped.read_text()=="1.0.1",6)
        wait(lambda:not offer(),5)
        assert old.exists() and not locked(host_lock)
        assert profile.read_text()=="kept" and not list(root.glob("*.old"))
        os.kill(int(old.parent.name),signal.SIGTERM)
        wait(lambda:not old.exists())
        with log.open("ab") as out:
            launcher=sp.Popen([root/"Start-FlyPin.sh"],stdout=out,stderr=out,start_new_session=True,cwd=folder)
        assert launcher.wait(10)==0
        focus("保存图片")
        old,=editors(app,launcher.pid)
        time.sleep(2)
        assert not offer() and skipped.read_text()=="1.0.1"
        print("PASS skipped verified version, preserved profile and suppressed restart reminder",flush=True)
        update()
        click(True)
        wait(lambda:not old.exists())
        candidate,=wait(lambda:editors(app,launcher.pid))
        assert candidate!=old and (root/".FlyPin.flypin-pending").exists()
        os.kill(int(candidate.parent.name),signal.SIGKILL)
        wait(lambda:list(root.glob("*.reverted")))
        focus("保存图片")
        wait(lambda:not locked(host_lock))
        old,=editors(app,launcher.pid)
        assert old!=candidate and profile.read_text()=="kept"
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"restored.png")
        print("PASS failed candidate restored the old editor and profile",old.parent.name,flush=True)
        update()
        click(True)
        wait(lambda:not old.exists())
        wait(lambda:list(root.glob("*.committed")))
        focus("保存图片")
        time.sleep(.8)
        new,=editors(app,launcher.pid)
        assert new!=old and list(root.glob("*.committed"))
        backup,=root.glob("*.old")
        assert (backup/"env/data/client.txt").read_text()==profile.read_text()=="kept"
        assert not (root/".FlyPin.flypin-pending").exists() and not list(root.glob("unpack-*"))
        print("PASS real client initiated restart",old.parent.name,new.parent.name,"profile and backup retained")
        update()
        time.sleep(2)
        assert new.exists() and not window(dialog) and not locked(host_lock)
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"current.png")
        print("PASS same version did not restart")
        update("r")
        focus("选择截图区域")
        assert not window("FlyPin 版本回退") and not locked(host_lock)
        for state in (1,0):
            t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,0xff1b),state,0)
        x.XSync(d,0)
        wait(lambda:not window("选择截图区域"),6)
        focus("保存图片")
        print("PASS Ctrl+Shift+R kept recording selection",flush=True)
        profile.write_text("after update")
        clip=app/"env/temp/after-update.bin"
        clip.parent.mkdir(parents=True,exist_ok=True)
        clip.write_bytes(b"recording")
        original=(backup/"FlyPin.Save.dll").read_bytes()
        update("b")
        time.sleep(2)
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"rollback-check.png")
        click(False,True)
        wait(lambda:not locked(host_lock))
        assert new.exists() and backup.is_dir() and profile.read_text()=="after update"
        assert not list(root.glob("*.newer"))
        print("PASS cancelled rollback kept newer session",flush=True)
        updated=(app/"FlyPin.Save.dll").read_bytes()
        update("b")
        click(True,True)
        wait(lambda:not new.exists())
        probe,=wait(lambda:editors(app,launcher.pid))
        assert (root/".FlyPin.flypin-pending").exists() and list(app.glob(".flypin-trial-*"))
        profile.write_text("trial mutation")
        os.kill(int(probe.parent.name),signal.SIGKILL)
        wait(lambda:list(root.glob("*.cancelled")))
        wait(lambda:not locked(host_lock))
        focus("保存图片")
        new,=editors(app,launcher.pid)
        assert new!=probe and (app/"FlyPin.Save.dll").read_bytes()==updated
        assert profile.read_text()=="after update" and clip.read_bytes()==b"recording"
        assert (backup/"env/data/client.txt").read_text()=="kept"
        failed,=root.glob("*.unconfirmed")
        assert (failed/"env/data/client.txt").read_text()=="trial mutation"
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"trial-failed.png")
        print("PASS failed rollback relaunched newer editor",new.parent.name,"without changing backup",flush=True)
        # Lose the private host while the old application is waiting for approval.
        update("b")
        click(True,True)
        wait(lambda:not new.exists())
        probe,=wait(lambda:editors(app,launcher.pid))
        parent=int((probe.parent/"stat").read_text().rsplit(")",1)[1].split()[1])
        assert os.getsid(parent)==launcher.pid
        assert Path("/proc",str(parent),"exe").resolve(strict=True)==root/"host/FlyPin.Host"
        assert list(app.glob(".flypin-trial-*")) and (root/".FlyPin.flypin-pending").is_file()
        os.kill(parent,signal.SIGKILL)
        wait(lambda:not probe.exists(),25)
        assert (root/".FlyPin.flypin-pending").is_file()
        with log.open("ab") as out:
            launcher=sp.Popen([root/"Start-FlyPin.sh"],stdout=out,stderr=out,start_new_session=True,cwd=folder)
        assert launcher.wait(15)==0
        focus("保存图片")
        new,=editors(app,launcher.pid)
        assert (app/"FlyPin.Save.dll").read_bytes()==updated
        assert profile.read_text()=="after update" and clip.read_bytes()==b"recording"
        assert (backup/"env/data/client.txt").read_text()=="kept"
        assert not (root/".FlyPin.flypin-pending").exists() and len(list(root.glob("*.cancelled")))==2
        print("PASS host loss during rollback, launcher recovered newer editor",new.parent.name,flush=True)
        update("b")
        click(True,True)
        time.sleep(1)
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"after-rollback.png")
        wait(lambda:not new.exists())
        wait(lambda:not locked(host_lock))
        focus("保存图片")
        restored,=editors(app,launcher.pid)
        archived,=root.glob("*.newer")
        assert restored!=new and (app/"FlyPin.Save.dll").read_bytes()==original
        assert profile.read_text()=="kept" and not clip.exists()
        assert (archived/profile.relative_to(app)).read_text()=="after update"
        assert (archived/clip.relative_to(app)).read_bytes()==b"recording"
        assert not (root/".FlyPin.flypin-pending").exists()
        update("b")
        time.sleep(1.5)
        assert restored.exists() and not locked(host_lock) and not window("FlyPin 版本回退")
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).save(base/"no-backup.png")
        print("PASS rollback from editor restored",restored.parent.name,"and archived newer data",flush=True)
    finally:
        if window("FlyPin 版本回退") or window(dialog):
            for state in (1,0):
                t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,0xff1b),state,0)
            x.XSync(d,0)
        if host_lock.exists():
            wait(lambda:not locked(host_lock),60)
        print(log.read_text(errors="replace")[-650:])
        for entry in editors(app,launcher.pid):
            try:
                os.kill(int(entry.parent.name),signal.SIGTERM)
            except ProcessLookupError:
                pass
        wait(lambda:not editors(app,launcher.pid),10)


if __name__=="__main__":
    with tempfile.TemporaryDirectory(prefix="FlyPin-client-") as folder:
        run(Path(folder))

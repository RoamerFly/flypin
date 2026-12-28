"""Check startup preference migration and real file access in an isolated Linux bundle."""
from contextlib import contextmanager
import ctypes as c
import os
from pathlib import Path
import shutil
import signal
import struct
import subprocess as sp
import tarfile
import tempfile
import time
import numpy as np
from PIL import ImageGrab
from check_client import base, click, d, editors, focus, t, update, wait, window, x

title="FlyPin 更新设置"


def screen():
    return ImageGrab.grab(xdisplay=os.environ["DISPLAY"])


def offer():
    yy,xx=np.where((np.asarray(screen().convert("RGB"))==[229,245,240]).all(axis=2))
    if len(xx)>=4000:
        return int(xx.max())-148,int((yy.min()+yy.max())/2)


def press(dx,dy):
    t.XTestFakeMotionEvent(d,0,dx,dy,0)
    x.XSync(d,0)
    time.sleep(.2)
    for state in (1,0):
        t.XTestFakeButtonEvent(d,1,state,0)
        x.XSync(d,0)
        time.sleep(.1)


def toggle(cancel=False):
    focus("保存图片")
    keys=[0xffe3,0xffe9,ord("u")]
    for state,order in [(1,keys),(0,reversed(keys))]:
        for code in order:
            t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,code),state,0)
    x.XSync(d,0)
    w,h,left,top=focus(title)
    screen().save(base/"settings.png")
    press(left+30,top+36)
    press(left+w-(99 if cancel else 48),top+h-36)


@contextmanager
def editor(root):
    with (base/"settings-editor.log").open("ab") as out:
        launcher=sp.Popen([root/"Start-FlyPin.sh"],stdout=out,stderr=out,
                          start_new_session=True,cwd=root.parent)
    try:
        assert launcher.wait(10)==0
        focus("保存图片")
        time.sleep(2)
        yield
    finally:
        for proc in editors(root/"FlyPin",launcher.pid):
            os.kill(int(proc.parent.name),signal.SIGTERM)
            wait(lambda:not proc.exists(),10)


def observed(fd):
    result=set()
    while True:
        try:
            buf=os.read(fd,65536)
        except BlockingIOError:
            return result
        # File watches have no child name.
        for wd,mask,_,length in struct.iter_unpack("iIII",buf):
            assert mask==0x20 and length==0
            result.add(wd)


def run(folder,fd,libc):
    os.environ.update(HOME=str(folder),FLYPIN_XVFB_TEST="1")
    with tarfile.open(base/"FlyPin-internal-linux-x64.tar.gz") as archive:
        archive.extractall(folder,filter="data")
    root=folder/"FlyPin-portable"
    data=root/"FlyPin/env/data"
    data.mkdir(exist_ok=True)
    xml=data/"settings.xml"
    original=b"<Preferences><CheckUpdatesOnStartup>false</CheckUpdatesOnStartup><SkippedUpdateVersion>1.0.0</SkippedUpdateVersion></Preferences>"
    xml.write_bytes(original)
    startup=data/"update-startup.txt"
    skipped=data/"update-skip.txt"
    skipped.write_text("1.0.0")
    incoming=root/"incoming"
    shutil.copytree(base/"fixtures/linux",incoming,dirs_exist_ok=True)
    catalog,asset=[libc.inotify_add_watch(fd,os.fsencode(path),0x20) for path in
                   (incoming/"catalog.json",next(incoming.glob("*.tar.gz")))]
    assert min(catalog,asset)>0
    with editor(root):
        assert not observed(fd) and not offer()
        toggle(cancel=True)
        wait(lambda:not window(title),5)
        assert not startup.exists() and not observed(fd)
        print("PASS legacy disabled and cancel, no file opens")
        data.chmod(0o555)
        try:
            toggle()
            time.sleep(.5)
            screen().save(base/"readonly.png")
            dialog, bounds = window(title)
            for attempt in range(2):
                focus(title)
                for state in (1,0):
                    t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,0xffbe),state,0)
                x.XSync(d,0)
                picker="选择截图区域"
                focus(picker)
                for state in (1,0):
                    t.XTestFakeKeyEvent(d,x.XKeysymToKeycode(d,0xff1b),state,0)
                x.XSync(d,0)
                wait(lambda:not window(picker),6)
                assert window(title)==(dialog,bounds)
            print("PASS read-only error F1, Escape, F1 retained the same settings dialog")
            assert window(title) and not startup.exists() and xml.read_bytes()==original
            assert not list(data.glob("update-*.tmp")) and not observed(fd)
        finally:
            data.chmod(0o755)
        w,h,left,top=focus(title)
        press(left+w-48,top+h-36)
        point=wait(offer,10)
        assert startup.read_text()=="1" and observed(fd)=={catalog,asset}
        print("PASS read-only save, retry, verified offer")
        data.chmod(0o555)
        try:
            press(*point)
            time.sleep(.5)
            assert offer() and skipped.read_text()=="1.0.0"
        finally:
            data.chmod(0o755)
        press(*offer())
        wait(lambda:not offer(),5)
        assert skipped.read_text()=="1.0.1" and xml.read_bytes()==original
        toggle()
        wait(lambda:not window(title),5)
        assert startup.read_text()=="0"
        print("PASS read-only skip, retry and disable")
    migrated=original.replace(b"false",b"true").replace(b"1.0.0",b"1.0.1")
    xml.write_bytes(migrated)
    with editor(root):
        assert not observed(fd) and not offer()
        update()
        click(False)
        assert observed(fd)=={catalog,asset}
        print("PASS local off overrides XML, manual review still works")
    startup.unlink()
    skipped.write_text("broken")
    with editor(root):
        assert observed(fd)=={catalog} and not offer()
        assert xml.read_bytes()==migrated and skipped.read_text()=="broken"
        print("PASS legacy skip fallback, payload unopened")
    xml.write_bytes(b"<Preferences>")
    with editor(root):
        assert not observed(fd) and not offer()
        toggle()
        wait(offer,10)
        assert observed(fd)=={catalog,asset} and xml.read_bytes()==b"<Preferences>"
        print("PASS malformed legacy XML, explicit opt-in restores check")


if __name__=="__main__":
    assert os.geteuid()!=0, "permissions test needs a non-root user"
    libc=c.CDLL(None,use_errno=True)
    fd=libc.inotify_init1(os.O_NONBLOCK|os.O_CLOEXEC)
    assert fd>=0
    try:
        with tempfile.TemporaryDirectory(prefix="FlyPin-offer-") as folder:
            run(Path(folder),fd,libc)
    finally:
        os.close(fd)

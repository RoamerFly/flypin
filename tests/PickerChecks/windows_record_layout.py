"""F09-15. Temporary, enumerated Windows modes on a disposable runner only."""
import ctypes as c
from ctypes import wintypes as w
import hashlib
import os
from pathlib import Path
import re
import subprocess as sp
import sys
import threading
import time


def require(ok,message):
    if not ok:
        raise RuntimeError(message)


require(sys.platform=="win32" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and
        os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_OS")=="Windows" and
        os.getenv("GITHUB_RUN_ID","").isdigit(), "Only a disposable hosted Windows Actions job is allowed")
u=c.WinDLL("user32",use_last_error=True)
u.SetProcessDpiAwarenessContext(c.c_void_p(-4))


class Mode(c.Structure):
    # DEVMODEW. Keep driver-private bytes out of calls changing the mode.
    _fields_=[("name",w.WCHAR*32),("spec",w.WORD),("driver",w.WORD),("size",w.WORD),
              ("extra",w.WORD),("fields",w.DWORD),("settings",c.c_byte*16),("print",c.c_short*5),
              ("form",w.WCHAR*32),("dpi",w.WORD),("bits",w.DWORD),("width",w.DWORD),
              ("height",w.DWORD),("flags",w.DWORD),("hz",w.DWORD),("tail",w.DWORD*8)]


def query(index=-1):
    buffer=c.create_string_buffer(0xfffc)
    for available in (len(buffer)-c.sizeof(Mode),0):
        dev=Mode.from_buffer(buffer)
        c.memset(c.byref(dev),0,c.sizeof(dev))
        dev.size,dev.extra=c.sizeof(Mode),available
        if not u.EnumDisplaySettingsW(None,w.DWORD(index),c.byref(dev)):
            continue
        require(Mode.hz.offset+4<=dev.size<=c.sizeof(Mode) and dev.size+dev.extra<=len(buffer),
                "Unrecognized public display mode")
        return dev.width,dev.height,dev.bits,dev.flags,dev.hz


def matches(mode):
    return query()==mode and u.GetSystemMetrics(80)==1 and (u.GetSystemMetrics(0),u.GetSystemMetrics(1))==mode[:2]


def request(mode,test):
    dev=Mode(size=c.sizeof(Mode),fields=0x7c0000)
    dev.width,dev.height,dev.bits,dev.flags,dev.hz=mode
    # CDS_TEST or a dynamic change only. No registry, scaling or topology changes.
    return u.ChangeDisplaySettingsExW(None,c.byref(dev),None,2 if test else 0,None)


def preflight():
    original=query()
    require(original and original[:3]==(1024,768,32) and not original[3]&2 and matches(original),
            "Expected one progressive 1024x768 hosted desktop")
    modes=[]
    for i in range(4096):
        item=query(i)
        if not item:
            break
        modes.append(item)
    else:
        raise RuntimeError("Unexpected display mode count")
    require(original in modes and request(original,True)==0,"Initial mode cannot be restored safely")
    options=sorted((m for m in modes if m[:2]==(1920,1080) and m[2:4]==original[2:4]),
                   key=lambda m:m[4]!=original[4])
    chosen=next((m for m in options if request(m,True)==0),None)
    require(chosen, "No compatible, listed 1920x1080 mode passed CDS_TEST")
    return original,chosen


def change(target):
    require(request(target,True)==0 and request(target,False)==0,"Temporary display change rejected")
    deadline=time.monotonic()+5
    while not matches(target) and time.monotonic()<deadline:
        time.sleep(.05)
    require(matches(target),"Temporary display change not confirmed")


def restore(original):
    for _ in range(2):
        if matches(original):
            return
        try:
            change(original)
        except RuntimeError:
            time.sleep(.3)
    require(matches(original),"Hosted display could not be restored")


class Layout:
    def __init__(self,original,expanded,resume,combined=False):
        self.combined=combined
        self.original,self.expanded,self.resume=original,expanded,resume

    def preserved(self):
        if self.combined and (not self.raw.is_file() or self.raw_hash!=hashlib.sha256(self.raw.read_bytes()).digest()):
            return False
        return list(self.session.glob("clip-*.mkv"))==[self.clip] and self.digest==hashlib.sha256(self.clip.read_bytes()).digest()

    def check_resumed(self):
        require(self.preserved() and len(list(self.session.glob("pending-000001-*.part.mkv")))==1,
                "Resuming changed the first clip or started a different session")

    def interrupt(self,app,bar,guard,paint,question=None):
        from windows_record_bar import win, pid, row, wait, note, settle
        sessions=list((app/"env/temp").glob(".FlyPin-*"))
        require(len(sessions)==1 and len(list(sessions[0].glob("pending-000000-*.part.mkv")))==1 and
                not list(sessions[0].glob("clip-*.mkv")), "Expected a single unsealed recording")
        self.session=sessions[0]

        def status(restored):
            guard()
            state=row("state")
            current=row("layout")
            message="屏幕布局已恢复·点继续录制，或停止并剪辑" if restored else "屏幕布局已变化·恢复原布局后可继续，也可停止并剪辑"
            if restored and self.combined:
                message="屏幕布局已恢复·编码器已中断，点继续重试或停止并剪辑"
            if state!=[str(bar),message,"shown=True","f8=False"] or current!=[
                    "1024x768" if restored else "1920x1080",f"继续={restored}",f"重录={restored}","停止并剪辑=True"]:
                return None
            buttons=row("buttons")
            if not (len(buttons)==3 and (buttons[0]!="-")==restored and buttons[1]!="-"):
                return None
            require((bar,"FlyPin · 录屏") in win.visible() and pid(bar)==win.process.pid,
                    "Controller lost during display change")
            return buttons

        guard()
        require(matches(self.original),"Initial monitor configuration changed unexpectedly")
        if self.combined:
            settle(.75,guard)
            (app.parent/"exit.request").touch(exist_ok=False)
            wait(lambda:(app.parent/"exit.accepted").exists(),"armed live encoder",4)
        if question:
            require(u.GetForegroundWindow()==question and pid(question)==win.process.pid and
                    (question,"重新录制") in win.visible(), "Retake question disappeared before layout change")
        change(self.expanded)
        if question:
            wait(lambda:not u.IsWindow(c.c_void_p(question)), "automatic cancellation of retake on layout loss",8)
            note("F09-15 retake prompt closed without input on actual display change")
        buttons=wait(lambda: status(False),"real layout loss and automatic pause",18)
        clips=list(self.session.glob("clip-*.mkv"))
        if self.combined:
            receipt=(app.parent/"exit.result").read_text()
            require(re.fullmatch(r"exit=93 progress=[0-9]+",receipt),receipt)
            self.raw,=self.session.glob("pending-000000-*-limit*.part.mkv")
            self.raw_hash=hashlib.sha256(self.raw.read_bytes()).digest()
            note("F09-15 concurrent loss "+receipt+" preserved limit fragment")
        require(len(clips)==1 and (self.combined or not list(self.session.glob("*.part.mkv"))), "Expected a single sealed clip")
        self.clip=clips[0]
        name=re.fullmatch(r"clip-000000-(\d{10})\.mkv",self.clip.name)
        require(name and self.clip.stat().st_size>0 and int(name[1])>=6,"Invalid first clip")
        self.first_frames=int(name[1])
        self.digest=hashlib.sha256(self.clip.read_bytes()).digest()
        note(f"F09-15 automatic pause {' '.join(row('layout'))} sealed {self.first_frames} real frames")
        paint(1)
        settle(.45,guard)
        require(status(False) and self.preserved() and not list(self.session.glob("pending-000001-*.part.mkv")),
                "Lost-layout pause did not persist")
        if not self.resume and not question:
            return buttons
        change(self.original)
        buttons=wait(lambda: status(True),"restored monitor requires explicit Continue",14)
        settle(.65,guard)
        require(status(True) and self.preserved() and not list(self.session.glob("pending-000001-*.part.mkv")),
                "Layout recovery prematurely resumed or rewrote the first clip")
        note(f"F09-15 restored and waiting {' '.join(row('layout'))}, first clip byte-identical")
        if question:
            require(list((app/"env/temp").glob(".FlyPin-*"))==[self.session] and
                    not list(self.session.glob("*.part.mkv")) and not row("editing") and
                    not any(t=="重新录制" for _,t in win.visible()), "Unexpected replacement, resume or editor")
            note("F09-15 original take only, stop and edit without resuming")
            return buttons
        paint(2)
        return buttons


def worker(modes,encoder_exit):
    sys.path.insert(0,str(Path(__file__).resolve().parent))
    from windows_record_bar import check_host,run,events,win,note
    check_host()
    failures=[]
    for mode in modes:
        original,expanded=preflight()
        full=mode=="full"
        if not full:
            note(f"F09-15 {mode} single hosted display CDS_TEST passed {original} -> {expanded}")
        timer=threading.Timer(125,win.abort,args=(mode,))
        timer.daemon=True
        timer.start()
        try:
            if full:
                run("full")
            elif mode.startswith("quick-"):
                run(mode,Layout(original,expanded,False))
            else:
                run("layout-"+mode,Layout(original,expanded,mode.endswith("resume"),mode.startswith("both-")))
        except Exception as ex:
            detail=[s for s in events() if s.startswith("real ")][-9:] if win.process else []
            note(f"FAIL {'F09-09' if full else 'F09-15'} {mode} {ex} {detail}")
            failures.append(mode)
        finally:
            restore(original)
            timer.cancel()
            if not full:
                note(f"F09-15 {mode} restored and verified {original}")
    if encoder_exit:
        win.process=None
        from windows_encoder_exit import exercise
        exercise(["stop","resume"])
    require(not failures,"Windows recording failed "+",".join(failures))
    note("PASS")


def main():
    measuring=sys.argv[1:2]==["--measure"]
    args=sys.argv[2:] if measuring else sys.argv[1:]
    encoder_exit=args[-1:]==["--encoder-exit"]
    modes=args[:-1] if encoder_exit else args
    require(modes and set(modes)<={"full","modal","stop","resume","quick-encoder","quick-layout","quick-combined","both-stop","both-resume"} and len(set(modes))==len(modes),
            "Choose full/modal/stop/resume/quick-encoder/quick-layout")
    if measuring:
        worker(modes,encoder_exit)
        return
    # A hard worker exit or a timeout must not bypass host restoration.
    original,_=preflight()
    try:
        result=sp.run([sys.executable,"-I","-B","-X","utf8",str(Path(__file__).resolve()),"--measure",*args],
                      timeout=145*(len(modes)+(2 if encoder_exit else 0)),stdin=sp.DEVNULL)
        require(result.returncode==0,f"Display worker exit {result.returncode}")
    finally:
        restore(original)
        print("F09-15 controller independently confirmed original mode",original,flush=True)


if __name__=="__main__":
    main()

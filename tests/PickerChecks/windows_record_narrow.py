"""F09-09. Reserve a transient, test-owned Shell appbar on hosted Windows only."""
import ctypes as c
from ctypes import wintypes as w
import json
import os
from pathlib import Path
import sys
import threading

sys.path.insert(0,str(Path(__file__).resolve().parent))
from windows_record_bar import check_host,run,events,win,require,note,desktop,settle,wait,pid,ptr,u,k


class AppBarData(c.Structure):
    _fields_=[("size",w.DWORD),("window",ptr),("notify",w.UINT),("edge",w.UINT),
              ("area",w.RECT),("parameter",w.LPARAM)]


send=c.WinDLL("shell32").SHAppBarMessage
send.argtypes=(w.DWORD,c.POINTER(AppBarData))
send.restype=c.c_size_t
ABM_NEW,ABM_REMOVE,ABM_QUERYPOS,ABM_SETPOS,ABM_WINDOWPOSCHANGED=0,1,2,3,9


def work():
    area=w.RECT()
    require(u.SystemParametersInfoW(0x30,0,c.byref(area),0),"Cannot read the current work area")
    return area.left,area.top,area.right,area.bottom


def main():
    if sys.argv[1:2]==["--visible"]:
        cases=["full","private-full","fallback-full","narrow","fallback-narrow"]
        if len(sys.argv)==2 and os.getenv("GITHUB_EVENT_PATH"):
            event=json.loads(Path(os.environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8-sig"))
            if "[confirm-bar]" in (event.get("head_commit") or {}).get("message",""):
                cases=["confirm"]
            if "[confirm-full]" in (event.get("head_commit") or {}).get("message",""):
                cases=(cases if cases==["confirm"] else [])+["confirm-full"]
        selected=sys.argv[2:] or cases
        require(set(selected)<=set(cases) and len(selected)==len(set(selected)),"Invalid controller cases")
    else:
        require(sys.argv[1:] in ([],["--after-full"],["--after-full","--encoder-exit"]),
                "Use --visible [cases] or --after-full optionally followed by --encoder-exit")
        selected=["full","narrow"] if sys.argv[1:] else ["narrow"]
    check_host()
    before=work()
    require(before[:3]==(0,0,1024) and 640<=before[3]<=768,"Unexpected shell layout")
    failed=[]
    def exercise_bar(mode):
        # Each scenario has a new process and isolated app/data directory.
        timer=threading.Timer(145,win.abort,args=(mode,))
        timer.daemon=True
        timer.start()
        try:
            run(mode)
        except Exception as ex:
            detail=[s for s in events() if s.startswith("real ")][-9:] if win.process else []
            note(f"FAIL F09-09 {mode} {ex} {detail}")
            failed.append(mode)
        finally:
            timer.cancel()
            win.process=None
        settle(.5)
        check_host()
    for mode in selected:
        if mode.endswith("full") or mode=="confirm":
            exercise_bar(mode)
        require(work()==before,"Initial workspace changed before narrow case")
    if not any(mode.endswith("narrow") for mode in selected):
        require(not failed,"Controller failed "+",".join(failed))
        note("PASS")
        return
    expected=(0,0,390,before[3])
    notice=0x8000+25

    @win.callback
    def procedure(hwnd,msg,wp,lp):
        if msg==notice:
            # Our reservation never requests more space after startup.
            # Any change during recording fails the continuous work-area check.
            return 0
        return u.DefWindowProcW(ptr(hwnd),msg,w.WPARAM(wp),w.LPARAM(lp))

    cls=win.WindowClass(0,procedure,0,0,k.GetModuleHandleW(None),None,u.LoadCursorW(None,32512),
                        ptr(6),None,"FlyPinTemporaryAppBar")
    require(u.RegisterClassW(c.byref(cls)),"Cannot register temporary appbar class")
    hwnd=None
    registered=False
    try:
        # A regular nonactivating window. Only the shell reserves its strip.
        hwnd=u.CreateWindowExW(0x08000080,cls.name,"Temporary recording fixture",0x80000000,
                               390,0,634,before[3],None,None,cls.instance,None)
        require(hwnd and pid(hwnd)==os.getpid(),"Not a test-owned appbar")
        data=AppBarData(size=c.sizeof(AppBarData),window=hwnd,notify=notice,edge=2,
                        area=w.RECT(390,0,1024,768))  # ABE_RIGHT
        desktop()
        require(send(ABM_NEW,c.byref(data)),"Shell rejected application bar")
        registered=True
        require(send(ABM_QUERYPOS,c.byref(data)) and data.area.right==1024,
                "Shell cannot allocate the requested right edge")
        data.area.left=390
        require(send(ABM_SETPOS,c.byref(data)),"Shell reservation failed")
        r=data.area
        require(r.left==390 and r.right==1024 and 0<=r.top<r.bottom<=768,
                "Unexpected application bar position")
        require(u.SetWindowPos(ptr(hwnd),None,r.left,r.top,r.right-r.left,r.bottom-r.top,0x54),
                "Cannot show the test appbar")
        send(ABM_WINDOWPOSCHANGED,c.byref(data))
        wait(lambda: work()==expected,"real 390-pixel-wide shell workspace")
        settle(.4)
        require(work()==expected and pid(hwnd)==os.getpid(),"Unstable workspace")
        note(f"F09-09 temporary appbar: display 1024x768, work {before} -> {work()}")
        for mode in selected:
            if mode.endswith("narrow"):
                exercise_bar(mode)
    except Exception as ex:
        detail=[s for s in events() if s.startswith("real ")][-9:] if win.process else []
        note(f"FAIL F09-09 narrow {ex} {detail}")
        failed.append("narrow")
    finally:
        # run() terminates its own FlyPin in its finally. Release this HWND
        # even if setup, activation, recording or independent decoding fails.
        win.process=None
        removed=not registered
        destroyed=not hwnd
        try:
            if registered:
                removed=bool(send(ABM_REMOVE,c.byref(data)))
        finally:
            if hwnd and pid(hwnd)==os.getpid():
                destroyed=bool(u.DestroyWindow(ptr(hwnd))) and not u.IsWindow(ptr(hwnd))
            u.UnregisterClassW(cls.name,ptr(cls.instance))
        wait(lambda: work()==before,"restoration of the pre-test work area",8)
        settle(.35)
        require(removed and destroyed and work()==before,"Temporary appbar cleanup failed")
        note(f"F09-09 removed own appbar, destroyed HWND, verified original work area {before}")
    if "--encoder-exit" in sys.argv[1:]:
        from windows_encoder_exit import exercise
        exercise(["stop","resume"])
    require(not failed,"Controller failed "+",".join(failed))
    note("PASS")


if __name__=="__main__":
    main()

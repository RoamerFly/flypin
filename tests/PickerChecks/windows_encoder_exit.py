"""F09-15. WindowsEncoderExit.targets on both hosted Windows test builds."""
import hashlib
from pathlib import Path
import re
import sys
import threading

sys.path.insert(0,str(Path(__file__).resolve().parent))
from windows_record_bar import check_host,run,win,pid,events,note,require,row,wait,settle


def digest(path):
    return hashlib.sha256(path.read_bytes()).digest()


class EncoderExit:
    def __init__(self,resume):
        self.resume=resume

    def intact(self):
        return (self.fragment.is_file() and digest(self.fragment)==self.raw_hash and
                self.clip.is_file() and digest(self.clip)==self.fixed_hash)

    def interrupt(self,app,bar,guard,paint):
        sessions=list((app/"env/temp").glob(".FlyPin-*"))
        require(len(sessions)==1,"Expected one recording session")
        self.session=sessions[0]
        fragments=list(self.session.glob("*.part.mkv"))
        require(len(fragments)==1 and fragments[0].name.startswith("pending-000000-")
                and not list(self.session.glob("clip-*.mkv")),"Expected only the first live fragment")
        self.fragment=fragments[0]
        settle(.6,guard)
        require(self.fragment.stat().st_size>0,"No data in active recording")
        root=app.parent
        require(not any((root/"output").iterdir()),"Premature final file")
        # The emitting worker owns the only relevant process handle. Python
        # never searches for a process, fetches a PID or touches the encoder.
        if "--stall" in sys.argv:
            require(self.resume,"Only exercise the stalled resume route")
            (root/"stall.request").touch(exist_ok=False)
        (root/"exit.request").touch(exist_ok=False)

        def recovered():
            guard()
            if not (root/"exit.result").is_file():
                return None
            label="编码器中断·重连后点继续，也可停止并剪辑"
            if row("state")!=[str(bar),label,"shown=True","f8=False"]:
                return None
            buttons=row("buttons")
            if len(buttons)!=3 or "-" in buttons or not {"继续","停止并剪辑"}<=set(buttons[2].split(",")):
                return None
            require((bar,"FlyPin · 录屏") in win.visible() and pid(bar)==win.process.pid,
                    "Controller replaced after encoder failure")
            return buttons

        buttons=wait(recovered,"actual FFmpeg abnormal exit and automatic clip repair",24)
        receipt=(root/"exit.result").read_text(encoding="utf-8")
        expected=r"stalled=\d+ progress=\d+" if "--stall" in sys.argv else r"exit=93 progress=\d+"
        if "--stall" in sys.argv:
            print("::notice title=Windows encoder watchdog::"+receipt,flush=True)
        require(re.fullmatch(expected,receipt) and (root/"exit.accepted").exists(),
                "Missing isolated worker receipt")
        clips=list(self.session.glob("clip-*.mkv"))
        require(len(clips)==1 and self.fragment.is_file() and self.fragment.stat().st_size>0,
                "Recovery lost the interrupted take or produced multiple clips")
        self.clip=clips[0]
        slot=re.fullmatch(r"clip-000000-(\d{10})\.mkv",self.clip.name)
        require(slot and int(slot[1])>=6 and self.clip.stat().st_size>0,"No usable repaired frames")
        self.first_frames=int(slot[1])
        self.raw_hash=digest(self.fragment)
        self.fixed_hash=digest(self.clip)
        paint(1)
        settle(.42,guard)
        require(recovered() and self.intact() and not list(self.session.glob("pending-000001-*"))
                and not any((root/"output").iterdir()),"Unexpected write or restart while paused")
        note(f"F09-15 isolated FFmpeg {receipt}, visible recovery notice, {self.first_frames} sealed frames, "
             "interrupted input retained, no automatic resume")
        if self.resume:
            paint(2)
        return buttons

    def check_resumed(self):
        require(self.intact() and len(list(self.session.glob("pending-000001-*.part.mkv")))==1,
                "Raw or repaired take changed after resume")
        note("F09-15 resumed with one new segment, interrupted and repaired clips byte-identical")


def exercise(modes):
    require(modes and set(modes)<={"stop","resume"} and len(modes)==len(set(modes)),"Choose stop/resume")
    check_host()
    failed=[]
    for mode in modes:
        timer=threading.Timer(130,win.abort,args=("encoder-"+mode,))
        timer.daemon=True
        timer.start()
        try:
            run("encoder-"+mode,EncoderExit(mode=="resume"))
        except Exception as ex:
            detail=[s for s in events() if s.startswith("real ")][-9:] if win.process else []
            note(f"FAIL F09-15 encoder-{mode} {ex} {detail}")
            failed.append(mode)
        finally:
            timer.cancel()
    require(not failed,"Encoder abnormal exit failed "+",".join(failed))


if __name__=="__main__":
    exercise(["resume"] if sys.argv[1:]==["--stall"] else sys.argv[1:])
    note("PASS")

"""Hosted F03-23. Two local PDF file ports only, no hardware or shared printers."""
import os
from pathlib import Path
import sys
import subprocess as sp
import time

if (not __debug__ or sys.platform!="win32" or os.getenv("RUNNER_ENVIRONMENT")!="github-hosted" or
        os.getenv("GITHUB_ACTIONS")!="true" or os.getenv("RUNNER_OS")!="Windows"):
    raise SystemExit("Requires disposable Windows runner")
import pymupdf
from pywinauto import Desktop
import win32print

workspace=Path(os.environ["GITHUB_WORKSPACE"])
folder=Path(os.environ["RUNNER_TEMP"])/"flypin-print"
app=workspace/"artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
out=workspace/"artifacts/parity/win-print"
out.mkdir(parents=True)
assert Path.cwd()==workspace and app.is_file() and folder.is_dir()
desktop=Desktop(backend="uia")
options={"selection":(0,0,255),"board":(255,0,0),"pin":(0,255,255)}


def queues():
    assert win32print.GetDefaultPrinter()=="FlyPin Default"
    counts=[]
    for name in ["Default","Other"]:
        handle=win32print.OpenPrinter("FlyPin "+name)
        try:
            info=win32print.GetPrinter(handle,2)
            assert info["pDriverName"]=="Microsoft Print To PDF" and Path(info["pPortName"])==folder/(name+".pdf")
            assert not info["pServerName"] and not info["pShareName"]
            counts.append(len(win32print.EnumJobs(handle,0,100,1)))
        finally:
            win32print.ClosePrinter(handle)
    assert not (folder/"Default.pdf").exists()
    return counts


def verify(path,entry):
    with pymupdf.open(path) as doc:
        assert len(doc)==1
        page=doc[0]
        w,h=page.rect.width,page.rect.height
        pix=page.get_pixmap()
        center=pix.pixel(pix.width//2,pix.height//2)
        print(f"::notice title=PDF {entry}::size={w}x{h} center={center} queue={queues()}")
        assert max(abs(a-b) for a,b in zip(center,options[entry]))<10
        assert abs(min(w,h)-595)<2 and abs(max(w,h)-842)<2,(w,h)
        assert (w>h)==(entry!="pin"),(entry,w,h)


def run(entry,accept):
    name=entry+("-print" if accept else "-cancel")
    root=out/name
    output=folder/"Other.pdf"
    initial=queues()
    assert not output.exists() and initial[0]==0
    env=dict(os.environ,FLYPIN_CHECK_INCREMENT="hosted-print",FLYPIN_PRINT_ENTRY=entry,FLYPIN_PRINT_LOCAL="1")
    with sp.Popen(["dotnet",app,root],env=env) as child:
        try:
            deadline=time.monotonic()+16
            while child.poll() is None and time.monotonic()<deadline:
                windows=desktop.windows(process=child.pid,visible_only=True)
                dialogs=[w for w in windows if w.class_name()=="#32770" and "Print" in w.window_text()]
                if dialogs: break
                time.sleep(.22)
            else:
                log=root/"error.txt"
                raise RuntimeError(log.read_text()[:350] if log.exists() else "No print dialog")
            dialog,=dialogs
            time.sleep(.55)
            fields=dialog.descendants()
            trace=" / ".join(f"{c.element_info.control_type}={c.window_text()}" for c in fields)
            (out/(name+".txt")).write_text(trace,encoding="utf-8")
            print(f"::notice title={name}::"+trace[:860])
            choices=[c for c in fields if c.element_info.control_type=="ListItem" and c.window_text()=="FlyPin Other"]
            if choices:
                choice,=choices
                choice.select()
                time.sleep(.45)
                assert choice.is_selected()
            else:
                combo,=[c for c in fields if c.element_info.control_type=="ComboBox" and "FlyPin Default" in c.texts()]
                combo.select("FlyPin Other")
                time.sleep(.45)
                assert "FlyPin Other" in combo.texts()
            assert initial==queues() and not output.exists()
            labels=("Print","OK") if accept else ("Cancel",)
            button,=[c for c in dialog.descendants(control_type="Button")
                     if c.window_text().replace("&","") in labels and c.is_enabled()]
            assert dialog.process_id()==child.pid
            button.invoke()
            child.wait(timeout=22)
            checks=root/"checks.txt"
            assert child.returncode==0 and checks.read_text().splitlines()[-1]=="PASS",child.returncode
            if accept:
                for _ in range(120):
                    if output.is_file() and output.stat().st_size and b"%%EOF" in output.read_bytes()[-120:]: break
                    time.sleep(.1)
                assert queues()==[0,initial[1]+1],queues()
                target=out/(name+".pdf")
                output.replace(target)
                verify(target,entry)
            else:
                time.sleep(.4)
                assert queues()==initial and not output.exists()
            print(f"::notice title={name}::PASS default untouched, jobs {initial} to {queues()}")
        finally:
            if child.poll() is None:
                child.kill()
                child.wait()


for arg in sys.argv[1:]:
    assert arg in options
    try:
        run(arg,False)
        run(arg,True)
    except Exception as exc:
        import traceback
        print(f"::error title={arg}::"+traceback.format_exc().replace("\n"," / ")[-870:])
        raise

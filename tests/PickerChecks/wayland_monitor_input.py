"""Check the real shared-screen pause command in the private Weston test seat."""
from pathlib import Path
import hashlib
import os
import subprocess
from PIL import Image
import numpy as np
from wayland_ink_input import save_portal,locate


def check_monitor(source,out,bus,root,cast,origin,actions,cx,cy,move,key,click,wait,settle,snap,observed,xd=None):
    hint, = [s for s in observed() if s.startswith("monitor hint ")]
    assert "重新打开 FlyPin" in hint and "截图快捷键" not in hint,hint
    reopen=hasattr(origin,"unbind_capture")
    recall=os.getenv("FLYPIN_MONITOR_RECALL")=="1"
    empty=os.getenv("FLYPIN_QUICK_EMPTY")=="1"
    unconfirmed=os.getenv("FLYPIN_QUICK_UNCONFIRMED")=="1"
    if unconfirmed:
        assert empty
        def fingerprint(path):
            return path.name,str(path.stat().st_mtime_ns),hashlib.sha256(path.read_bytes()).hexdigest()
    if empty:
        assert reopen and not recall and not xd and os.getenv("FLYPIN_MONITOR_CUE_GUIDE")!="1"
    if recall:
        assert reopen and hasattr(origin,"tray_activate") and not xd
    guide=os.getenv("FLYPIN_MONITOR_CUE_GUIDE")=="1"
    if guide:
        assert reopen and not xd and any(s.startswith("monitor manual cues disabled ") for s in observed())
    if reopen:
        assert not xd and Path.cwd()==Path.home()/"FlyPin"
        origin.unbind_capture()
        settle(.4)
    movie=Path.home()/"monitor.mp4"
    chooser=save_portal(bus,root,movie)
    click(cx,cy-52)
    click(cx+143,cy)
    wait(lambda:chooser,"quick destination")
    assert chooser==["SaveFile"]
    if xd:
        from wayland_monitor_ink import Overlay
        overlay=Overlay(out,origin,move,xd,click,wait,settle,snap,observed)
    for n in (1,2):
        move(1380,830)
        wait(lambda:any(s.startswith(f"monitor hidden {n} ") for s in observed()),"hidden with pause bound",18)
        if xd and n==1 and overlay.secondary:
            overlay.place_receiver()
        wait(lambda:origin.is_active(),"GTK can receive F1")
        settle(2.2 if guide and n==2 else 1.35)
        if xd:
            overlay.hidden()
        assert "Close" not in cast and not movie.exists()
        if recall:
            # Preserve the source desktop pixels for an actual occlusion check.
            background=np.asarray(snap("hidden-"+str(n)))
            origin.tray_activate()
        elif reopen:
            assert not any(s.startswith(f"monitor paused {n} ") for s in observed())
            subprocess.run(["./FlyPin.Save"],timeout=9,check=True)
        else:
            key("F1")
        wait(lambda:any(s.startswith((f"monitor paused {n} ","monitor error ")) for s in observed()),"paused after reopen" if reopen else "paused after F1",12)
        assert not any(s.startswith("monitor error ") for s in observed()),observed()[-6:]
        assert actions.count("F1")==(1 if reopen else n+1),actions
        left,top=locate(out,"bar","pause"+str(n),snap,settle)
        if recall:
            # Raise the real GTK client through the compositor. The matched
            # toolbar area must return to its unobstructed background.
            assert not origin.is_active() and 0<=left<=1154 and 0<=top<=808
            click(120 if left>=400 else 1350,700)
            wait(origin.is_active,"GTK covering paused controls")
            move(1380,830)
            settle(.55)
            covered=np.asarray(snap("covered-"+str(n)))
            area=np.s_[top+30:top+184,left+8:left+438]
            same=np.mean(np.all(covered[area]==background[area],axis=2))
            assert same>.98,("GTK did not cover paused toolbar",left,top,same)
            subprocess.run(["./FlyPin.Save"],timeout=9,check=True)
            wait(lambda:not origin.is_active(),"repeated launch raises paused toolbar")
            left,top=locate(out,"bar","recalled-"+str(n),snap,settle)
            assert 0<=left<=1154 and 0<=top<=808
            assert actions==["CreateSession","BindShortcuts","F1","Unbound"],actions
            assert sum(s.startswith("monitor hidden ") for s in observed())==n
            assert sum(s.startswith("monitor paused ") for s in observed())==n
            assert not any(s.startswith("monitor error ") for s in observed()),observed()[-6:]
            print(f"::notice title=Wayland recall::SNI pause {n}, GTK covered {same:.4f}, same bar raised at {left},{top}")
        if xd:
            overlay.toolbar(n,(left,top))
        if n==1:
            source.update(Image.new("RGB",source.size,"magenta"))
            wait(lambda:source.sent>=6,"magenta while paused")
            if xd:
                left,top=overlay.draw()
            if guide:
                draw,=[s.split()[3:5] for s in observed() if s.startswith("monitor action draw ")]
                click(left+int(draw[0]),top+int(draw[1]))
                wait(lambda:"ink board ready" in observed(),"paused manual cue board")
                move(1380,830)
                settle(.35)
                bx,by=locate(out,"board","manual-cue-board",snap,settle)
                assert "cue fixed Ctrl+C" in observed()
                for name in ("ink-left","ink-right","ink-key"):
                    row,=[s for s in observed() if s.startswith("ink button "+name+" ")]
                    assert "enabled=True" in row,row
                x,y=map(int,row.split()[3:5])
                click(bx+x,by+y)
                wait(lambda:"ink clicked ink-key" in observed(),"manual Ctrl+C")
                settle(.35)
                snap("manual-cue-added")
                key("Escape")
                wait(lambda:"ink board hidden" in observed(),"close manual board")
                move(1380,830)
                settle(.35)
                left,top=locate(out,"bar","manual-resume",snap,settle)
            source.update(Image.new("RGB",source.size,"blue"))
            wait(lambda:source.sent>=6,"second clip source")
        button="pause" if n==1 else "save"
        point=[s.split()[3:5] for s in observed() if s.startswith("monitor action "+button+" ")]
        assert len(point)==n,point
        if empty:
            assert n==1 and not movie.exists() and "Close" not in cast
            session,=Path.home().glob(".FlyPin-*")
            original,=session.glob("clip-000000-*.mkv")
            count=int(original.stem.split("-")[-1])
            assert count>=6 and original.stat().st_size>0
            if unconfirmed:
                sealed=fingerprint(original)
        click(left+int(point[-1][0]),top+int(point[-1][1]))
        if empty:
            wait(lambda:any(s.startswith(("revoked notice ready","revoked error")) for s in observed()),
                 "quick resume interruption message",20)
            events=observed()
            assert events.count("quick empty published before notice=True")==1 and events.count("revoked notice ready")==1,events[-10:]
            assert (Path.home()/"quick-empty.txt").read_text()==original.name
            assert movie.is_file() and not any("剪辑录屏" in s for s in events)
            if unconfirmed:
                assert events.count("quick recovery entry "+session.name)==1
                pending,=session.glob("pending-000001-*.part.mkv")
                second=tuple((Path.home()/"quick-unconfirmed.txt").read_text().split())
                assert sealed==fingerprint(original) and second==fingerprint(pending)
            else:
                assert not session.exists()
            before=movie.stat().st_mtime_ns,movie.read_bytes()
            move(1380,830)
            x,y=locate(out,"notice","quick-empty-notice",snap,settle)
            ok,=[s.split() for s in events if s.startswith("revoked button ok ")]
            assert ok[-1]=="enabled=True"
            click(x+int(ok[3]),y+int(ok[4]))
            wait(lambda:"revoked clicked ok" in observed() and "revoked notice closed" in observed() and
                 "Close" in cast,"dismiss saved recording message and release shared monitor",10)
            assert before==(movie.stat().st_mtime_ns,movie.read_bytes())
            assert chooser==["SaveFile"] and list(Path.home().glob("*.mp4"))==[movie]
            assert observed().count("revoked notice ready")==1
            if unconfirmed:
                assert list(Path.home().glob(".FlyPin-*"))==[session]
                assert sealed==fingerprint(original) and second==fingerprint(pending)
                (out/pending.name).write_bytes(pending.read_bytes())
                (out/original.name).write_bytes(original.read_bytes())
                (out/"retained.txt").write_text(" ".join(sealed)+"\n"+" ".join(second)+"\n")
            (out/movie.name).write_bytes(before[1])
            break
    wait(lambda:movie.exists() and "Close" in cast,"MP4 and grant release",23)
    raw=subprocess.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",movie,"-an",
                                 "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    frames=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
    if empty:
        peak=int(np.abs(frames.astype(np.int16)-[0,255,0]).max())
        assert len(frames)==count and peak<=12,(len(frames),count,peak)
        if unconfirmed:
            raw=subprocess.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",pending,"-an",
                                         "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
            blue=np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)[:,:165]
            error=int(np.abs(blue.astype(np.int16)-[0,0,255]).max())
            assert len(blue)==8 and error<=12,(len(blue),error)
            return (f"F09-15 Weston unconfirmed quick resume: {count} green frames only, peak {peak}, "
                    f"8 blue pending frames peak {error}, both originals unchanged, one recovery session, "
                    "saved before one notice, OK clicked, one SaveFile and grant released")
        return (f"F09-15 Weston empty quick resume: {count} green frames only, peak {peak}, saved before "
                "one interruption message, OK clicked, one SaveFile and grant released")
    if xd:
        return overlay.verify(movie,frames)
    if guide:
        # Locate the join from source pixels outside the lower-centre preset.
        cut=int((frames[:,4,4,1]>210).sum())
        assert cut>=6 and len(frames)>cut+15,(cut,len(frames))
        cap=frames[:,127:155,182:238]
        white=(cap.min(axis=3)>140).sum(axis=(1,2))
        expected=(np.arange(len(frames))>=cut)&(np.arange(len(frames))<cut+15)
        assert np.array_equal(white>7,expected),("Ctrl+C duration",cut,white.tolist())
        for n in (cut-1,cut,cut+14,cut+15):
            Image.fromarray(frames[n]).save(out/f"manual-{n}.png")
        frames=frames.copy()
        frames[expected,112:165,144:276]=(0,0,255)
    green=np.abs(frames.astype(np.int16)-[0,255,0]).max(axis=(1,2,3))
    blue=np.abs(frames.astype(np.int16)-[0,0,255]).max(axis=(1,2,3))
    cut=int((green<=12).sum())
    peak=int(np.minimum(green,blue).max())
    assert cut>=6 and len(frames)-cut>=6 and np.all(green[:cut]<=12) and np.all(blue[cut:]<=12),(
        "unexpected colors",green.tolist(),blue.tolist())
    method="second launch x2 after unbinding capture" if reopen else "GTK F1 x2"
    if recall:
        method="SNI Activate twice after shortcut removal, GTK covers both pauses, second launches recover same bar"
    if guide:
        return (f"F09-14 Weston monitor manual cues only, visible disabled guide, reopen and click annotation, "
                f"Ctrl+C on first 15 resumed frames, green {cut} + blue {len(frames)-cut}, outside peak={peak}")
    return (f"F09-09 private monitor grant, hidden twice, {method} restores 446x192 toolbar, "
            f"MP4 green {cut} + blue {len(frames)-cut} frames, RGB peak={peak}, no paused magenta, released")

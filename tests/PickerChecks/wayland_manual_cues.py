"""F09-14. Manual and drawing-board Wayland input cues, no global input hooks or text capture."""
import os
from pathlib import Path
import shutil
import subprocess as sp

import numpy as np
from PIL import Image
from wayland_ink_input import locate,save_portal


def verify_movie(out,movie,transitions,pending=False):
    target=shutil.copy2(movie,out/movie.name)
    video=sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",target,
                           "-an","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=18)
    rgb=np.frombuffer(video,np.uint8).reshape(-1,166,420,3)
    expected=np.zeros(len(rgb),np.int8)
    measured=np.zeros_like(expected)
    counts=[]
    assert len(rgb)>=transitions[-1]+8,(len(rgb),transitions)
    for marker,(x,y,color) in enumerate(((68,76,(124,238,192)),(334,76,(255,215,0))),1):
        roi=rgb[:,y-18:y+19,x-18:x+19,:].astype(np.int16)
        matches=(np.abs(roi-color).max(axis=3)<80).sum(axis=(1,2))
        counts.append(int(matches.max()))
        measured[matches>75]|=marker
    # The only foreground below y=120 is the Ctrl+C keycap.
    roi=rgb[:,127:155,182:238,:]
    measured[(roi[:,:,:,1]<140).sum(axis=(1,2))>410]|=4
    if pending:
        # A stale manual right-click would be gold at the very same position.
        roi=rgb[:,58:95,50:87,:].astype(np.int16)
        gold=(np.abs(roi-(255,215,0)).max(axis=3)<80).sum(axis=(1,2))
        assert gold.max()<75,("stale right click",gold.tolist())
    for i,flag in enumerate((1,) if pending else (1,2,4)):
        start,end=transitions[2*i+1:2*i+3]
        assert end-start==(6 if flag!=4 else 15),(flag,start,end)
        expected[start:end]=flag
    actual=[(i,int(v)) for i,v in enumerate(measured) if not i or measured[i-1]!=v]
    (out/"cue-frames.txt").write_text(f"MP4 frames={len(rgb)} layers={transitions} movie={actual} ring pixels={counts}\n")
    assert np.array_equal(expected,measured),(transitions,actual,counts)
    return len(rgb),counts


def record(out,bus,root,cast,origin,cx,cy,move,xd,key,click,wait,settle,snap,observed):
    from gi.repository import Gdk
    movie=Path.home()/"manual.mp4"
    # The regular controller supports both pause and explicit editor export.
    # Quick MP4 for a window stream intentionally has no pause button.
    chooser=save_portal(bus,root,movie,quick=False)
    assert "cue option board only" in observed()
    automatic=os.getenv("FLYPIN_BOARD_CUES")=="1"
    if automatic:
        click(cx-180,cy-94)
    click(cx+143,cy)
    wait(lambda:"ink bar ready" in observed(),"active recording",20)
    assert not chooser and f"cue automatic {automatic}" in observed()
    session,=Path("env/temp").glob(".FlyPin-*")
    def layers():
        return sorted(session.glob("ink-??????????.png"))
    def press(location,which):
        rows=[r for r in map(str.split,observed()) if r[:3]==["ink","button",which]]
        assert rows and "enabled=True" in rows[-1],(which,observed()[-12:])
        x,y=map(int,rows[-1][3:5])
        click(location[0]+x,location[1]+y)
    move(30,70)
    bar=locate(out,"bar","recording",snap,settle)
    paused=os.getenv("FLYPIN_PAUSED_CUES")=="1"
    pending=os.getenv("FLYPIN_PENDING_RING")=="1"
    if pending:
        assert automatic and not paused
        # Keep Pause accessible when the live board takes focus. Move only
        # our verified private controller by its native draggable header.
        move(bar[0]+115,bar[1]+14)
        settle(.15)
        xd("mousedown",1)
        try:
            settle(.15)
            move(125,76)
            settle(.2)
        finally:
            xd("mouseup",1)
        move(30,720)
        settle(.3)
        bar=locate(out,"bar","pending-controller",snap,settle)
    if paused:
        from wayland_paused_cues import sealed_frames,insert_paused,verify_paused
        press(bar,"pause")
        wait(lambda:"cue state 继续" in observed(),"first segment sealed",12)
        cut=sealed_frames(session,0)
        settle(.35)
    press(bar,"draw")
    wait(lambda:any(s.startswith(("ink board ready","ink board error")) for s in observed()),"manual controls")
    assert "cue fixed Ctrl+C" in observed(),observed()[-9:]
    move(30,70)
    settle(.3)
    board=locate(out,"board","manual",snap,settle)
    canvas,=[s for s in observed() if s.startswith("ink canvas ")]
    left,top,right,bottom,w,h=map(float,canvas.split()[2:])
    assert (w,h)==(420,165)
    assert not layers()
    if pending:
        from wayland_paused_cues import sealed_frames
        press(board,"ink-arrow")
        press(board,"ink-right")
        wait(lambda:any(s.startswith("cue footer 单击画面插入右键圆环") for s in observed()),"armed right ring")
        snap("armed-right")
        assert not layers()
        # Pause without closing the drawing board or cancelling the tool.
        press(bar,"pause")
        wait(lambda:"cue state 继续" in observed() and "ink board hidden" in observed(),"paused with ring armed",12)
        assert "cue pending on hide False" in observed() and "cue pending on hide True" not in observed()
        cut=sealed_frames(session,0)
        assert not layers()
        press(bar,"pause")
        wait(lambda:"cue state 暂停" in observed(),"resume after incomplete cue",12)
        settle(.65)
        press(bar,"draw")
        move(30,720)
        settle(.65)
        board=locate(out,"board","resumed-board",snap,settle)
        assert not layers()
        # A normal physical left click without a drag on the retained arrow
        # brush must now emit a mint left ring, never the armed gold right one.
        click(board[0]+round(left+68.5*(right-left)/w),board[1]+round(top+76.5*(bottom-top)/h))
        wait(lambda:len(layers())==3,"fresh automatic left ring")
        timeline=[int(p.stem[4:]) for p in layers()]
        assert timeline[0]==0 and timeline[1]>=cut and timeline[2]==timeline[1]+6,timeline
        snap("fresh-left")
        settle(1.65)
    elif paused:
        insert_paused(out,cut,board,(left,top,right,bottom),layers,press,click,key,wait,settle,snap,observed)
    else:
        if automatic:
            # Cancel a real stroke. Only the press should leave a ring.
            press(board,"ink-arrow")
        for i,(action,x) in enumerate((("ink-left",68),("ink-right",334))):
            if not automatic:
                press(board,action)
            px=board[0]+round(left+(x+.5)*(right-left)/w)
            py=board[1]+round(top+76.5*(bottom-top)/h)
            if automatic and not i:
                move(px,py)
                settle(.15)
                xd("mousedown",1)
                try:
                    settle(.1)
                    move(px+92,py+28)
                    settle(.2)
                    # AltGr may reach the board as Ctrl+Alt. A history
                    # action would discard the draft even with an empty stack.
                    def arrow_pixels(label):
                        roi=np.asarray(snap(label))[py-5:py+35,px+30:px+72,:]
                        return int(np.all(roi==(216,74,47),axis=2).sum())
                    before=arrow_pixels("draft-before-altgr")
                    assert before>32,("missing arrow draft",before)
                    for chord in ("ctrl+alt+z","ctrl+alt+y"):
                        key(chord)
                        remaining=arrow_pixels("draft-after-"+chord)
                        assert remaining==before,(chord,"changed arrow draft",before,remaining)
                    key("Escape")
                    settle(.2)
                    assert arrow_pixels("draft-after-escape")==0,"Escape left draft visible"
                    (out/"draft-keys.txt").write_text(f"Ctrl+Alt+Z/Y preserved {before} red draft pixels, Escape cleared all")
                finally:
                    xd("mouseup",1)
                settle(1.3)
                assert len(layers())==3,("cancel reached film",layers())
            elif automatic:
                move(px,py)
                settle(.15)
                xd("mousedown",3,"sleep",".12","mouseup",3)
            else:
                click(px,py)
            wait(lambda:len(layers())==3+2*i,"cue "+action)
            snap(action)
            settle(.67)
        if automatic:
            for k in ("c","p","space","ctrl+p","ctrl+z","ctrl+shift+z","ctrl+y"):
                key(k)
            assert len(layers())==5,"undo or redo reached the film"
            key("ctrl+c")
        else:
            press(board,"ink-key")
        wait(lambda:len(layers())==7,"Ctrl+C inserted")
        settle(1.56)
        timeline=[]
        for i,path in enumerate(layers()):
            timeline.append(int(path.stem[4:]))
            with Image.open(shutil.copy2(path,out/path.name)) as image:
                rgba=np.asarray(image.convert("RGBA"))
            if i in (0,2,4,6):
                assert not rgba[:,:,3].any(),("stale cue",i)
            elif i in (1,3):
                x,color=(68,(124,238,192)) if i==1 else (334,(255,215,0))
                ys,xs=np.where(np.all(rgba==(*color,255),axis=2))
                assert len(xs)>155 and abs(xs.mean()-x)<1 and abs(ys.mean()-76)<1,(i,len(xs))
            else:
                assert np.all(rgba[:119,:,3]==0) and (rgba[125:156,177:242,:3].min(axis=2)>180).sum()>13
        assert timeline[0]==0
        print(f"::notice title=F09-14 cues::board automatic={automatic}, fixed list, mint and gold rings and Ctrl+C on transparent layers {timeline}",flush=True)
    press(board,"ink-")
    wait(lambda:"ink board hidden" in observed(),"board dismissed")
    if not paused and not pending:
        # An unrelated GTK window receives a normal click. Only the test page's
        # pointer count is checked. No desktop keyboard state is collected.
        receiver=origin.get_child()
        received=[]
        receiver.set_above_child(True)
        receiver.add_events(Gdk.EventMask.BUTTON_RELEASE_MASK)
        def delivered(_,event):
            received.append(event.button)
            origin.hide()
        receiver.connect("button-release-event",delivered)
        settle(.4)
        scene=snap("external")
        point=next(p for p in ((120,795),(1480,795),(120,190),(1480,190)) if scene.getpixel(p)==(56,74,98))
        click(*point)
        wait(lambda:received==[1],"GTK received click")
        settle(.4)
        bar=locate(out,"bar","pausing",snap,settle)
        press(bar,"pause")
        wait(lambda:"cue state 继续" in observed(),"paused",12)
        settle(.85)
        snap("paused")
        assert [int(p.stem[4:]) for p in layers()]==timeline
    if not pending:
        press(bar,"pause")
        wait(lambda:"cue state 暂停" in observed(),"resumed",12)
        settle(2.5 if paused else 1.3)
    assert "Close" not in cast
    press(bar,"stop")
    wait(lambda:"revoked editor ready" in observed(),"actual clip editor",20)
    if paused or pending:
        assert sealed_frames(session,0)==cut
        second=sealed_frames(session,1)
    move(1430,840)
    settle(.35)
    editor=locate(out,"editor","clip-editor",snap,settle)
    export,=[s.split() for s in observed() if s.startswith("revoked button export ")]
    assert export[-1]=="enabled=True" and not chooser
    click(editor[0]+int(export[3]),editor[1]+int(export[4]))
    wait(lambda:movie.is_file() and "Close" in cast and "revoked editor closed" in observed(),
         "MP4 and stream closed",25)
    assert chooser==["SaveFile"],chooser
    if paused:
        return verify_paused(out,movie,cut,second)
    if pending:
        n,counts=verify_movie(out,movie,timeline,pending=True)
        assert n==cut+second,(n,cut,second)
        return (f"F09-14 pending right ring cleared on pause, resumed physical left only for 6 frames, "
                f"no right or shortcut, MP4 {cut}+{second} frames, ring pixels {counts}")
    n,counts=verify_movie(out,movie,timeline)
    return (f"F09-14 board automatic={automatic}: real MP4 {n} frames, left/right 6+6 frames {counts} pixels, "
            "Ctrl+C 15 frames, GTK click no auto cue, pause/restart clean")

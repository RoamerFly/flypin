"""F09-09. Real recording on the disposable, opaque Windows Actions fixture only."""
import ctypes as c
from ctypes import wintypes as w
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win  # enforces hosted Windows Actions
from windows_classic_input import (u, g, k, ptr, wait, require, note, desktop, settle, stage,
                                   pid, events, focus, press)
from windows_record_origin import row, position, click, W, H, original
from PIL import Image

screen = (0,0,1024,768)
tile = (*original,W,H)
palette = [(42,93,176), (214,54,188), (42,170,109)]
u.GetWindow.restype = ptr


def rect(hwnd):
    bounds=w.RECT()
    require(u.GetWindowRect(ptr(hwnd),c.byref(bounds)), "Cannot measure test window")
    return bounds.left,bounds.top,bounds.right-bounds.left,bounds.bottom-bounds.top


def verify(ffmpeg, movie, width, height, interruption=None, *, replacement=False,ink=False):
    # The silent progress fixture intentionally holds its first segment
    # beyond 128 frames. Keep the original bound on the resumed tail and
    # require EOF before that limit so a partial decode cannot pass.
    limit=128
    if "--stall" in sys.argv and interruption:
        require(6<=interruption.first_frames<=360,"Unexpected watchdog segment length")
        limit+=interruption.first_frames
    # Keep raw pixels in memory. Only aggregate metrics leave this runner.
    result=sp.run([str(ffmpeg),"-nostdin","-hide_banner","-protocol_whitelist","file","-i",str(movie),
                   "-map","0:v:0","-an","-frames:v",str(limit),"-fps_mode","passthrough",
                   "-pix_fmt","rgb24","-f","rawvideo","pipe:1"],cwd=movie.parent,stdin=sp.DEVNULL,
                  capture_output=True,timeout=30)
    info=result.stderr.decode("utf-8","replace").split("Output #")[0]
    require(result.returncode==0 and re.search(rf"Video: h264[^\n]*\b{width}x{height}\b",info)
            and "Audio:" not in info, "Expected silent H264 at the original dimensions")
    size=width*height*3
    n,rest=divmod(len(result.stdout),size)
    require(12<=n<limit and rest==0, f"Unexpected frame count {n}")
    order=[]
    counts=[0,0,0]
    worst=0
    for index in range(n):
        frame=Image.frombytes("RGB",(width,height),result.stdout[index*size:(index+1)*size])
        # Source is a solid color. RGB extrema cover every decoded pixel,
        # including the toolbar's old position, from the very first frame.
        if ink and frame.getpixel((5,5))[1]>130:
            # Check every resumed frame before masking just the arrow region.
            area=(32,40,288,88)
            pixels=frame.load()
            red=[sum(r>135 and r-g>45 and r-b>55
                     for r,g,b in (pixels[a,b] for b in range(40,88))) for a in range(32,288)]
            shaft=sum(v>=2 for v in red[48:180])
            head=max(red[190:248])
            require(shaft>=110 and head>=10 and max(red[:10]+red[-8:])==0,
                    f"Arrow mismatch frame {index}, shaft={shaft}, head={head}")
            frame.paste(palette[2],area)
        bands=frame.getextrema()
        delta,phase=min((max(abs(value-channel) for bounds,channel in zip(bands,color) for value in bounds),i)
                        for i,color in enumerate(palette))
        require(delta<=20 and phase!=1, f"Overlay or paused source at frame {index}, phase={phase}, error={delta}, RGB={bands}")
        worst=max(worst,delta)
        if not order or order[-1]!=phase:
            order.append(phase)
        counts[phase]+=1
    case="F09-15" if interruption else "F09-09"
    note(f"{case} H264 {width}x{height} frames={n} first/paused/second={counts} "
         f"checked {n*width*height} pixels, max RGB error={worst}")
    if interruption:
        require(counts[0]==interruption.first_frames and not interruption.session.exists(),
                "First segment changed at export or session not released")
    if replacement:
        require(order==[2], "Export included frames from the discarded take")
    elif interruption and not interruption.resume:
        require(order==[0] and counts[0]>=6, "Unexpected extra frames after interruption")
    else:
        require(order==[0,2] and min(counts[0],counts[2])>=6, "Missing or unordered real segments")


def run(mode,interruption=None):
    quick=mode.startswith("quick-")
    layout=mode.startswith("layout-") or mode in ("quick-layout","quick-combined")
    case="F09-15" if interruption else "F09-09"
    full=mode.endswith("full")
    narrow=mode.endswith("narrow")
    fallback=mode.startswith("fallback-")
    privacy=mode=="private-full"
    compact=full or narrow
    target=screen if full else tile
    x,y,width,height=target
    run_dir=win.base/("flypin-bar-"+mode)
    run_dir.mkdir()
    app=shutil.copytree(win.publish,run_dir/"app")
    preference=app/"env/data/capture-privacy"
    if privacy:
        preference.parent.mkdir()
        preference.write_bytes(b"1")
    output=run_dir/"output"
    output.mkdir()
    movie=output/"控制条 实录.mp4"
    brushes=[g.CreateSolidBrush(r|green<<8|b<<16) for r,green,b in palette]
    require(all(brushes),"No brushes")
    back=source=process=win.process=None
    phase=0
    painted={}
    checks=0
    locked={}
    shifts=[]
    class WindowPos(c.Structure):
        _fields_=[("hwnd",ptr),("after",ptr),("x",c.c_int),("y",c.c_int),
                  ("cx",c.c_int),("cy",c.c_int),("flags",w.UINT)]
    work=w.RECT()
    require(u.SystemParametersInfoW(0x30,0,c.byref(work),0),"Cannot read work area")
    expected=(work.right-446,work.bottom-192 if full else work.top,446,192)
    if narrow:
        require(work.left==work.top==0 and work.right==390 and work.bottom>=640,"Unexpected narrow workspace")
        expected=(0,work.bottom-192,390,167)

    @win.callback
    def draw(hwnd,msg,wp,lp):
        if msg==0x46 and lp and hwnd in locked:  # WM_WINDOWPOSCHANGING
            # Windows recenters popups when the hosted display changes size.
            # Keep only our own GDI surfaces at their original pixel bounds.
            # Do not move, intercept, or resize FlyPin's controller.
            pos=WindowPos.from_address(lp)
            a,b,cw,ch=locked[hwnd]
            proposed=((a,b) if pos.flags&2 else (pos.x,pos.y)) + (
                      (cw,ch) if pos.flags&1 else (pos.cx,pos.cy))
            if proposed!=locked[hwnd]:
                shifts.append(("source" if hwnd==source else "back",proposed,locked[hwnd]))
                pos.flags|=3  # SWP_NOSIZE | SWP_NOMOVE
            if pos.after==ptr(-2).value:
                pos.flags|=4  # SWP_NOZORDER on an attempted demotion
        if msg==15:
            ps=c.create_string_buffer(160)
            dc=u.BeginPaint(ptr(hwnd),ps)
            try:
                active=phase if hwnd==source else 0
                if u.FillRect(ptr(dc),c.byref(w.RECT(*screen)),ptr(brushes[active])):
                    painted[hwnd]=active
            finally:
                u.EndPaint(ptr(hwnd),ps)
            return 0
        return u.DefWindowProcW(ptr(hwnd),msg,w.WPARAM(wp),w.LPARAM(lp))

    cls=win.WindowClass(0,draw,0,0,k.GetModuleHandleW(None),None,u.LoadCursorW(None,32512),
                        None,None,"FlyPinRecordingBar-"+mode)
    require(u.RegisterClassW(c.byref(cls)), "Cannot register test page")

    def guard():
        nonlocal checks
        desktop()
        if narrow:
            actual_work=w.RECT()
            require(u.SystemParametersInfoW(0x30,0,c.byref(actual_work),0) and bytes(actual_work)==bytes(work),
                    "Narrow workspace changed during recording")
        for native,expected_rect in (locked.items() if layout else [(source,target)]):
            label="source" if native==source else "back"
            require(pid(native)==os.getpid(), f"{label} no longer a test HWND")
            actual=rect(native)
            require(actual==expected_rect, f"{label} moved {expected_rect} -> {actual}")
            require(u.IsWindowVisible(ptr(native)), f"{label} no longer visible")
            require(u.GetWindowLongW(ptr(native),-20)&8, f"{label} no longer topmost")
        if layout:
            require(all(u.WindowFromPoint(w.POINT(a,b))==source
                        for a in (x,x+width//2,x+width-1) for b in (y,y+height//2,y+height-1)),
                    "Recording area no longer hits the exact source window")
        # Inspect only ownership and bounds of windows above our page.
        # Treat even transparent or non-activating foreign overlays as unsafe.
        hwnd=source
        for _ in range(120):
            hwnd=u.GetWindow(ptr(hwnd),3)  # GW_HWNDPREV
            if not hwnd:
                break
            if not u.IsWindowVisible(ptr(hwnd)) or pid(hwnd) in (os.getpid(),process.pid):
                continue
            a,b,cw,ch=rect(hwnd)
            require(not (cw>0 and ch>0 and a<x+width and b<y+height and a+cw>x and b+ch>y),
                    "External window above controlled recording surface")
        else:
            raise RuntimeError("Unstable stacking order")
        checks+=1

    def paint(code):
        nonlocal phase
        phase=code
        require(u.InvalidateRect(ptr(source),None,False) and u.UpdateWindow(ptr(source)) and
                painted.get(source)==phase, "Source paint failed")
        settle(.3,guard)

    def tap(hwnd,point,arm=False):
        def assert_target():
            desktop()
            hit=u.WindowFromPoint(w.POINT(*point))
            foreground=u.GetForegroundWindow()
            def owner(handle):
                if not handle:
                    return "none"
                if handle==hwnd:
                    return "target"
                if pid(handle)==os.getpid():
                    return "fixture"
                if pid(handle)==process.pid:
                    return "FlyPin"
                return "external"
            require(pid(hwnd) in (os.getpid(),process.pid) and hit==hwnd
                    and pid(foreground) in (os.getpid(),process.pid),
                    f"Lost controlled click target {point} hit={owner(hit)} foreground={owner(foreground)}")
        assert_target()
        require(u.SetCursorPos(*point),"Pointer positioning")
        settle(.10)
        assert_target()
        u.mouse_event(2,0,0,0,0)
        u.mouse_event(4,0,0,0,0)
        if arm:
            # Before the recorder starts, immediately raise our own opaque
            # page. Never manipulate another process's window or z-order.
            if layout:
                pad=(0,0,400,192)
                require(u.SetWindowPos(ptr(back),ptr(-1),*pad,0x10),"Cannot prepare backing surface")
            require(u.SetWindowPos(ptr(source),ptr(-1),*target,0x10),"Cannot cover recording area")
            if layout:
                locked.update({source:target,back:pad})
            paint(0)
        else:
            settle(.15)

    def state(paused,since,minimum):
        def check():
            guard()
            s=row("state",since)
            if compact and row("failure"):
                raise RuntimeError(" ".join(row("failure")))
            hidden=fallback and not paused
            if len(s)!=4 or s[2:]!=[f"shown={not hidden}",f"f8={compact and not paused}"]:
                return None
            label="已暂停" if paused else "录制中"
            match=re.fullmatch(label+rf"00:00:(\d\d){width}×{height}",s[1])
            if not match or int(match.group(1))<minimum:
                return None
            hwnd=int(s[0])
            if pid(hwnd)!=process.pid or bool(u.IsWindowVisible(ptr(hwnd)))==hidden:
                return None
            if hidden:
                return hwnd,[]
            if (hwnd,"FlyPin · 快速 MP4" if quick else "FlyPin · 录屏") not in win.visible():
                return None
            buttons=row("buttons")
            if quick:
                if len(buttons)!=3 or "停止并保存" not in buttons[2].split(",") or "暂停" in buttons[2]: return None
                require(rect(hwnd)==expected and u.GetWindowLongW(ptr(hwnd),-20)&8,"Wrong quick controller")
                return hwnd,buttons
            if len(buttons)!=3 or "-" in buttons[:2]:
                return None
            names=set(buttons[2].split(","))
            required={"继续" if paused else "暂停","重录","停止并剪辑"}
            required|={"操作桌面","画笔","箭头","矩形","椭圆","序号"}
            if compact:
                required.add("提示…")
            if not required<=names:
                return None
            require(u.GetWindowLongW(ptr(hwnd),-20)&8 and rect(hwnd)==expected,
                    f"Unexpected controller at {rect(hwnd)} expected {expected}")
            return hwnd,buttons
        hwnd,buttons=wait(check,"paused controller" if paused else "live controller",22)
        note(f"{case} {mode} {' '.join(row('state')[1:])} "+
             (f"topmost {rect(hwnd)} {buttons[2]}" if buttons else "native controller hidden"))
        if compact:
            affinity="0x11" if privacy or (not paused and not fallback) else "0x0"
            protection=[str(hwnd),f"affinity={affinity}",f"global={privacy}",f"hook={fallback}"]
            require(row("protection")==protection, f"Unexpected protection {row('protection')}, expected {protection}")
            note(f"{case} {mode} {' '.join(protection[1:])}")
        if compact and not fallback and not paused:
            def exposed():
                guard()
                require(row("protection")==protection
                        and not row("failure") and u.IsWindowVisible(ptr(hwnd)) and rect(hwnd)==expected
                        and all(u.WindowFromPoint(w.POINT(*position(p)))==hwnd for p in buttons[:2]),
                        "Excluded controller not exposed above the real source")
            settle(.7,exposed)
            note(f"{case} {mode} real pause/stop hit on live controller")
            if mode=="full" and minimum==1:
                tip=row("tip")
                require(tip and tip[0]!="-" and "local=True" in tip,"Expected in-window tooltip")
                pos=position(tip[0])
                require(u.WindowFromPoint(w.POINT(*pos))==hwnd and u.SetCursorPos(*pos),"Cannot hover own hint")
                def opened():
                    guard()
                    return row("tip")==[tip[0],"local=True","open=True"]
                wait(opened,"actual tooltip opened inside protected controller",4)
                settle(.45,guard)
                note(f"{case} {mode} real tooltip open inside protected controller")
        return hwnd,buttons

    def pause(bar,buttons):
        if not fallback:
            tap(bar,position(buttons[0]))
            return
        guard()
        if u.GetForegroundWindow()!=source:
            # Hiding the last window can leave the shell active. Only
            # activate our own opaque page, never the recorder or shell.
            point=(120,80)
            def owned_hit():
                guard()
                require(not u.IsWindowVisible(ptr(bar)) and u.WindowFromPoint(w.POINT(*point))==source,
                        "Expected hidden controller and hit on controlled fixture")
            owned_hit()
            u.SetForegroundWindow(ptr(source))
            settle(.1,owned_hit)
            if u.GetForegroundWindow()!=source:
                # Foreground locking may reject programmatic activation.
                # Rely on an actual click only if no window holds capture.
                class Gui(c.Structure):
                    _fields_=[("size",w.DWORD),("flags",w.DWORD),("active",ptr),("focus",ptr),("capture",ptr),
                              ("menu",ptr),("move",ptr),("caret",ptr),("rect",w.RECT)]
                require(u.SetCursorPos(*point),"Cannot reach owned source")
                settle(.12,owned_hit)
                info=Gui(size=c.sizeof(Gui))
                require(u.GetGUIThreadInfo(0,c.byref(info)) and not (info.capture or info.menu or info.move)
                        and not any(u.GetAsyncKeyState(k)&0x8000 for k in (1,2,4)), "Unexpected input capture")
                owned_hit()
                u.mouse_event(2,0,0,0,0)
                u.mouse_event(4,0,0,0,0)
            wait(lambda: u.GetForegroundWindow()==source,"controlled page active")
            owned_hit()
        focus(source)
        press(source,0x77)  # genuine system F8 via the production hotkey

    def paused_ink(bar):
        # The full-screen recording overlaps the controller. The narrow
        # recording need not overlap it, so also check the native z-order.
        def tools(active):
            values=row("tools")
            if len(values)==4 and "-" not in values and values[-1]==active:
                return [position(p) for p in values[:3]]

        def above(layer):
            current=layer
            for _ in range(120):
                current=u.GetWindow(ptr(current),3)
                if not current:
                    return False
                if current==bar:
                    return True
            return False

        def overlay(tool,caption):
            guard()
            visible=row("overlay")
            points=tools(caption)
            if not points or len(visible)!=5 or visible[1:]!=[tool,"hit=True","active=False","marks=False"]:
                return None
            layer=int(visible[0])
            if ((layer,"录制标注") not in win.visible() or rect(layer)!=target or
                    not (u.GetWindowLongW(ptr(layer),-20)&0x08000000) or
                    u.WindowFromPoint(w.POINT(120,80))!=layer):
                return None
            require(pid(layer)==win.process.pid and above(layer) and u.GetForegroundWindow()==bar and
                    all(u.WindowFromPoint(w.POINT(*pt))==bar for pt in points),
                    "Ink layer covered or activated over the recording controller")
            return layer,points

        points=wait(lambda: tools("操作桌面"),"compact controller starts in desktop mode")
        require(row("overlay")==["hidden"] and u.WindowFromPoint(w.POINT(120,80))==source,
                "Unexpected initial drawing surface")
        tap(bar,points[1])
        layer,points=wait(lambda: overlay("Pen","画笔"),"live drawing layer below pen control")
        tap(bar,points[2])
        same,points=wait(lambda: overlay("Arrow","箭头"),"same layer below arrow control")
        require(same==layer,"Arrow changed drawing HWND")
        if mode=="ink":
            def move(dx):
                guard()
                point=(x+dx,y+64)
                hit=u.WindowFromPoint(w.POINT(*point))
                foreground=u.GetForegroundWindow()
                require(pid(layer)==process.pid and foreground in (bar,layer,source) and
                        hit==layer and u.SetCursorPos(*point),
                        f"Drawing x={dx} hit layer={hit==layer} source={hit==source} foreground bar={foreground==bar} layer={foreground==layer}")
            move(56)
            settle(.1,guard)
            move(56)
            u.mouse_event(2,0,0,0,0)
            try:
                for dx in range(64,265,8):
                    move(dx)
                    settle(.025,guard)
            finally:
                u.mouse_event(4,0,0,0,0)
            # A deliberate native press may activate the layer, unlike
            # selecting the tool or restoring the layer programmatically.
            wait(lambda: row("overlay") in ([str(layer),"Arrow","hit=True",active,"marks=True"]
                                            for active in ("active=True","active=False")),
                 "committed arrow on paused layer")
            note(f"F09-09 after native drag {row('overlay')}")
            tap(bar,points[0])
            wait(lambda: tools("操作桌面") and row("overlay")==[str(layer),"-","hit=False","active=False","marks=True"]
                 and u.WindowFromPoint(w.POINT(120,80))==source,"marked desktop pass-through")
            note("F09-09 paused arrow committed on same layer, desktop input restored")
            return
        tap(bar,points[0])
        wait(lambda: tools("操作桌面") and row("overlay")==["hidden"] and not u.IsWindowVisible(ptr(layer))
             and u.WindowFromPoint(w.POINT(120,80))==source, "desktop mode releases the page")
        require("已暂停" in row("state")[1] and row("state")[0]==str(bar),"Drawing resumed recording")
        note(f"F09-09 {mode} paused pen and arrow hit recording layer, same HWND below controller, desktop released page")

    def confirm_recording(bar):
        def sessions():
            return list((app/"env/temp").glob(".FlyPin-*"))
        session,=sessions()
        first,=session.glob("pending-000000-*.part.mkv")
        busy="real caption 正在处理录制片段…"
        def intact(pending,clips):
            guard()
            require(sessions()==[session] and list(session.glob("*.part.mkv"))==[pending] and
                    list(session.glob("clip-*.mkv"))==clips, "Unexpected cut or replacement before Yes")
        def question(index,pending,clips,accept=False):
            title=("重新录制","退出录屏")[index]
            actions=wait(lambda:row("change") if len(row("change"))==2 and "-" not in row("change") else None,
                         "restart and close enabled")
            mark=len(events())
            tap(bar,position(actions[index]))
            def shown():
                intact(pending,clips)
                q=row("question",mark)
                if len(q)==6 and q[0]==title and "-" not in q and q[4:]==["True","410x149"] and q[1].isdigit():
                    hwnd=int(q[1])
                    if (hwnd,title) in win.visible() and u.GetForegroundWindow()==hwnd:
                        return hwnd,position(q[3 if accept else 2])
            hwnd,answer=wait(shown,title)
            settle(.45,lambda:intact(pending,clips))
            require(busy not in events()[mark:], "Unexpected pause before answering")
            if mode=="layout-modal":
                require(shown() and row("state")[1].startswith("录制中"), "Expected active recording behind retake question")
                note("F09-15 live retake question 410x149, same unsealed take, no answer sent")
                return interruption.interrupt(app,bar,guard,paint,question=hwnd)
            since=len(events())
            tap(hwnd,answer)
            wait(lambda:not u.IsWindow(ptr(hwnd)),title+" dismissed")
            if not accept:
                settle(.45,lambda:intact(pending,clips))
                require(busy not in events()[mark:] and row("state")[1].startswith("录制中"),
                        title+" No interrupted recording")
            note(f"F09-09 {title} 410x149, intact active fragment until {'Yes' if accept else 'No and after'}")
            return since
        if mode=="layout-modal":
            return question(0,first,[])
        question(0,first,[])
        question(1,first,[])
        mark=len(events())
        pause(bar,row("buttons"))
        same,buttons=state(True,mark,1)
        clip,=session.glob("clip-000000-*.mkv")
        require(same==bar and not list(session.glob("*.part.mkv")) and len(list(session.glob("clip-*.mkv")))==1,
                "Expected exactly one sealed segment after manual pause")
        digest=hashlib.sha256(clip.read_bytes()).digest()
        paint(2)
        mark=len(events())
        tap(bar,position(buttons[0]))
        same,buttons=state(False,mark,2)
        require(same==bar and busy in events()[mark:], "Continue missing processing caption")
        second,=session.glob("pending-000001-*.part.mkv")
        intact(second,[clip])
        require(hashlib.sha256(clip.read_bytes()).digest()==digest,"Resume rewrote sealed clip")
        note(f"F09-09 manual pause sealed only {clip.name}, Continue showed processing caption")
        # Keep this take for strict full-frame inspection of the dialogs.
        if mode=="confirm-full":
            settle(.6,guard)
            return buttons
        mark=question(0,second,[clip],True)
        wait(lambda:not session.exists() and len(sessions())==1,"replacement committed",20)
        same,buttons=state(False,mark,1)
        new,=sessions()
        require(same==bar and new!=session and len(list(new.glob("pending-000000-*.part.mkv")))==1 and
                not list(new.glob("clip-*.mkv")), "Expected a fresh unsealed replacement")
        settle(.5,guard)
        return buttons

    try:
        back=u.CreateWindowExW(0x08000088,cls.name,"Controller background",0x80000000,*screen,
                               None,None,cls.instance,None)
        source=u.CreateWindowExW(0x40008,cls.name,"Controller page",0x80000000,*tile,
                                 None,None,cls.instance,None)
        require(back and source,"Missing test pages")
        for handle,show in ((back,4),(source,5)):
            u.ShowWindow(ptr(handle),show)
            u.UpdateWindow(ptr(handle))
        wait(lambda: {source,back}<=painted.keys(),"painted background")
        env={key:os.environ[key] for key in ("SystemRoot","WINDIR","SystemDrive","COMSPEC","RUNNER_TEMP",
             "GITHUB_ACTIONS","GITHUB_RUN_ID","RUNNER_ENVIRONMENT","RUNNER_OS") if key in os.environ}
        env.update(TEMP=str(run_dir),TMP=str(run_dir),USERPROFILE=str(run_dir),APPDATA=str(run_dir),
                   LOCALAPPDATA=str(run_dir),PATH=str(Path(env["SystemRoot"])/"System32"),
                   DOTNET_EnableDiagnostics="0",FLYPIN_INPUT_OBSERVE="1",FLYPIN_RECORD_BAR=mode)
        process=win.process=sp.Popen([str(app/win.exe.name)],cwd=app,env=env,stdin=sp.DEVNULL,
                                     stdout=sp.DEVNULL,stderr=sp.DEVNULL)
        process.folder=app
        wait(lambda: row("resident")==["ready"] and stage(None),"isolated tray app",16)
        settle(.45)
        require(all(u.WindowFromPoint(w.POINT(a,b))==back for a in (0,1023) for b in (0,767)) and
                u.WindowFromPoint(w.POINT(114,80))==source and u.SetCursorPos(114,80),"Backdrop covered")
        if u.GetForegroundWindow()!=source:
            desktop()
            u.mouse_event(2,0,0,0,0)
            u.mouse_event(4,0,0,0,0)
        wait(lambda: u.GetForegroundWindow()==source,"active test page")
        press(source,0x70)
        picker=wait(lambda: stage(win.picker_title),"F1 selection",12)
        wait(lambda: any(s.startswith("ready ") for s in events()),"selection active")
        if full:
            press(picker,ord("A"),ctrl=True)
        else:
            for a in (105,114):
                focus(picker)
                require(u.WindowFromPoint(w.POINT(a,80))==picker and u.SetCursorPos(a,80),"Page hover")
                settle(.14)
            wait(lambda: "hover=34,24,320,128" in row("picker"),"exact window")
            click(picker,(114,80))
        wait(lambda: f"toolbar {x},{y},{width},{height}" in events() and
             f"snapped={not full}" in row("picker"),"expected recording selection")
        for hwnd in (back,source):
            require(u.SetWindowPos(ptr(hwnd),ptr(-2),0,0,0,0,0x13),"Lowering owned selection fixture")
        press(picker,ord("G"))
        dialog=wait(lambda: next((h for h,name in win.visible() if name=="录制选项" and
                                 u.GetForegroundWindow()==h),None),"recording options",16)
        choices=wait(lambda: row("options") if "ready=True" in row("options") and "-" not in row("options")
                     else None,"normal silent mode")
        note(f"{case} {mode} {target} {' '.join(row('hint'))}")
        if narrow:
            require(row("work")==[f"0,0,390,{work.bottom}"] and "notice=True" in choices,
                    "FlyPin did not see the narrow shell workspace or F8 notice")
        since=len(events())
        if quick:
            box=wait(lambda:row("fast") if row("fast")[1:]==["False"] and row("fast")[0]!="-" else None,"quick option")
            tap(dialog,position(box[0]))
            wait(lambda:row("fast")[1:]==["True"],"quick selected")
        tap(dialog,position(choices[0]),arm=True)
        bar,buttons=state(False,since,1)
        if quick:
            settle(.75,guard)
            session,=output.glob(".FlyPin-*")
            fragment,=session.glob("pending-000000-*.part.mkv")
            require(fragment.stat().st_size>0 and not movie.exists(),"missing active quick session")
            if mode=="quick-combined":
                (run_dir/"exit.request").touch(exist_ok=False)
                wait(lambda:(run_dir/"exit.accepted").exists(),"worker armed before mode switch",4)
            if layout:
                from windows_record_layout import change
                change(interruption.expanded)
            else:
                (run_dir/"exit.request").touch(exist_ok=False)
            def notice():
                guard()
                seen=row("confirm")
                return seen if len(seen)==4 and "-" not in seen else None
            hwnd,ok,exact,clip=wait(notice,"one recovery notice and sealed clip",25)
            require(row("notice")==["1","published=True"] and exact=="True" and not row("editing") and
                    not session.exists() and list(output.iterdir())==[movie],"quick publication or message mismatch")
            if mode!="quick-layout":
                receipt=(run_dir/"exit.result").read_text(encoding="utf-8")
                require(re.fullmatch(r"exit=93 progress=[0-9]+",receipt) and (run_dir/"exit.accepted").exists(),receipt)
            interruption.session=session
            interruption.first_frames=int(re.fullmatch(r"clip-000000-([0-9]{10})[.]mkv",clip)[1])
            if mode=="quick-combined":
                require(row("limits")==["1",str(interruption.first_frames)],f"recorded limit mismatch {row('limits')}")
                note(f"combined 1920x1080 worker {receipt} one durable limit={interruption.first_frames}")
            before=movie.stat().st_mtime_ns,hashlib.sha256(movie.read_bytes()).digest()
            tap(int(hwnd),position(ok))
            wait(lambda:row("complete")==["saved","f8=False"],"quick confirmation")
            settle(.4)
            require(row("notice")==["1","published=True"] and not row("editing") and not row("failure") and
                    list(output.iterdir())==[movie] and before==(movie.stat().st_mtime_ns,hashlib.sha256(movie.read_bytes()).digest()),
                    "second publication or unexpected editor")
            verify(app/"env/bin/ffmpeg.exe",movie,width,height,interruption)
            note(f"PASS F09-15 {mode} {clip}, published before notice, no rewrite or editor, {checks} checks")
            return
        if mode in ("confirm","confirm-full","layout-modal"):
            buttons=confirm_recording(bar)
        elif interruption:
            buttons=interruption.interrupt(app,bar,guard,paint)
        else:
            since=len(events())
            pause(bar,buttons)
            same,buttons=state(True,since,1)
            require(same==bar,"Pause replaced HWND")
            if compact or mode=="ink":
                paused_ink(bar)
            paint(1)
            settle(.38,guard)
            paint(2)
        if mode not in ("confirm","confirm-full") and (not interruption or interruption.resume):
            since=len(events())
            tap(bar,position(buttons[0]))
            same,buttons=state(False,since,2)
            require(same==bar,"Resume replaced HWND")
            settle(.55,guard)
            if interruption:
                interruption.check_resumed()
        if compact:
            since=len(events())
            if mode=="fallback-narrow":
                guard()
                (run_dir/"request-tray-pause").touch(exist_ok=False)
                wait(lambda: row("tray")==["primary-callback"],"primary tray callback reached")
                note(f"{case} {mode} actual primary tray callback (no shell click during recording)")
            else:
                pause(bar,buttons)
            same,buttons=state(True,since,2)
            require(same==bar,"Second pause replaced HWND")
        tap(bar,position(buttons[1]))
        wait(lambda: row("editing")==["opened"],"actual video editor",20)
        wait(lambda: row("complete")==["saved","f8=False"] and row("export")==["True"],"export",35)
        require(not row("failure") and list(output.iterdir())==[movie],"Unexpected editor failure or output")
        if compact:
            require((preference.read_bytes()==b"1" if privacy else not preference.exists()) and
                    not u.IsWindow(ptr(bar)), "Privacy preference changed or controller survived export")
            note(f"{case} {mode} privacy preference unchanged, original HWND destroyed, F8 released")
        verify(app/"env/bin/ffmpeg.exe",movie,width,height,interruption,replacement=mode=="confirm",ink=mode=="ink")
        if layout:
            if not mode.startswith("layout-both-"): require(row("boundaries")==["1"],"Layout change did not trim exactly one live segment")
            require(row("limits")==["1",str(interruption.first_frames)],"Pending frame limit did not match sealed clip")
            note(f"F09-15 observed one durable limit={interruption.first_frames}, mode={mode}, remuxes={row('boundaries')}")
        note(f"{case} {mode} same native window, {checks} coverage checks")
        require(f"notice={compact}" in choices,"Incorrect F8 hint in options")
        note(f"PASS {case} {mode} no controller or pause in movie")
    finally:
        locked.clear()
        if layout:
            note(f"F09-15 {mode} rejected {len(shifts)} system reposition requests on fixture only {shifts[:4]}")
        if process:
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=5)
        for hwnd in (source,back):
            if hwnd:
                u.DestroyWindow(ptr(hwnd))
        u.UnregisterClassW(cls.name,ptr(cls.instance))
        for brush in brushes:
            g.DeleteObject(ptr(brush))


def check_host():
    require(win.exe.resolve(strict=True)==win.exe and not (win.publish/"env/data").exists() and
            (win.publish/"env/recorder/FlyPin.Recording.exe").is_file(),"Fresh Windows publish required")
    with (win.publish/"env/bin/ffmpeg.exe").open("rb") as f:
        require(hashlib.file_digest(f,"sha256").hexdigest()=="09948d4cdd0650da6ff5a87577469f2a218dc2615ae379f8f734d24c49de0f73",
                "Unexpected FFmpeg executable")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    require(tuple(u.GetSystemMetrics(i) for i in (0,1,80))==(1024,768,1),"Expected single 1024x768 host")


def main():
    modes=sys.argv[1:]
    require(modes and set(modes)<={"ink","standard","full","private-full","fallback-full"} and len(modes)==len(set(modes)),
            "Choose ink/standard/full/private-full/fallback-full")
    check_host()
    failed=[]
    for mode in modes:
        watchdog=threading.Timer(145,win.abort,args=(mode,))
        watchdog.daemon=True
        watchdog.start()
        try:
            run(mode)
        except Exception as exc:
            detail=[s for s in events() if s.startswith("real ")][-8:] if win.process else []
            note(f"FAIL F09-09 {mode} {exc} {detail}")
            failed.append(mode)
        finally:
            watchdog.cancel()
    require(not failed,"F09-09 failed "+",".join(failed))


if __name__=="__main__":
    try:
        main()
        note("PASS")
    except Exception as exc:
        note("FAIL "+str(exc))
        raise

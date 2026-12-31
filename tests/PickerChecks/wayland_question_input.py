"""A local WebKit page and a native FlyPin chat on the driver's private seat."""
from pathlib import Path
import os
import re


def local_page(window,full):
    import gi
    gi.require_version("WebKit2","4.1")
    from gi.repository import Gdk, WebKit2
    web = WebKit2.WebView.new_with_context(WebKit2.WebContext.new_ephemeral())
    window.add(web)
    # Never navigate outside this inline page or load remote resources.
    document = """<!doctype html><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'">
<style>body{margin:0;height:16000px;background:repeating-linear-gradient(#97c1eb 0 100px,#49759a 100px 200px)}</style>
<h2>FlyPin local WebKit lesson</h2>
<script>
let keys=0;
function update(){document.title='FlyPin-'+Math.round(scrollY)+'-'+keys}
for(const kind of ['keydown','keyup']) addEventListener(kind,e=>{
 if(e.key==='Enter'||e.key==='Escape'||e.key==='z') keys++; update()});
addEventListener('scroll',update); update()</script>"""
    if full:
        web.wheel_events = []
        def observe(_,event):
            web.wheel_events.append((round(event.x),round(event.y),int(event.direction),
                                     round(event.get_scroll_deltas()[2],2)))
            return False
        web.connect("scroll-event",observe)
        document = document.replace("function update(){", """
let wheels=0,last=0;
addEventListener("wheel",e=>{wheels++;last=Math.round(e.deltaY);update()},{passive:true});
function update(){""").replace("+'-'+keys}", """
 +'-'+keys+'-wheel='+wheels+','+last+'-height='+document.scrollingElement.scrollHeight+','+innerHeight}""")
    web.load_html(document,None)

    def leave(_,event):
        if event.keyval==Gdk.KEY_F11 and window.is_active():
            window.unfullscreen()
            return True
        return False

    window.connect("key-release-event",leave)
    return web


def run(name,out,window,web,clip,actions,requested,events,released,focus_changes,
        move,xd,key,wait,settle,snap,picker):
    import cv2
    import numpy as np
    from gi.repository import Gdk
    cv2.setNumThreads(1)
    full = name=="question-fullscreen"
    from_chat = name=="question-chat"
    gnome = os.getenv("FLYPIN_FOCUS_COMPOSITOR")=="gnome"
    log = Path("input-events.txt")
    details = []

    def note(line):
        details.append(line)
        print(line,flush=True)
        (out/"steps.txt").write_text("\n".join(details)+"\n")

    def lines():
        return log.read_text().splitlines() if log.exists() else []

    def read(record,**match):
        latest = next((s for s in reversed(lines()) if s.startswith(record+" ")),"")
        data = dict(s.split("=",1) for s in latest.split()[1:] if "=" in s)
        return data if all(data.get(k)==str(v) for k,v in match.items()) else {}

    def chat(**match):
        return read("question",**match)

    def client(**match):
        return read("client",**match)

    def point(key):
        return tuple(map(int,client()[key].split(",")))

    def offset():
        return int(chat()["offset"])

    def page():
        state = re.fullmatch(r"FlyPin-(\d+)-(\d+)(?:-wheel=.+)?",web.get_title() or "")
        assert state and int(state[2])==0,("key leaked to WebKit",web.get_title())
        return int(state[1])

    def screen_full():
        return bool(window.get_window().get_state() & Gdk.WindowState.FULLSCREEN)

    def page_active():
        return window.is_active() and client(active=False)

    def chat_active():
        return not window.is_active() and client(active=True)

    def click(p):
        move(*p)
        settle(.15)
        xd("mousedown",1,"sleep",".12","mouseup",1)
        settle(.35)

    def wheel(p,direction):
        move(*p)
        settle(.18)
        xd("click",direction)
        settle(.45)

    render_number = 0

    def locate(label):
        # Neither the client nor the GTK source can read desktop coordinates.
        # Match the actual chat body, away from decorations, on external Xvfb.
        nonlocal render_number
        render_number += 1
        idx = render_number
        Path("render-chat-"+str(idx)).touch(exist_ok=False)
        wait(lambda:"rendered "+str(idx) in lines(),"chat render")
        ref = cv2.imread("chat-"+str(idx)+".png")
        h,w = ref.shape[:2]
        assert 385<=w<=550 and 450<=h<=700,(w,h)
        pad = 18
        patch = ref[pad:h-pad,pad:w-pad]
        assert patch.std()>8
        for _ in range(3):
            frame = np.asarray(snap(label))[:,:,::-1].copy()
            _,score,_,(x,y) = cv2.minMaxLoc(cv2.matchTemplate(frame,patch,cv2.TM_CCOEFF_NORMED))
            actual = frame[y:y+h-2*pad,x:x+w-2*pad]
            agreement = np.mean(cv2.absdiff(patch,actual).max(axis=2)<=8)
            if score>.72 and agreement>.76:
                note(f"{label} chat=({x-pad},{y-pad},{w},{h}) score={score:.2f}/{agreement:.2f}")
                return (x-pad,y-pad,w,h)
            settle(.16)
        note(f"{label} chat not visible score={score:.2f}/{agreement:.2f}")
        return None

    def target(bounds,field):
        bx,by = point(field)
        return bounds[0]+bx,bounds[1]+by

    wait(lambda:actions==["CreateSession","BindShortcuts"] and (web.get_title() or "").startswith("FlyPin-0-0") and
         screen_full()==full and web.get_allocated_width()>1400 and web.get_allocated_height()>800,
         "loaded local WebKit and private GlobalShortcuts",12)
    assert window.is_active() and "Wayland" in Gdk.Display.get_default().__gtype__.name
    click((152,420))
    assert web.has_focus() and page()==0
    if full:
        # First measure a physical wheel on the page alone. Distinguish
        # direction, delivery to GTK, DOM input and actual page movement.
        for down in (5,4):
            wheel((1450,555),down)
            note(f"source button={down} GTK={web.wheel_events[-3:]} DOM={web.get_title()}")
            if page()>0:
                break
        assert page()>0,"WebKit failed to scroll before opening chat"
        key("Home")
        wait(lambda:page()==0,"page returned to top")
        web.wheel_events.clear()
    marker = "FlyPin offline page"
    clip.set_text(marker,-1)
    settle(.25)
    assert clip.wait_for_text()==marker
    original = snap("web")
    focus_changes.clear()
    Path("open-question").touch(exist_ok=False)
    wait(lambda:chat(queued=0,draft="same",selecting=False,valid=True) and client(top=True)
         and offset()>0,"one offline question")
    settle(.65)
    initial_passive = chat().get("passive")=="True"
    initial_focus = bool(page_active()) and False not in focus_changes
    note(f"WebKit full={full} chat passive={initial_passive} page kept focus={initial_focus}")
    shown = locate("first")
    if not full:
        assert shown, "question not visible over maximized page"
    side = (1450,555) if not shown or shown[0]+shown[2]<1390 else (108,555)

    def focus_page():
        if not page_active():
            click(side)
        wait(page_active,"page foreground")
        settle(.28)
        assert screen_full()==full and web.has_focus()

    def check_layer():
        if not gnome:
            return
        expected = ("focus=page page="+("full" if full else "normal")+
                    " id=true above=true top=true overlap=true")
        if os.getenv("FLYPIN_CHECK_PASSIVE")=="1" and full:
            expected += " mode=1 overview=false chatRole=2"
        state = out/"shell-state.txt"
        wait(lambda:state.is_file() and state.read_text().splitlines()[-1:]==[expected],
             "native GNOME question layer over active page")

    if from_chat:
        click(target(shown,"box"))
        wait(lambda:chat_active() and chat(focused=True),"native chat draft focus")
    else:
        focus_page()

    if name=="question-overlap":
        # A topmost flag alone is insufficient. The document must now have
        # keyboard focus and the overlapping chat must still receive its wheel.
        visible = locate("overlap")
        before,prior = page(),offset()
        wheel(target(visible or shown,"view"),4 if visible else 5)
        note(f"activated WebKit y={before}->{page()} chat offset={prior}->{offset()}")
        assert page_active() and visible and offset()<prior and page()==before,(
            "F08-12 chat lost stacking over activated page",bool(visible),before,page(),prior,offset())
        check_layer()
        return "F08-12 visible above active WebKit, chat wheel retained: "+details[-1]

    def check_clipboard(i):
        # Weston may deactivate the selector before it restores the page.
        # Query the current selection only from the actual focused client.
        wait(lambda:page_active() or chat_active(),"restored clipboard owner")
        if page_active():
            assert clip.wait_for_text()==marker
        else:
            Path("read-clipboard-"+str(i)).touch(exist_ok=False)
            wait(lambda:any(s.startswith(f"clipboard {i} ") for s in lines()),"read clipboard")
            assert f"clipboard {i} True" in lines()

    def select(i):
        if from_chat:
            assert chat_active() and chat(focused=True)
        else:
            assert page_active()
        assert screen_full()==full
        before = page()
        start = len(picker())
        chat_at = len(lines())
        key("F1")
        wait(lambda:requested==[True]*i and chat(selecting=True) and
             any(s.startswith("open Avalonia.Wayland ") for s in picker()[start:]),
             "F1 to native selector",14)
        settle(.75)
        opened = [s for s in picker()[start:] if s.startswith("open ")]
        assert len(opened)==1 and actions.count("F1")==(0 if from_chat else i), (opened,actions)
        assert (lines()[chat_at:].count("chat-down F1")==1)==from_chat
        # An actual drag inside the full-screen grant must replace its initial
        # rectangle. Check the routed toolbar, never set a selection from code.
        for op in ((144,144),("mousedown",1),(262,236),(384,324),("mouseup",1)):
            if isinstance(op[0],int):
                move(*op)
            else:
                xd(*op)
            settle(.16)
        wait(lambda:"toolbar 144,144,240,180" in picker()[start:],"240x180 question toolbar")
        snap("selection-"+str(i))
        return before,start,chat_at,opened[0]

    def shot(i,accept,total):
        before,start,chat_at,opened = select(i)
        key("Return" if accept else "Escape")
        wait(lambda:picker()[start:].count("closed")==1 and
             chat(selecting=False,queued=total,draft="same",valid=True) and
             (accept or client(cancelled=True)),"selection result")
        settle(.45)
        if not accept:
            wait(chat_active if from_chat else page_active,"cancel restored initial owner")
        if from_chat:
            wait(lambda:chat_active() and chat(focused=True),"draft regained native focus")
        physical = "Enter" if accept else "Escape"
        routed = picker()[start:]
        assert routed.count("down "+physical)==routed.count("up "+physical)==1,routed
        assert not any(s in events+released for s in ("Escape","Return","KP_Enter")),(events,released)
        assert not any(s in lines()[chat_at:] for s in
                       ("chat-"+edge+" "+k for edge in ("down","up") for k in ("Escape","Enter","Return")))
        assert page()==before and screen_full()==full
        assert picker()[start:].count("press")==picker()[start:].count("release")==1
        check_clipboard(i)
        note(f"{'Enter' if accept else 'Esc'} queued={total} page={window.is_active()} "
             f"draft={chat()['focused']} picker={opened}")
        snap("returned-"+str(i))

    if name.startswith("question-copy"):
        import io
        from PIL import Image
        before,start,chat_at,_ = select(1)
        held = name=="question-copy-hold"
        if held or name=="question-copy-weston":
            xd("keydown","Control_L","keydown","c")
            try:
                settle(.12)
                xd("keyup","c")
                if held:
                    wait(lambda:"closed" in picker()[start:],"Ctrl held after releasing C",2)
                    note("closed while Ctrl still held")
                else:
                    settle(.035)
            finally:
                xd("keyup","Control_L")
        else:
            key("ctrl+c")
        wait(lambda:picker()[start:].count("closed")==1 and page_active() and
             chat(queued=0,draft="same",valid=True,selecting=False),"explicit copy returned to page")
        settle(.45)
        assert actions==["CreateSession","BindShortcuts","F1"] and requested==[True]
        assert picker()[start:].count("down C")==picker()[start:].count("up C")==1,picker()[start:]
        assert picker()[start:].count("press")==picker()[start:].count("release")==1
        assert chat(queued=0,draft="same",valid=True,selecting=False) and page()==before
        targets = clip.wait_for_targets()[1] or []
        routes = [s for s in lines()[chat_at:] if s.startswith("bitmap ")]
        note(f"{name} routes={routes} status={client()} GTK targets={[a.name() for a in targets]}")
        expected_route = "native" if name in ("question-copy-weston","question-copy-hold") else "wl-copy"
        assert routes==["bitmap "+expected_route],routes
        wait(lambda:client(copied=True) and clip.wait_is_image_available(),"GTK image/png")
        atom = Gdk.Atom.intern("image/png",False)
        offered = clip.wait_for_contents(atom)
        raw = bytes(offered.get_data() or b"") if offered else b""
        (out/"offered.png").write_bytes(raw)
        # A second consumer must be able to request the image independently.
        pixels = clip.wait_for_image()
        note(f"GTK raw image/png bytes={len(raw)} signature={raw[:8].hex()} second pixbuf={bool(pixels)}")
        assert raw.startswith(b"\x89PNG\r\n\x1a\n"),"GTK did not receive encoded PNG"
        first = Image.open(io.BytesIO(raw)).convert("RGB")
        assert pixels,"GTK second image read failed"
        actual = Image.open(io.BytesIO(pixels.save_to_bufferv("png",[],[])[1])).convert("RGB")
        actual.save(out/"clipboard.png")
        with Image.open(out/"source-1.png") as source:
            expected = source.convert("RGB").crop((144,144,384,324))
        assert first.size==actual.size==(240,180) and first.tobytes()==actual.tobytes()==expected.tobytes(),(
            first.size,actual.size)
        snap("returned-copy")
        result = (f"F08-14 Ctrl+C {expected_route} GTK PNG {len(raw)} bytes and pixbuf 43200 exact pixels twice, queued=0 draft retained, private F1 and Screenshot; "
                  f"WebKit down/up={events}/{released}")
        note(result)
        assert set(events)=={"F1"} and "F1" in released and set(released)<=(
            {"F1","Control_L"} if held else {"F1"}),("shortcut leaked to WebKit",events,released)
        assert not any(s.startswith(("chat-down ","chat-up ")) for s in lines()[chat_at:])
        return result

    if not full:
        shot(1,False,0)
        shot(2,True,1)
        assert actions==["CreateSession","BindShortcuts"]+([] if from_chat else ["F1","F1"])
        return ("F08-14 "+name+" Esc returned focus, Enter queued one 240x180, draft and clipboard retained; "
                +("local F1" if from_chat else "private F1 portal")+"; private Screenshot")

    chat_wheels = 0
    restored = 0
    for i in (1,2):
        focus_page()
        shot(i,True,i)
        if gnome:
            restored += int(bool(page_active()))
            # Observe automatic restoration separately. A real page click
            # tests whether the chat remains on top even after reactivation.
            focus_page()
        wait(lambda:offset()>0,"scrollable conversation")
        old,prior = page(),offset()
        wheel(side,down)
        note(f"page point={side} button={down} GTK={web.wheel_events[-3:]} DOM={web.get_title()}")
        wait(lambda:page()>old,"WebKit scroll")
        web_end = page()
        assert offset()==prior
        visible = locate("after-page-wheel-"+str(i))
        if visible:
            wheel(target(visible,"view"),4)
            wait(lambda:offset()<prior,"question independently scrolled")
            assert page()==web_end
            check_layer()
            chat_wheels += 1
        note(f"web={old}->{web_end} chat={prior}->{offset()} activePage={window.is_active()}")
    focus_page()
    lost = focus_changes.count(False)
    key("F11")
    wait(lambda:not screen_full(),"leave fullscreen")
    settle(.6)
    visible = locate("after-F11")
    if not visible and not gnome:
        # Weston uses Super+Tab, as in the pre-existing focus-loss test.
        if os.getenv("FLYPIN_FOCUS_COMPOSITOR")=="weston":
            xd("keydown","Super_L")
            try:
                key("Tab")
            finally:
                xd("keyup","Super_L")
        else:
            key("alt+Tab")
        settle(.5)
        visible = locate("after-user-switch")
    assert visible,"chat still obscured after exiting fullscreen"
    click(target(visible,"box"))
    wait(lambda:chat_active() and chat(focused=True),"chat focus after fullscreen")
    key("z")
    wait(lambda:chat(draft="edited",valid=True,queued=2),"typing after fullscreen")
    snap("typed")
    page()
    if gnome:
        assert chat_wheels==2,("GNOME chat obscured",chat_wheels)
        if os.getenv("FLYPIN_CHECK_PASSIVE")=="1":
            assert initial_passive and initial_focus and lost==0 and restored==2, (
                "fullscreen focus lost",initial_passive,initial_focus,lost,restored)
    return (f"F08-16 WebKit x2 queued, page wheels=2 chat wheels={chat_wheels} typing restored, "
            f"passive={initial_passive} initial focus kept={initial_focus} lost={lost}, private portals"+
            (f" automatic page return={restored}/2" if gnome else ""))

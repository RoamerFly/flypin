"""Drive the production question commands on an empty Xvfb display with local Chrome."""
import os
from pathlib import Path
import re
import secrets
import shutil
import subprocess as sp
import tempfile


def run(t):
    assert os.getenv("RUNNER_ENVIRONMENT") == "github-hosted" and os.getenv("GITHUB_ACTIONS") == "true"
    assert os.getenv("FLYPIN_XVFB") == "1" and os.getenv("XDG_SESSION_TYPE") == "x11"
    folder = t.binary.parent
    assert folder.is_relative_to(Path(os.environ["RUNNER_TEMP"]).resolve())
    mode = t.scenario.removeprefix("question-")
    assert mode in ("web", "chat", "fullscreen", "transition")
    marker = "FlyPinPage" + secrets.token_hex(6)
    log = folder / "input-events.txt"
    assert not log.exists() and not (folder / "open-question").exists()
    chrome = shutil.which("google-chrome") or shutil.which("google-chrome-stable")
    assert chrome and os.geteuid() != 0, "Hosted Chrome as a non-root user required"
    t.log_step(mode, sp.check_output([chrome, "--version"], text=True, timeout=5).strip())

    def lines():
        return log.read_text(encoding="utf-8").splitlines() if log.exists() else []

    def fields(kind, **match):
        latest = next((s for s in reversed(lines()) if s.startswith(kind+" ")), "")
        parts = dict(field.split("=", 1) for field in latest.split()[1:] if "=" in field)
        return parts if all(parts.get(k) == str(v) for k, v in match.items()) else {}

    def chat(**match):
        return fields("question", **match)

    def xid(line):
        return str(int(line.split()[0], 16)) if line else ""

    def chat_id():
        return xid(t.visible_window("FlyPin · 截图问答"))

    def active():
        return t.xd("getactivewindow")

    def clipboard():
        return sp.check_output(["xclip", "-selection", "clipboard", "-out"], timeout=3)

    # Chrome helpers may finish writing their profile after the browser exits.
    # Keep the profile in this job's private runner temp, outside the artifacts.
    base = Path(tempfile.mkdtemp(prefix="flypin-page-",dir=os.environ["RUNNER_TEMP"]))

    full = mode=="fullscreen"
    page = base / "page.html"
    page.write_text("""<!DOCTYPE html><meta charset=utf-8>
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'">
<style>body{height:15000px;background:repeating-linear-gradient(#97c1eb 0 100px,#49759a 100px 200px);}</style>
<h1>FlyPin local lesson</h1><script>
let enter=0,esc=0;
function update(){document.title='TOKEN-'+Math.round(scrollY)+'-'+enter+'-'+esc;}
addEventListener('keydown',e=>{if(e.key==='Enter') enter++; if(e.key==='Escape') esc++;update()});
addEventListener('scroll',update);update()</script>""".replace("TOKEN",marker), encoding="utf8")
    args = [chrome, "--user-data-dir="+str(base/"chrome"), "--no-first-run",
            "--no-default-browser-check", "--disable-background-networking", "--disable-sync",
            "--disable-extensions", "--disable-gpu", "--disable-dev-shm-usage",
            "--ozone-platform=x11", "--start-maximized", page.as_uri()]
    with sp.Popen(args, stdout=sp.DEVNULL, stderr=sp.DEVNULL) as browser:
        try:
            def found():
                result = sp.run(["xdotool","search","--onlyvisible","--name","^"+marker+"-"],
                                text=True,capture_output=True,timeout=3)
                return result.stdout.split()
            t.wait(lambda: browser.poll() is not None or len(found())==1, "unique Chrome document", 12)
            assert browser.poll() is None, "Chrome exited during local fixture startup"
            web, = found()
            assert int(t.xd("getwindowpid",web)) == browser.pid, "Unexpected browser owner"
            def page_y():
                title = t.xd("getwindowname",web)
                match = re.match(marker+r"-(\d+)-(\d+)-(\d+)\b",title)
                assert match and match.groups()[1:] == ("0","0"), "Missing local page or key leaked to browser"
                return int(match[1])

            def state():
                return t.observe("xprop","-id",web,"_NET_WM_STATE")

            def windowed():
                flags = state()
                return all(k in flags for k in ("MAXIMIZED_VERT", "MAXIMIZED_HORZ")) and "FULLSCREEN" not in flags

            t.wait(lambda: active()==web and windowed(), "maximized Chrome")
            if full:
                t.xd("key","F11")
                t.wait(lambda: "FULLSCREEN" in state() and active()==web, "Chrome F11")
                t.settle(3.2)
            assert page_y()==0
            sp.run(["xclip","-selection","clipboard"],input=marker.encode(),check=True,
                   stdout=sp.DEVNULL,stderr=sp.DEVNULL,timeout=3)
            assert clipboard()==marker.encode()
            (folder / "open-question").touch(exist_ok=False)
            t.wait(lambda: chat_id() and chat(valid=True, queued=0, draft="same",
                   selecting=False, passive=full), "initial offline question and activation mode", 12)
            panel = chat_id()
            assert int(t.xd("getwindowpid",panel))==t.proc.pid
            t.settle(.35)
            if mode in ("web","transition"):
                t.xd("windowactivate",web)
            origin = panel if mode=="chat" else web
            t.wait(lambda: active()==origin and (mode!="chat" or chat(focused=True)), "initial focus")
            t.log_step(mode,"Chrome and chat identified, passive",full,"draft focus",chat()["focused"])
            def verify(owner):
                assert active()==owner and chat_id()==panel and browser.poll() is None
                assert ("FULLSCREEN" in state())==full
                page_y()

            def shot(accept, total):
                verify(origin)
                start = len(lines())
                t.xd("key","F1")
                t.wait(lambda: t.selector() and chat(selecting=True) and
                       fields("picker",ready=True,passive=full), "F1 question selection",14)
                selector = xid(t.selector())
                owner = web if full else selector
                t.settle(.32)
                verify(owner)
                t.xd("mousemove",144,144)
                t.settle(.16)
                t.drag(144,144,384,324)
                t.wait(lambda: fields("picker",bar=True,rect="144,144,240,180",passive=full),
                       "retained 240x180 selection")
                verify(owner)
                t.xd("key","Return" if accept else "Escape")
                t.wait(lambda: not t.selector() and chat(selecting=False, queued=total, draft="same",valid=True)
                       and (accept or chat(cancelled=True)), "return from capture and offline queue")
                t.settle(.4)
                assert lines()[start:].count("picker closed")==1
                assert clipboard()==marker.encode() and chat_id()==panel and not t.selector()
                if full or not accept or mode=="chat":
                    verify(origin)
                if mode=="chat":
                    assert chat(focused=True), "lost draft focus"
                t.log_step(mode, "Enter" if accept else "Esc", "queued",total,"size 240x180 draft and clipboard retained, browser y",page_y())

            if mode in ("web","chat"):
                shot(False,0)
                shot(True,1)
                t.log_step("F08-14",mode,"cancel and continue")
                return

            def point(key):
                return tuple(map(int, chat()[key].split(",")))

            def offset():
                return int(chat()["offset"])

            def transient():
                result = sp.run(["xprop","-id",panel,"WM_TRANSIENT_FOR"],text=True,capture_output=True,timeout=3)
                assert result.returncode==0
                return any(int(value,16)==int(web) for value in re.findall(r"0x[a-fA-F0-9]+",result.stdout))

            def hit(key, expected_owner):
                point_xy = point(key)
                t.xd("mousemove",*point_xy)
                t.settle(.22)
                # XQueryPointer identifies the child under the pointer at
                # each tree level, including an Openbox decoration frame.
                import ctypes as c
                x = c.CDLL("libX11.so.6")
                x.XOpenDisplay.restype = c.c_void_p
                x.XDefaultRootWindow.restype = c.c_ulong
                display = c.c_void_p(x.XOpenDisplay(None))
                assert display
                try:
                    root, child = c.c_ulong(), c.c_ulong()
                    px, py, local_x, local_y = (c.c_int() for _ in range(4))
                    flags = c.c_uint()
                    window = x.XDefaultRootWindow(display)
                    path = []
                    while window and len(path)<12:
                        path.append(str(window))
                        assert x.XQueryPointer(display,c.c_ulong(window),c.byref(root),c.byref(child),
                            c.byref(px),c.byref(py),c.byref(local_x),c.byref(local_y),c.byref(flags))
                        window = child.value
                    assert (px.value,py.value)==point_xy
                finally:
                    x.XCloseDisplay(display)
                target = "panel" if panel in path else "web" if web in path else "other"
                summary = f"{key} at {point_xy} hit={target}, transient={transient()}, activeChrome={active()==web}, y={page_y()}, offset={offset()}"
                t.log_step(summary)
                if target != expected_owner:
                    stack = t.observe("xprop","-root","_NET_CLIENT_LIST_STACKING")
                    order = ["panel" if str(int(h,16))==panel else "web" for h in re.findall(r"0x[a-fA-F0-9]+",stack)
                             if str(int(h,16)) in (panel,web)]
                    raise RuntimeError(f"{summary}, bottom-up={order}")

            if mode=="transition":
                assert not transient()
                # Unlike the two capture rounds, open chat before entering
                # fullscreen. Do not send another F1 or create a new panel.
                t.xd("key","F11")
                full = True
                t.wait(lambda: "FULLSCREEN" in state() and chat(passive=True) and transient(),
                       "existing chat joins fullscreen")
                t.settle(1)
                verify(web)
                hit("view","panel")
                assert chat_id()==panel and chat(queued=0,draft="same")
                t.xd("key","F11")
                full = False
                t.wait(lambda: windowed() and chat(passive=False) and not transient(),
                       "existing chat released fullscreen relationship")
                verify(web)
                hit("box","panel")
                assert chat(queued=0,draft="same",valid=True) and clipboard()==marker.encode()
                t.log_step("existing panel above Chrome, hint released, draft and clipboard unchanged")
                return

            for count in (1,2):
                shot(True,count)
                t.wait(lambda: offset()>0, "scrollable transcript")
                prior_page,prior_chat=page_y(),offset()
                t.xd("mousemove",110,456,"click",5)
                t.wait(lambda: page_y()>prior_page,"Chrome wheel")
                t.settle(.45)
                web_end=page_y()
                assert offset()==prior_chat, "page wheel moved chat"
                verify(web)
                hit("view","panel")
                t.xd("click",4)
                t.wait(lambda: offset()<prior_chat,"chat wheel")
                t.settle(.35)
                verify(web)
                assert page_y()==web_end, "chat wheel moved page"
                t.log_step("F08-16",count,"Chrome",prior_page,"to",web_end,
                           "chat",prior_chat,"to",offset(),"foreground Chrome")
            t.xd("key","F11")
            t.wait(lambda: windowed() and chat(passive=False,queued=2), "exit F11, chat editable")
            t.settle(.3)
            assert not transient(), "fullscreen transient hint survived F11"
            hit("box","panel")
            t.xd("click",1)
            t.wait(lambda: active()==panel and chat(focused=True), "draft keyboard focus")
            t.xd("key","z")
            t.wait(lambda: chat(draft="edited",valid=True,queued=2), "typed z in draft")
            assert active()==panel and clipboard()==marker.encode()
            page_y()
            t.log_step("F08-16 restored typing after F11")
        except Exception:
            t.log_step("last input",lines()[-3:])
            raise
        finally:
            if browser.poll() is None:
                browser.terminate()
                try:
                    browser.wait(timeout=5)
                except sp.TimeoutExpired:
                    browser.kill()

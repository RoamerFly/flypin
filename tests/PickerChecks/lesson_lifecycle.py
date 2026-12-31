"""Exercise real tab capture in a disposable browser on an isolated display."""
import ast
import base64
import ctypes
import hashlib
import json
import os
import platform
import signal
import subprocess
from pathlib import Path
import sys
import tempfile
import traceback
import uuid

from playwright.sync_api import sync_playwright


def checkpoint(label):
    if not intel_stop:
        return
    # A stalled browser command may prevent Playwright's cleanup and the
    # outer error handler from running. Record the operation *before* it.
    with (output / "stages.txt").open("a",encoding="utf-8") as f:
        print(label,file=f)
    def stalled(*_):
        print("::warning title=F09-02 Intel::Still waiting after 18s at "+label,flush=True)
    signal.signal(signal.SIGALRM,stalled)
    signal.alarm(18)


def require_isolation():
    if sys.platform == "win32":
        user = ctypes.windll.user32
        user.GetThreadDesktop.restype = ctypes.c_void_p
        desk = user.GetThreadDesktop(ctypes.windll.kernel32.GetCurrentThreadId())
        name = ctypes.create_unicode_buffer(256)
        size = ctypes.c_ulong()
        if not user.GetUserObjectInformationW(ctypes.c_void_p(desk), 2, name, ctypes.sizeof(name),
                                               ctypes.byref(size)) or not name.value.startswith("FlyPin-Parity-"):
            raise RuntimeError("Use a private FlyPin test desktop")
    elif os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or os.getenv("FLYPIN_BUILD_ONLY") != "1":
        raise RuntimeError("Requires an isolated hosted test runner")


def check(condition, message):
    if not condition:
        raise RuntimeError(message)
    with (output / "checks.txt").open("a", encoding="utf8") as log:
        print(message, file=log)
    print(message, flush=True)
    # Keep the public step annotations within GitHub's first ten notices.
    if cases==["browser-stop"] and (not intel_stop or message.startswith((
            "chrome ","chromium ","Sharing only","AX tagged","Native ended","Lesson quadrants",
            "Browser download event","Downloaded WebM","Same lesson still open"))):
        detail = message.replace("%","%25").replace("\n"," ").replace("\r"," ")[:350]
        print("::notice title=F09-02 "+output.parent.name+"::"+detail,flush=True)
    if os.getenv("FLYPIN_LESSON_HEADLESS")=="1" and os.getenv("GITHUB_ACTIONS")=="true":
        # Show the last completed checkpoint even when the browser hangs during teardown.
        detail = message.replace("%","%25").replace("\n"," ").replace("\r"," ")[:180]
        print("::notice title=Intel headless tab capture::"+detail, flush=True)


def deny(ctx):
    # Chromium itself rejects display capture under the iframe policy.
    # Do not replace getDisplayMedia or fabricate an ended event.
    wrapper = output / "restricted.html"
    wrapper.write_text(f"""<!doctype html><iframe width="1024" height="790"
      allow="display-capture 'none'" src="{recorder.as_uri()}"></iframe>""", encoding="utf8")
    parent = ctx.new_page()
    parent.goto(wrapper.as_uri())
    frame = parent.frame_locator("iframe")
    frame.locator("#start").click()
    frame.locator('body[data-state="idle"]').wait_for()
    check(frame.locator("#status").inner_text() == "未开始录制"
          and "已取消或未授权" in frame.locator("#hint").inner_text()
          and frame.locator("#start").is_enabled() and frame.locator("#mic").is_enabled()
          and frame.locator("#audio").is_enabled() and frame.locator("#save").is_hidden(),
          "Browser denial restores the idle controls without a download")
    parent.close()


def stop_from_edge(source, tag):
    # Only invoke the browser control associated with this disposable
    # fixture, never the recorder page or the desktop's sharing controls.
    require_isolation()
    helper = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101/lesson-tools/LessonStopWin.exe"
    if sys.platform != "win32" or channel != "msedge" or not helper.is_file() or source.title() != tag:
        raise RuntimeError("Expected local Edge lesson on a private desktop")
    done = subprocess.run([str(helper), tag], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          timeout=9, creationflags=subprocess.CREATE_NO_WINDOW)
    (output / "edge-control.txt").write_bytes(done.stdout)
    check(done.returncode == 0, "Invoked Edge Stop sharing via UI Automation, result " + str(done.returncode))


def native_control(work):
    require_isolation()
    root=Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    if (not __debug__ or os.getenv("GITHUB_ACTIONS")!="true" or os.geteuid()==0 or
            channel not in ("chrome","chromium") or os.getenv("FLYPIN_LESSON_HEADLESS")=="1" or
            recorder!=root/"assets/recorder.html" or output.parent.parent!=root/"artifacts/parity" or
            output.name!="lesson" or work.parent!=Path(os.environ["RUNNER_TEMP"]).resolve()):
        raise RuntimeError("Expected an isolated, headed lesson fixture")
    env=dict(os.environ,TMPDIR=str(work))
    if sys.platform=="darwin":
        arch={"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine())
        translated=subprocess.run(["sysctl","-in","sysctl.proc_translated"],stdout=subprocess.PIPE).stdout
        if arch!=output.parent.name or translated.strip()==b"1":
            raise RuntimeError("Expected native Mac")
        helper=work/"lesson-stop"
        source=Path(__file__).resolve().with_name("lesson_stop_mac.m")
        subprocess.run(["xcrun","clang","-O2","-fobjc-arc","-mmacosx-version-min=13.0","-framework","AppKit",
                        "-framework","ApplicationServices",source,"-o",helper],check=True,timeout=45)
        return [str(helper)],env
    if not sys.platform.startswith("linux") or output.parent.name!=os.getenv("XDG_SESSION_TYPE"):
        raise RuntimeError("Expected native Linux")
    if output.parent.name=="wayland":
        if os.getenv("DISPLAY") or os.getenv("WAYLAND_DISPLAY")!="flypin-lesson":
            raise RuntimeError("Expected native Weston")
    elif output.parent.name!="x11" or "xvfb-run." not in os.getenv("XAUTHORITY",""):
        raise RuntimeError("Expected Xvfb")
    if not os.getenv("DBUS_SESSION_BUS_ADDRESS"):
        raise RuntimeError("Expected private D-Bus session")
    # Start only the private session's accessibility bus. No desktop settings.
    address,=ast.literal_eval(subprocess.check_output(["gdbus","call","--session","--dest","org.a11y.Bus",
        "--object-path","/org/a11y/bus","--method","org.a11y.Bus.GetAddress"],text=True,timeout=6))
    if not address.startswith("unix:"):
        raise RuntimeError("Expected a local AT-SPI socket")
    env.update(AT_SPI_BUS_ADDRESS=address,NO_AT_BRIDGE="0",ACCESSIBILITY_ENABLED="1")
    return ["/usr/bin/python3","-IBu",str(Path(__file__).resolve().with_name("lesson_stop_atspi.py"))],env


def browser_pid(ctx):
    checkpoint("read browser PID")
    session=ctx.browser.new_browser_cdp_session()
    try:
        pid,=[int(p["id"]) for p in session.send("SystemInfo.getProcessInfo")["processInfo"] if p["type"]=="browser"]
    finally:
        session.detach()
    return pid


def stop_from_chrome(ctx,tag,source,page,fixture,control,pid=None):
    command,env=control
    checkpoint("confirm lesson and recorder tabs")
    if source.url!=fixture.as_uri() or page.url!=recorder.as_uri() or len(ctx.pages)!=2:
        raise RuntimeError("Expected only the recorder and the lesson")
    if intel_stop:
        # Bind the browser process to the nonce without waking the captured
        # page. The AX helper separately verifies the focused lesson window.
        args=subprocess.check_output(["/bin/ps","-ww","-p",str(pid),"-o","command="],text=True,timeout=3).split()
        if "--auto-select-tab-capture-source-by-title="+tag not in args or source.is_closed():
            raise RuntimeError("Unrelated or closed lesson")
        if channel!="chromium" or any(a.split("=",1)[0] in ("--disable-infobars","--headless") for a in args):
            raise RuntimeError("Expected headed Chromium with native infobars")
        command=[*command,str(pid),tag,"--lesson"]
    else:
        if source.title()!=tag or not source.evaluate("()=>document.visibilityState==='visible'"):
            raise RuntimeError("Expected foreground lesson")
        pid=browser_pid(ctx)
        command=[*command,str(pid),tag]
    check(pid>1, "Looking for the native Stop sharing control of the tagged browser")
    checkpoint("native browser control")
    done=subprocess.run(command,env=env,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,
                        text=True,timeout=14)
    (output/"browser-control.txt").write_text(done.stdout,encoding="utf-8")
    if intel_stop:
        for line in done.stdout.splitlines():
            if line.startswith(("AX buttons ","AX state ")):
                print("::notice title=Intel native controls::"+line.replace("%","%25")[:840],flush=True)
    if done.returncode!=0:
        if intel_stop and "focusedResult=-25204" in done.stdout:
            # Sample only this disposable browser. Keep a few main-thread
            # symbol names and discard the raw report with the private temp dir.
            try:
                report=Path(command[0]).parent/"browser-main-thread.txt"
                if report.parent.parent!=Path(os.environ["RUNNER_TEMP"]):
                    raise ValueError("Unexpected helper directory")
                subprocess.run(["/usr/bin/sample",str(pid),"1","20","-file",str(report)],
                               timeout=10,check=True,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
                import re
                symbols=[]
                for line in report.read_text(errors="replace").split("Call graph:",1)[1].splitlines():
                    if "Thread_" in line and symbols:
                        break
                    frame=re.search(r"\d+ +([-+\w :.\[\]<>_]+) \(in ([^()]+)\)",line)
                    if frame and not frame[1].startswith("0x"):
                        symbols.append(frame[1].strip()[:85])
                print("::notice title=Intel browser main thread::"+" / ".join(symbols[-12:])[:810],flush=True)
            except Exception as probe:
                print("::notice title=Intel browser main thread::"+type(probe).__name__,flush=True)
        raise RuntimeError(f"Native control exit {done.returncode}: {done.stdout[:210]} / {done.stdout[-145:]}")
    check(True,done.stdout.strip())


def observe_intel(page,states):
    # Read state transitions in the recorder's own event loop. No CDP
    # polling of a background renderer is needed during the share.
    prefix="FlyPin-test-state "
    def note(message):
        if message.text.startswith(prefix):
            states.append(json.loads(message.text[len(prefix):]))
            (output/"states.json").write_text(json.dumps(states,ensure_ascii=False),encoding="utf8")
    page.on("console",note)
    return page.evaluate_handle("""()=>{
        const $=id=>document.getElementById(id), result={events:[],stops:0};
        $('stop').addEventListener('click',()=>result.stops++);
        const update=()=>{
            const state=document.body.dataset.state, t=$('preview').srcObject?.getVideoTracks()[0];
            const entry={state,status:$('status').textContent,hint:$('hint').textContent};
            if(state==='recording' && t) {
                entry.kind=t.getSettings().displaySurface;
                entry.live=t.readyState;
                entry.audio=$('preview').srcObject.getAudioTracks().length;
                t.addEventListener('ended',e=>result.events.push([e.isTrusted,t.readyState]));
            }
            console.log('FlyPin-test-state '+JSON.stringify(entry));
        };
        new MutationObserver(update).observe(document.body,{attributes:true,attributeFilter:['data-state']});
        return result;
    }""")


def ended(ctx, tag, from_browser=False, control=None):
    checkpoint("create isolated source tab")
    source = ctx.new_page()
    fixture = output / "lesson.html"
    fixture.write_text(f"""<!doctype html><title>{tag}</title>
        <body style="margin:0;height:100vh;background:linear-gradient(#cf3030,#cf3030) top left/50% 50% no-repeat,linear-gradient(#168453,#168453) top right/50% 50% no-repeat,linear-gradient(#3333dc,#3333dc) bottom left/50% 50% no-repeat,#eacc32;color:white;font:32px Arial">FlyPin lesson test <span></span>
        <script>setInterval(()=>document.querySelector('span').textContent=performance.now().toFixed(),80)</script>""")
    checkpoint("navigate isolated source tab")
    source.goto(fixture.as_uri())
    checkpoint("verify isolated source title")
    if intel_stop and source.title()!=tag:
        raise RuntimeError("Unexpected lesson title")
    checkpoint("open local recorder tab")
    page = ctx.new_page()
    page.goto(recorder.as_uri())
    states=[]
    try:
        check(not page.locator("#mic").is_checked() and not page.locator("#audio").is_checked(),
              "No microphone or system audio requested")
        if intel_stop:
            pid=browser_pid(ctx)
            checkpoint("attach recorder state and ended observers")
            observed=observe_intel(page,states)
            checkpoint("wait up to 25s for actual recording")
            with page.expect_event("console",predicate=lambda m:m.text.startswith("FlyPin-test-state ") and
                    json.loads(m.text.split(" ",1)[1]).get("state") in ("recording","idle"),timeout=25000) as started:
                page.locator("#start").click()
            current=json.loads(started.value.text.split(" ",1)[1])
            check(current.get("kind")=="browser" and current.get("live")=="live" and current.get("audio")==0,
                  "Sharing only the fixture tab "+str(current))
            checkpoint("wait for video samples with no foreground switch")
            page.wait_for_timeout(1700)
            check(states[-1].get("state")=="recording","Live lesson video before native action")
            stop_from_chrome(ctx,tag,source,page,fixture,control,pid)
        else:
            page.locator("#start").click()
            page.locator('body[data-state="recording"]').wait_for()
            check(page.locator("#preview").evaluate(
                "v=>v.srcObject.getVideoTracks()[0].getSettings().displaySurface") == "browser",
                  "Sharing only the fixture tab")
        if control and not intel_stop:
            # Observe a genuine browser-ended event. No substituted media,
            # page Stop, stream manipulation or scripted event dispatch.
            checkpoint("attach ended observer")
            observed=page.locator("#preview").evaluate_handle("""v=>{
                const t=v.srcObject.getVideoTracks()[0], result={events:[],stops:0};
                if(t.readyState!=='live'||v.srcObject.getAudioTracks().length)throw Error('Unexpected tracks');
                t.addEventListener('ended',e=>result.events.push([e.isTrusted,t.readyState]));
                document.querySelector('#stop').addEventListener('click',()=>result.stops++);
                return result;
            }""")
        if not intel_stop:
            source.bring_to_front()
            source.wait_for_timeout(1700)
            if control:
                check(page.locator("#preview").evaluate("v=>v.srcObject.getVideoTracks()[0].readyState==='live'"),
                      "Live lesson video before native action")
                stop_from_chrome(ctx,tag,source,page,fixture,control)
            elif from_browser:
                stop_from_edge(source, tag)
            else:
                source.close()
            page.bring_to_front()
        else:
            checkpoint("return from automatically activated lesson")
            page.bring_to_front()
        checkpoint("complete recording")
        page.locator('body[data-state="done"]').wait_for()
        check(page.locator("#status").inner_text() == "录制完成"
              and page.locator("#controls").is_hidden() and page.locator("#save").is_visible(),
              "Browser Stop sharing finalizes the recording" if from_browser
              else "Closing the source tab finalizes the recording")
        if from_browser:
            check(not source.is_closed() and source.title() == tag,
                  "The lesson tab remains open after the browser stopped sharing")
        if control:
            proof=observed.json_value()
            observed.dispose()
            check(proof=={"events":[[True,"ended"]],"stops":0}, "Native ended event, recorder Stop unused "+str(proof))
        checkpoint("cancel replacement")
        original = page.locator("#save").get_attribute("href")
        confirmations = []

        def cancel(dialog):
            confirmations.append((dialog.type, dialog.message))
            dialog.dismiss()

        page.once("dialog", cancel)
        page.locator("#start").click()
        check(confirmations == [("confirm", "上一段还未下载。开始新录制会替换上一段，继续吗？")]
              and original.startswith("blob:") and page.locator("#save").get_attribute("href") == original
              and page.locator("#preview").get_attribute("src") == original,
              "Cancelling replacement preserves the undownloaded video")
        # A play() promise can stay pending when a browser defers playback.
        # Check the video clock with the same finite timeout as the other UI steps.
        checkpoint("replay recorder video")
        page.locator("#preview").evaluate("v=>{ v.play().catch(()=>{}); }")
        page.wait_for_function("()=>document.querySelector('#preview').currentTime > 0.18")
        rgb = page.locator("#preview").evaluate("""v=>{
          v.pause();
          const ctx=document.createElement('canvas').getContext('2d');
          ctx.drawImage(v,0,0,10,10);
          return [[2,2],[7,2],[2,7],[7,7]].map(([x,y])=>[...ctx.getImageData(x,y,1,1).data]);
        }""")
        # Colour conversion between RGB and WebM YUV varies by browser backend.
        # Compare the full spatial pattern, away from any chroma boundary.
        patches = [[207,48,48,255], [22,132,83,255], [51,51,220,255], [234,204,50,255]]
        check(len(rgb)==4 and all(max(abs(a-b) for a,b in zip(samples, patch)) <= 24
                                  for samples, patch in zip(rgb, patches)), "Lesson quadrants " + str(rgb))
        if control:
            check(True,"Requesting the original WebM download")
        checkpoint("click Download and await browser event")
        with page.expect_download() as saving:
            page.locator("#save").click()
        target = output / "lesson.webm"
        if control:
            check(saving.value.url==original, "Browser download event for original WebM")
        checkpoint("save browser download")
        saving.value.save_as(target)
        data = target.read_bytes()
        check(saving.value.suggested_filename.endswith(".webm") and data[:4].hex() == "1a45dfa3"
              and len(data) > 500, f"Downloaded WebM {len(data)} bytes {hashlib.sha256(data).hexdigest()}")
        if control:
            # Play the bytes saved by the browser in a fresh, offline player.
            # Leave the recorder's restrictive content policy unchanged.
            checkpoint("open independent playback tab")
            player=ctx.new_page()
            checkpoint("replay downloaded bytes")
            player.set_content("<video muted playsinline></video>")
            video=player.locator("video")
            video.evaluate("(v,data)=>{v.src='data:video/webm;base64,'+data;v.play().catch(()=>{});}",
                           base64.b64encode(data).decode("ascii"))
            player.wait_for_function("()=>document.querySelector('video').currentTime > 0.18")
            samples=video.evaluate("""v=>{
              v.pause();
              const c=document.createElement('canvas').getContext('2d');
              c.drawImage(v,0,0,10,10);
              return [[2,2],[7,2],[2,7],[7,7]].map(([x,y])=>[...c.getImageData(x,y,1,1).data]);
            }""")
            check(len(samples)==4 and all(max(abs(a-b) for a,b in zip(color,patch))<=24
                  for color,patch in zip(samples,patches)), "Downloaded WebM replay "+str(samples))
            check(not source.is_closed() and source.title()==tag and source.url==fixture.as_uri(),
                  "Same lesson still open after download and replay")
    finally:
        if intel_stop and sys.exc_info()[1] is not None:
            error=str(sys.exc_info()[1]).replace("%","%25").replace("\n"," ")[:300]
            status=json.dumps(states[-1:] or ["no status received"],ensure_ascii=False).replace("%","%25")
            print("::error title=Intel recorder::Last page state "+status[:310]+" "+error,flush=True)
        if not page.is_closed() and (not intel_stop or sys.exc_info()[1] is None):
            checkpoint("save recorder state")
            (output / "state.json").write_text(json.dumps(page.evaluate("""()=>({
                state:document.body.dataset.state,status:document.querySelector('#status').textContent,
                hint:document.querySelector('#hint').textContent})"""), ensure_ascii=False), encoding="utf8")


def run(work=None):
    require_isolation()
    control=native_control(work) if work else None
    reference = Path(__file__).resolve().parents[2] / "assets" / "recorder.html"
    check(recorder.read_bytes() == reference.read_bytes(), "Recorder " + hashlib.sha256(recorder.read_bytes()).hexdigest())
    tag = "FlyPinFixture-" + uuid.uuid4().hex
    with sync_playwright() as pw:
        backend = []
        if sys.platform.startswith("linux"):
            protocol = os.environ["XDG_SESSION_TYPE"]
            if protocol not in {"x11", "wayland"} or (protocol == "wayland" and os.getenv("DISPLAY")):
                raise RuntimeError("Expected one isolated Linux display")
            backend = ["--ozone-platform=" + protocol]
        headless = os.environ.get("FLYPIN_LESSON_HEADLESS") == "1"
        if headless and (sys.platform != "darwin" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"):
            raise RuntimeError("The headless fallback is limited to the hosted Mac job")
        if "stop-sharing" in cases:
            if sys.platform != "win32" or channel != "msedge" or cases != ["stop-sharing"]:
                raise ValueError("Only one isolated Edge tab capture is supported")
            backend += ["--force-renderer-accessibility", "--host-resolver-rules=MAP * ~NOTFOUND",
                        "--proxy-server=http://offline.invalid:1", "--disable-sync", "--disable-extensions"]
        options={}
        if control:
            backend += ["--force-renderer-accessibility", "--lang=en-US",
                        "--host-resolver-rules=MAP * ~NOTFOUND","--proxy-server=http://offline.invalid:1",
                        "--disable-sync","--disable-extensions"]
            options=dict(env=control[1],downloads_path=work/"downloads")
            if intel_stop and channel=="chromium":
                # Playwright suppresses infobars on Chrome for Testing.
                # Keep all other defaults, including the automation markers.
                options["ignore_default_args"]=["--disable-infobars"]
                # Only inspect native browser chrome. The helper never enters
                # a web area and does not need a renderer accessibility tree.
                backend.remove("--force-renderer-accessibility")
        check(True, "Launching " + channel + (" headless" if headless else " windowed"))
        checkpoint("launch headed browser")
        browser = pw.chromium.launch(channel=channel, headless=headless, timeout=20000, **options, args=backend + [
            "--auto-select-tab-capture-source-by-title=" + tag, "--disable-background-networking",
            "--window-position=0,0", "--window-size=1200,850", "--use-fake-device-for-media-stream"])
        check(True, channel + " " + browser.version)
        checkpoint("open local lesson and begin capture")
        ctx = browser.new_context(accept_downloads=True)
        ctx.set_default_timeout(25000 if intel_stop else 8000)
        ctx.route("**/*", lambda r: r.continue_() if r.request.url.startswith(("file:", "blob:")) else r.abort())
        errors = []
        ctx.on("weberror", lambda e: errors.append(str(e.error)))
        try:
            for case in cases:
                if case == "denied":
                    deny(ctx)
                elif case == "stop-sharing":
                    ended(ctx, tag, from_browser=True)
                elif case == "browser-stop" and control:
                    ended(ctx, tag, from_browser=True,control=control)
                elif case == "ended":
                    ended(ctx, tag)
                else:
                    raise ValueError(case)
            check(not errors, "No uncaught page errors " + repr(errors))
        finally:
            checkpoint("close context")
            ctx.close()
            checkpoint("close browser")
            browser.close()
    check(True, "PASS")


if __name__ == "__main__":
    recorder = Path(sys.argv[1]).resolve(strict=True)
    output = Path(sys.argv[2]).resolve()
    channel, *cases = sys.argv[3:]
    intel_stop=cases==["browser-stop"] and sys.platform=="darwin" and platform.machine()=="x86_64"
    if not cases or channel not in {"chrome", "msedge", "chromium"}:
        raise ValueError("Provide browser and pending cases")
    output.mkdir(parents=True)
    if os.getenv("FLYPIN_LESSON_HEADLESS") == "1" and sys.platform == "darwin":
        import faulthandler
        faulthandler.dump_traceback_later(75, exit=True)
    try:
        if cases==["browser-stop"]:
            import faulthandler
            require_isolation()
            faulthandler.dump_traceback_later(100,exit=True)
            with tempfile.TemporaryDirectory(prefix="lesson-ui-",dir=os.environ["RUNNER_TEMP"]) as temp:
                run(Path(temp).resolve())
            faulthandler.cancel_dump_traceback_later()
            if intel_stop:
                signal.alarm(0)
        else:
            run()
    except Exception as error:
        (output / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        print("::error title=Lesson lifecycle::" + str(error)[:420].replace("\n", " ").replace("%", "%25"))
        raise
    mode = "headless" if os.getenv("FLYPIN_LESSON_HEADLESS") == "1" else "windowed"
    print("::notice title=Lesson lifecycle::PASS " + output.parent.name + " " + mode + " " + " ".join(cases))

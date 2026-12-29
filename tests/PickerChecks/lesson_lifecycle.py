"""Exercise real tab capture in a disposable browser on an isolated display."""
import ctypes
import hashlib
import json
import os
from pathlib import Path
import sys
import traceback
import uuid

from playwright.sync_api import sync_playwright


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


def ended(ctx, tag):
    source = ctx.new_page()
    fixture = output / "lesson.html"
    fixture.write_text(f"""<!doctype html><title>{tag}</title>
        <body style="margin:0;height:100vh;background:linear-gradient(#cf3030,#cf3030) top left/50% 50% no-repeat,linear-gradient(#168453,#168453) top right/50% 50% no-repeat,linear-gradient(#3333dc,#3333dc) bottom left/50% 50% no-repeat,#eacc32;color:white;font:32px Arial">FlyPin lesson test <span></span>
        <script>setInterval(()=>document.querySelector('span').textContent=performance.now().toFixed(),80)</script>""")
    source.goto(fixture.as_uri())
    page = ctx.new_page()
    page.goto(recorder.as_uri())
    try:
        check(not page.locator("#mic").is_checked() and not page.locator("#audio").is_checked(),
              "No microphone or system audio requested")
        page.locator("#start").click()
        page.locator('body[data-state="recording"]').wait_for()
        check(page.locator("#preview").evaluate(
            "v=>v.srcObject.getVideoTracks()[0].getSettings().displaySurface") == "browser",
              "Sharing only the fixture tab")
        source.bring_to_front()
        source.wait_for_timeout(1700)
        source.close()
        page.bring_to_front()
        page.locator('body[data-state="done"]').wait_for()
        check(page.locator("#status").inner_text() == "录制完成"
              and page.locator("#controls").is_hidden() and page.locator("#save").is_visible(),
              "Closing the source tab finalizes the recording")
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
        with page.expect_download() as saving:
            page.locator("#save").click()
        target = output / "lesson.webm"
        saving.value.save_as(target)
        data = target.read_bytes()
        check(saving.value.suggested_filename.endswith(".webm") and data[:4].hex() == "1a45dfa3"
              and len(data) > 500, f"Downloaded WebM {len(data)} bytes {hashlib.sha256(data).hexdigest()}")
    finally:
        if not page.is_closed():
            (output / "state.json").write_text(json.dumps(page.evaluate("""()=>({
                state:document.body.dataset.state,status:document.querySelector('#status').textContent,
                hint:document.querySelector('#hint').textContent})"""), ensure_ascii=False), encoding="utf8")


def run():
    require_isolation()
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
        check(True, "Launching " + channel + (" headless" if headless else " windowed"))
        browser = pw.chromium.launch(channel=channel, headless=headless, timeout=20000, args=backend + [
            "--auto-select-tab-capture-source-by-title=" + tag, "--disable-background-networking",
            "--window-position=0,0", "--window-size=1200,850", "--use-fake-device-for-media-stream"])
        check(True, channel + " " + browser.version)
        ctx = browser.new_context(accept_downloads=True)
        ctx.set_default_timeout(8000)
        ctx.route("**/*", lambda r: r.continue_() if r.request.url.startswith(("file:", "blob:")) else r.abort())
        errors = []
        ctx.on("weberror", lambda e: errors.append(str(e.error)))
        try:
            for case in cases:
                if case == "denied":
                    deny(ctx)
                elif case == "ended":
                    ended(ctx, tag)
                else:
                    raise ValueError(case)
            check(not errors, "No uncaught page errors " + repr(errors))
        finally:
            ctx.close()
            browser.close()
    check(True, "PASS")


if __name__ == "__main__":
    recorder = Path(sys.argv[1]).resolve(strict=True)
    output = Path(sys.argv[2]).resolve()
    channel, *cases = sys.argv[3:]
    if not cases or channel not in {"chrome", "msedge", "chromium"}:
        raise ValueError("Provide browser and pending cases")
    output.mkdir(parents=True)
    if os.getenv("FLYPIN_LESSON_HEADLESS") == "1" and sys.platform == "darwin":
        import faulthandler
        faulthandler.dump_traceback_later(75, exit=True)
    try:
        run()
    except Exception as error:
        (output / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        print("::error title=Lesson lifecycle::" + str(error)[:420].replace("\n", " ").replace("%", "%25"))
        raise
    mode = "headless" if os.getenv("FLYPIN_LESSON_HEADLESS") == "1" else "windowed"
    print("::notice title=Lesson lifecycle::PASS " + output.parent.name + " " + mode + " " + " ".join(cases))

"""Run only Mac Chromium picker checks on a hosted graphical runner."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from playwright.sync_api import sync_playwright


PAGE = """<!doctype html>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
<title>FlyPin local snap</title>
<style>
html,body { height:100%; margin:0; background:#164cb8; overflow:hidden }
button { appearance:none; position:absolute; left:96px; bottom:130px;
         background:#ee3814; width:254px; height:92px; border:0; border-radius:0;
         color:white; font:20px sans-serif }
</style>
<button id="target">Select</button>"""


def main():
    if sys.platform != "darwin" or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted":
        raise RuntimeError("Requires a hosted macOS runner")
    dll, root, *routes = sys.argv[1:]
    if not routes or len(set(routes)) != len(routes) or set(routes) - {"button", "blank"}:
        raise ValueError("Choose button and/or blank")
    failed = False
    with tempfile.TemporaryDirectory() as folder, sync_playwright() as pw:
        page_path = Path(folder, "snap.html")
        page_path.write_text(PAGE, encoding="utf-8")
        browser = pw.chromium.launch(headless=False, args=[
            "--force-renderer-accessibility=complete", "--disable-background-networking",
            "--window-size=806,564", "--window-position=90,80", "--no-first-run"])
        try:
            context = browser.new_context(no_viewport=True, offline=True, service_workers="block")
            context.route("**/*", lambda r: r.continue_() if r.request.url == page_path.as_uri() else r.abort())
            page = context.new_page()
            page.goto(page_path.as_uri(), timeout=12000)
            page.evaluate("() => {window.clicks=0; addEventListener('mousedown',()=>window.clicks++)}")
            info = browser.new_browser_cdp_session().send("SystemInfo.getProcessInfo")
            pid, = [item["id"] for item in info["processInfo"] if item["type"] == "browser"]
            for route in routes:
                page.bring_to_front()
                page.wait_for_timeout(550)
                # A non-emulated native-sized viewport, with the DOM rectangle
                # expressed relative to the bottom of the browser window.
                bounds = page.evaluate("""() => {
                    const b=document.querySelector('button').getBoundingClientRect()
                    if (innerWidth<600 || innerHeight<300 || devicePixelRatio!==1 ||
                        document.elementFromPoint(b.x+18,b.y+18).id!=='target' ||
                        document.elementFromPoint(innerWidth-80,innerHeight-65).tagName!=='BODY')
                        throw Error('Unexpected browser geometry')
                    return [screenX,screenY,outerWidth,outerHeight,b.x,innerHeight-b.y,b.width,b.height]
                }""")
                print(f"::notice title=Chromium {browser.version}::{route} pid={pid} bounds={bounds}", flush=True)
                env = dict(os.environ, FLYPIN_CHECK_INCREMENT="mac-snap", FLYPIN_MAC_SNAP_ROUTE="browser-"+route,
                           FLYPIN_MAC_BROWSER=" ".join(map(str, [pid, *bounds])))
                result = subprocess.run(["dotnet", dll, str(Path(root, "browser-"+route))], env=env, timeout=48)
                if page.url != page_path.as_uri() or page.evaluate("window.clicks") != 0:
                    raise RuntimeError("Input reached the browser instead of the picker")
                failed |= result.returncode != 0
        finally:
            browser.close()
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())

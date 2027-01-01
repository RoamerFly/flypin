"""Download a locally built FlyPin ZIP through an isolated Edge instance.
Only the digest-pinned ZIP and a test link are served on loopback. Never
create, remove, or change Windows attachment metadata for the downloaded ZIP.
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import ctypes
import hashlib
import json
import os
import re
import shutil
import sys
import threading
import traceback
import uuid


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def isolated():
    require(sys.platform == "win32", "Windows only")
    user = ctypes.windll.user32
    user.GetThreadDesktop.restype = ctypes.c_void_p
    handle = user.GetThreadDesktop(ctypes.windll.kernel32.GetCurrentThreadId())
    name = ctypes.create_unicode_buffer(256)
    n = ctypes.c_ulong()
    require(user.GetUserObjectInformationW(ctypes.c_void_p(handle), 2, name, ctypes.sizeof(name), ctypes.byref(n))
            and re.fullmatch(r"FlyPin-Parity-[0-9a-f]{32}", name.value), "Use a non-input FlyPin test desktop")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def zone(path):
    marker = Path(str(path) + ":Zone.Identifier")
    return marker.read_text(encoding="utf-8-sig") if marker.exists() else ""


def run(label, report):
    from playwright.sync_api import sync_playwright

    isolated()
    require(re.fullmatch(r"w[0-9]{3}", label), "Expected an internal build")
    base = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101"
    index = base / ("win-" + label)
    root = Path((index / "path.txt").read_text(encoding="utf8").strip())
    require(root.resolve(strict=True) == Path(os.environ["TEMP"]).resolve() / ("FlyPin-restore101-win-" + label),
            "Unexpected package root")
    version = json.loads((index / "payload-delta.json").read_bytes())["version"]
    require(re.fullmatch(r"0\.0\.\d+", version), "This check is for local parity builds only")
    src = root / "packages" / f"FlyPin-Desktop-{version}-Windows-x64-portable.zip"
    require(src.resolve(strict=True) == src and digest(src) + "  " + src.name in
            (index / "SHA256SUMS.txt").read_text(encoding="utf-8-sig").splitlines(), "ZIP provenance")
    nonce = uuid.uuid4().hex
    directory = root / ("Edge-" + nonce)
    directory.mkdir()
    require(directory.resolve() == directory, "No redirected test path")
    (report / "scratch.txt").write_text(str(directory), encoding="utf8")
    route = "/" + nonce + "/"
    address = "flypin-download.test"
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_GET(self):
            if self.client_address[0] != "127.0.0.1" or self.headers.get("Host") != host:
                return self.send_error(403)
            if self.path not in (route, route + src.name):
                return self.send_error(404)
            requests.append(self.path)
            page = self.path == route
            document = f'<a href="{route}{src.name}" download>Download FlyPin</a>'.encode("ascii")
            self.send_response(200)
            self.send_header("Content-Type", "text/html" if page else "application/zip")
            self.send_header("Content-Length", str(len(document) if page else src.stat().st_size))
            self.send_header("Cache-Control", "no-store")
            if not page:
                self.send_header("Content-Disposition", f'attachment; filename="{src.name}"')
            self.end_headers()
            if page:
                self.wfile.write(document)
            else:
                with src.open("rb") as stream:
                    shutil.copyfileobj(stream, self.wfile, 1024 * 1024)

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        host = address + ":" + str(server.server_port)
        url = "http://" + host + route
        threading.Thread(target=server.serve_forever, daemon=True).start()
        try:
            with sync_playwright() as engine:
                browser = engine.chromium.launch(channel="msedge", headless=False,
                    downloads_path=directory, timeout=12000, args=[
                        "--no-proxy-server", "--disable-background-networking",
                        f"--host-resolver-rules=MAP {address} 127.0.0.1, MAP * ~NOTFOUND"])
                try:
                    profile = browser.new_context(accept_downloads=True)
                    profile.route("**/*", lambda r: r.continue_() if r.request.url.startswith(url) else r.abort())
                    page = profile.new_page()
                    page.goto(url, timeout=8000)
                    with page.expect_download(timeout=12000) as pending:
                        page.locator("a").click(timeout=5000)
                    down = pending.value
                    require(down.suggested_filename == src.name and down.url == url + src.name, "Wrong asset")
                    file = down.path()
                    require(file.resolve().parent == directory and file.is_file(), "Wrong browser download folder")
                    result = directory / src.name
                    require(not result.exists(), "Download collision")
                    # Same-directory rename preserves the original NTFS file and alternate streams.
                    file.rename(result)
                    marker = zone(result)
                    info = dict(edge=browser.version, url=down.url, sha256=digest(result),
                                bytes=result.stat().st_size, zone=marker, requests=requests)
                    (report / "download.json").write_text(json.dumps(info, indent=2), encoding="utf8")
                    require(info["sha256"] == digest(src) and requests == [route, route + src.name], "Unexpected ZIP")
                    # A private Edge session may omit the original URL from
                    # the stream. Verify it against the observed request instead.
                    require("ZoneId=3" in marker.splitlines() and
                            ("HostUrl=" + down.url in marker.splitlines() or "HostUrl=about:internet" in marker.splitlines()),
                            "Missing Internet zone or unexpected HostUrl")
                finally:
                    browser.close()
        finally:
            server.shutdown()
    require(zone(result) == marker, "Attachment metadata changed after closing Edge")
    return "Edge " + info["edge"] + " local HTTP download, ZoneId=3, download URL and attachment stream checked, original ZIP SHA256 " + info["sha256"]


if __name__ == "__main__":
    label, name = sys.argv[1:]
    require(re.fullmatch(r"increment-\d+[a-z0-9]*-edge-package", name), "Unexpected report name")
    report = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101" / name
    report.mkdir()
    try:
        (report / "checks.txt").write_text(run(label, report) + "\nPASS\n", encoding="utf8")
    except Exception:
        (report / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        raise

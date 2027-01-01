"""Download a local test build with a fresh Edge profile, without any public upload."""
import argparse
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import secrets
import shutil
import threading
from playwright.sync_api import sync_playwright


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def zone(path):
    try:
        lines = Path(str(path) + ":Zone.Identifier").read_bytes().splitlines()
    except FileNotFoundError:
        return "absent"
    return next((line.decode("ascii") for line in lines if line.startswith(b"ZoneId=")), "unknown")


def download(source, destination):
    if destination.exists() or source.suffix.lower() != ".zip":
        raise ValueError("Need a ZIP input and a new download directory")
    expected = sha(source)
    endpoint = "/" + secrets.token_hex(16)
    filename = "FlyPin-Windows-x64-portable.zip"

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            if self.path == endpoint:
                body = b'<a href="./' + endpoint[1:].encode() + b'/package">Download</a>'
                self.send_response(200)
                self.send_header("Content-Type", "text/html")
                self.send_header("Content-Length", str(len(body)))
                self.end_headers()
                self.wfile.write(body)
            elif self.path == endpoint + "/package":
                self.send_response(200)
                self.send_header("Content-Type", "application/zip")
                self.send_header("Content-Disposition", 'attachment; filename="' + filename + '"')
                self.send_header("Content-Length", str(source.stat().st_size))
                self.end_headers()
                with source.open("rb") as stream:
                    shutil.copyfileobj(stream, self.wfile)
            else:
                self.send_error(404)

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            with sync_playwright() as playwright:
                browser = playwright.chromium.launch(channel="msedge", headless=True)
                try:
                    page = browser.new_page(accept_downloads=True)
                    page.goto(f"http://127.0.0.1:{server.server_port}{endpoint}")
                    print("Edge", browser.version)
                    with page.expect_download(timeout=60000) as pending:
                        page.get_by_role("link", name="Download").click()
                    item = pending.value
                    if item.failure() or item.suggested_filename != filename:
                        raise RuntimeError(item.failure() or "Unexpected download name")
                    original = item.path()
                    if sha(original) != expected:
                        raise ValueError("Browser download bytes differ")
                    print("Browser temporary file zone:", zone(original))
                    destination.mkdir(parents=True)
                    saved = destination / filename
                    item.save_as(saved)
                    if sha(saved) != expected:
                        raise ValueError("Saved download bytes differ")
                    print("Saved file zone:", zone(saved))
                    print("PASS Edge loopback download", expected)
                finally:
                    browser.close()
        finally:
            server.shutdown()
            thread.join()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("zip", type=Path)
    parser.add_argument("destination", type=Path)
    options = parser.parse_args()
    download(options.zip.resolve(strict=True), options.destination.absolute())

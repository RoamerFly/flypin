"""Exercise the real PowerShell downloader against an isolated HTTP server."""
from collections import Counter
import hashlib
import os
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
import subprocess
import tempfile
import threading

calls = Counter()


class Fixture(BaseHTTPRequestHandler):
    def do_GET(self):
        calls[self.path] += 1
        if self.path == "/offline" or (self.path == "/retry" and calls[self.path] == 1):
            self.send_error(503)
        elif self.path == "/contents" and self.headers.get("Accept") != "application/vnd.github.raw+json":
            self.send_error(406)
        elif self.path == "/missing":
            self.send_error(404)
        else:
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b"valid" if self.path in ("/retry", "/contents") else b"corrupt")


def fetch(route, expected):
    result = subprocess.run([
        "pwsh", "-NoProfile", "-Command",
        "$ErrorActionPreference='Stop'; . ./scripts/Receive-BuildDependency.ps1; "
        f"Receive-BuildDependency http://127.0.0.1:{server.server_port}/{route} "
        "$env:FLYPIN_TEST_PATH " + hashlib.sha256(b"valid").hexdigest() +
        f" -GitHubContentsUri http://127.0.0.1:{server.server_port}/contents"
    ], cwd=Path(__file__).resolve().parents[1], timeout=30,
        env={**os.environ, "FLYPIN_TEST_PATH": str(target)}, capture_output=True)
    assert (result.returncode == 0) == expected, result.stderr
    assert not list(target.parent.glob("*.part"))


if __name__ == "__main__":

    with tempfile.TemporaryDirectory() as folder, HTTPServer(("127.0.0.1", 0), Fixture) as server:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        target = Path(folder) / "cached file"
        fetch("retry", True)
        fetch("retry", True)
        assert target.read_bytes() == b"valid"
        target.write_bytes(b"prior")
        fetch("corrupt", False)
        fetch("missing", False)
        assert target.read_bytes() == b"prior"
        assert calls == {"/retry": 2, "/missing": 1, "/corrupt": 1}, calls
        fetch("offline", True)
        assert calls["/offline"] == 2 and calls["/contents"] == 1
        assert target.read_bytes() == b"valid"
        server.shutdown()
        print("PASS transient retry, verified cache, bad digest, permanent failure and cleanup")

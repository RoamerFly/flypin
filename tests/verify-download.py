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
        if self.path == "/retry" and calls[self.path] == 1:
            self.send_error(503)
        elif self.path == "/missing":
            self.send_error(404)
        else:
            self.send_response(200)
            self.end_headers()
            self.wfile.write(b"valid" if self.path == "/retry" else b"corrupt")


def fetch(route, expected):
    result = subprocess.run([
        "pwsh", "-NoProfile", "-Command",
        "$ErrorActionPreference='Stop'; . ./scripts/Receive-BuildDependency.ps1; "
        f"Receive-BuildDependency http://127.0.0.1:{server.server_port}/{route} "
        "$env:FLYPIN_TEST_PATH " + hashlib.sha256(b"valid").hexdigest()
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
        server.shutdown()
        print("PASS transient retry, verified cache, bad digest, permanent failure and cleanup")

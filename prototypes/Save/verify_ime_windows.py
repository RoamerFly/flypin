"""Use an idle, unlocked Windows desktop with Microsoft Pinyin in Chinese mode."""
import base64
import ctypes
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import BytesIO
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time

from PIL import Image


def verify(exe):
    last = (ctypes.c_uint * 2)(8, 0)
    if (not ctypes.windll.user32.GetLastInputInfo(ctypes.byref(last)) or
            (ctypes.windll.kernel32.GetTickCount() - last[1]) % 2**32 < 5000):
        raise RuntimeError("Use an idle desktop")
    calls = []
    sample = Image.new("RGB", (72, 48), (240, 88, 13))

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            assert self.path == "/ime" and not self.headers.get("Authorization")
            request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            calls.append(request["messages"])
            if len(calls) == 1:
                time.sleep(3)
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            self.wfile.write(json.dumps({"choices": [{"message": {"content": f"reply{len(calls)}"}}]}).encode())

    with tempfile.TemporaryDirectory(prefix="FlyPinIme-") as tmp, ThreadingHTTPServer(("127.0.0.1", 0), Handler) as service:
        root = Path(tmp)
        image, output = root / "sample.png", root / "output"
        sample.save(image)
        threading.Thread(target=service.serve_forever, daemon=True).start()
        try:
            env = dict(os.environ, FLYPIN_TEST_PINYIN_PORT=str(service.server_port))
            run = subprocess.run([exe, "--win-ime-smoke", image, output], timeout=45, env=env)
            if (output / "failure.txt").exists():
                print((output / "failure.txt").read_text(encoding="utf-8"))
            run.check_returncode()
        finally:
            service.shutdown()
        assert len(calls) == 2 and len(calls[0]) == 1
        text, picture = calls[0][0]["content"]
        assert text["text"].replace("\r\n", "\n") == "你好\n中国"
        assert calls[1] == calls[0] + [{"role": "assistant", "content": "reply1"}, {"role": "user", "content": "你好"}]
        uri = picture["image_url"]["url"]
        with Image.open(BytesIO(base64.b64decode(uri.split(",", 1)[1], validate=True))) as sent, \
                Image.open(output / "你好中国.png") as saved:
            for result in (sent, saved):
                assert result.size == sample.size and result.convert("RGB").tobytes() == sample.tobytes()
        print("PASS Pinyin, Escape, save name, newline, screenshot pixels, queued question and context")


if __name__ == "__main__":
    if os.name != "nt" or not __debug__:
        sys.exit("Use Windows Python with assertions enabled")
    verify(Path(sys.argv[1]).resolve(strict=True))

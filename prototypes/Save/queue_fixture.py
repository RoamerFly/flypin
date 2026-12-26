"""Check exactly-once history commits in a native editor using a loopback service."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
import subprocess
import threading


def run_queue(command):
    requests = []

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            requests.append((self.path, self.headers.get("Authorization"), body))
            n = len(requests)
            if n == 2:
                self.send_error(503)
                return
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.end_headers()
            content = {1: "答一", 3: "答三", 4: "答四"}.get(n, "多余回答")
            self.wfile.write(json.dumps({"choices": [{"message": {"content": content}}]}).encode())

    with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            env = dict(os.environ, FLYPIN_TEST_QUEUE_PORT=str(server.server_port))
            subprocess.run(command, env=env, check=True, timeout=68)
        finally:
            server.shutdown()
            thread.join()

    assert len(requests) == 4
    assert all(path == "/questions" and token is None and body["model"] == "fixture"
               for path, token, body in requests)
    first, failed, retry, last = [body["messages"] for _, _, body in requests]
    assert len(first) == 1 and first[0]["content"][0]["text"] == "问一"
    assert len(first[0]["content"]) == 3
    assert len(failed) == 3 and failed[:-1] == first + [{"role":"assistant","content":"答一"}]
    assert failed[-1]["content"][0]["text"] == "问二" and len(failed[-1]["content"]) == 2
    assert retry == failed
    assert last == retry + [{"role":"assistant","content":"答三"}, {"role":"user","content":"问三"}]
    print("PASS native FIFO, 503, exact retry, 3 committed turns, unsent draft")

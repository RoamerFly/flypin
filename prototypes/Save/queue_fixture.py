"""Check exactly-once history commits in a native editor using a loopback service."""
import json
import os
import subprocess
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


def run_queue(command):
    requests = []
    interrupted = []
    long_requests = []
    answers = []
    pages = []
    turns = 256 if os.getenv("FLYPIN_TEST_SOAK") == "1" else 14
    release = threading.Event()
    def event(content):
        delta = {"choices":[{"delta":{"content":content}}]}
        return ("data: "+json.dumps(delta,ensure_ascii=False)+"\n\n").encode()
    line = event("中文🙂")*32 + event("\n")

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def do_POST(self):
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            if self.path == "/interrupted":
                interrupted.append(body["messages"])
                attempt = len(interrupted)
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                if attempt == 3:
                    self.send_header("Content-Length", "8192")
                self.end_headers()
                if attempt <= 3:
                    self.wfile.write(event("临时回复"))
                    self.wfile.flush()
                    time.sleep(0.5)
                    if attempt == 1:
                        self.wfile.write(b'data: {"choices":[{"finish_reason":""}]}\n\n')
                    elif attempt == 2:
                        self.wfile.write(b'data: {"choices":[')
                    return
                self.wfile.write(event("分析完成" if attempt == 4 else "解释完成"))
                if attempt == 4:
                    self.wfile.write(b'data: {"choices":[{"finish_reason":"stop"}]}\n\n')
                else:
                    self.wfile.write(b"data: [DONE]\n\n")
                return
            if self.path == "/pages":
                pages.append(body["messages"])
                self.send_response(200)
                self.send_header("Content-Type","text/event-stream")
                self.end_headers()
                self.wfile.write(line*32 + event(f"末尾{len(pages)}") + b"data: [DONE]\n\n")
                return
            if self.path == "/answer":
                answers.append(body["messages"])
                turn = len(answers)
                self.send_response(200)
                self.send_header("Content-Type","text/event-stream")
                self.end_headers()
                if turn == 1:
                    self.wfile.write(line*64 + event("暂停点"))
                    self.wfile.flush()
                    release.wait(12)
                    return
                release.set()
                if turn == 2:
                    self.wfile.write(line*512 + event("末尾"))
                else:
                    self.wfile.write(event("后续回答"))
                self.wfile.write(b"data: [DONE]\n\n")
                return
            if self.path == "/long":
                long_requests.append(body["messages"])
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                reply = f"reply{len(long_requests)}"
                self.wfile.write(json.dumps({"choices": [{"message": {"content": reply}}]}).encode())
                return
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
            subprocess.run(command, env=env, check=True, timeout=300 if turns > 14 else 68)
        finally:
            release.set()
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

    assert len(interrupted) == 5 and interrupted[:4] == [interrupted[0]] * 4
    assert len(interrupted[0]) == 1 and len(interrupted[0][0]["content"]) == 2
    assert interrupted[4] == interrupted[0] + [
        {"role": "assistant", "content": "分析完成"}, {"role": "user", "content": "再解释"}
    ]
    print("PASS interrupted SSE empty finish reason, partial JSON, short body, exact image retry and queued follow-up")

    assert len(long_requests) == 64
    history = []
    for index, messages in enumerate(long_requests, 1):
        assert messages[:-1] == history[-24:], index
        question = messages[-1]
        assert question["role"] == "user" and len(question["content"]) == 2
        assert question["content"][0]["text"] == f"长队列{index}"
        assert question["content"][1]["image_url"]["url"].startswith("data:image/png;base64,")
        history.extend([question, {"role": "assistant", "content": f"reply{index}"}])
    print("PASS 64 queued images, rolling 12-turn context, overflow draft and transcript")


    assert len(answers)==3 and answers[0]==answers[1]==[{"role":"user","content":"长文"}]
    expected = ("中文🙂"*32+"\n")*512+"末尾"
    assert answers[2]==answers[1]+[{"role":"assistant","content":expected},{"role":"user","content":"下一问"}]
    print("PASS 16897 SSE deltas, stop, retry, full Unicode follow-up context and independent draft")

    assert len(pages)==turns
    prior = []
    for index, messages in enumerate(pages,1):
        prompt = {"role":"user","content":f"问题{index}"}
        assert messages==prior[-24:]+[prompt],index
        prior.extend([prompt,{"role":"assistant","content":("中文🙂"*32+"\n")*32+f"末尾{index}"}])
    print(f"PASS {turns} long Unicode replies, exact rolling 12-turn context")

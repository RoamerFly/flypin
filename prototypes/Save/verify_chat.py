"""Exercise the regular question window, IBus and a private loopback model."""
import base64
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import BytesIO
import json
from pathlib import Path
import subprocess as sp
import threading
import time

from PIL import Image
from ime_x11 import keys, launch
import office_x11 as ui

requests = []
release = threading.Event()


class Model(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        requests.append((self.path, self.headers.get("Authorization"), body))
        n = len(requests)
        print("request",n,"turns",len(body["messages"]))
        if n == 2:
            self.send_error(401, "fixture-denied")
            return
        self.send_response(200)
        self.send_header("Content-Type","application/json" if n==5 else "text/event-stream")
        self.end_headers()
        if n == 5:
            self.wfile.write(json.dumps({"choices":[{"message":{"content":"最终回答"}}]}).encode())
            return
        def event(text):
            data = {"choices":[{"delta":{"content":text}}]}
            self.wfile.write(("data: "+json.dumps(data,ensure_ascii=False)+"\r\n\r\n").encode())
            self.wfile.flush()
        event("第一段")
        if n==1:
            return
        if n==3:
            release.wait(18)
            return
        event("与第二段")
        self.wfile.write(b"data: [DONE]\n\n")


def focus(title):
    handle,w,h,x,y = ui.window(title)
    ui.x.XSetInputFocus(ui.d,handle,2,0)
    ui.flush(.6)
    return w,h,x,y


def paste(value):
    sp.run(["xclip","-selection","clipboard","-i"],input=value.encode(),check=True)
    keys("ctrl+a","ctrl+v")


def selected():
    keys("ctrl+a","ctrl+c")
    return sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode().replace("\r","")


def wait_request(n):
    for _ in range(60):
        if len(requests)>=n:
            break
        time.sleep(.1)
    assert len(requests)==n, (n,len(requests))
    ui.flush(.5)


home = launch()
source = Image.new("RGB",(72,48),(250,126,32))
source.save(home/"sample.png")
root = ui.x.XDefaultRootWindow(ui.d)
ui.x.XSetWindowBackground(ui.d,root,0x205030)
ui.x.XClearWindow(ui.d,root)
ui.flush()
with ThreadingHTTPServer(("127.0.0.1",0),Model) as server, sp.Popen(["./FlyPin.Save",home/"sample.png"]) as app:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        focus("保存图片")
        keys("ctrl+shift+q")
        w,h,x,y = focus("截图问答")

        def draft():
            ui.click(x+145,y+h-108)

        def send():
            ui.click(x+w-61,y+h-39)

        draft()
        keys(*"nihao","space","Return",*"shijie","space")
        assert selected()=="你好\n世界"
        keys("ctrl+l")
        focus("问答模型连接")
        keys("Escape")
        focus("截图问答")
        draft()
        assert selected()=="你好\n世界"
        print("PASS multiline IME and connection cancel")
        keys("F1")
        focus("选择截图区域")
        keys("Escape")
        focus("截图问答")
        draft()
        assert selected()=="你好\n世界"
        keys("F1")
        focus("选择截图区域")
        ui.move(45,52)
        ui.button(1,1)
        ui.move(205,152)
        ui.button(1,0)
        ui.flush(.7)
        focus("截图问答")
        draft()
        assert selected()=="你好\n世界"
        print("PASS F1 cancel and second attachment")
        keys("ctrl+l")
        dw,dh,dx,dy = focus("问答模型连接")
        ui.click(dx+100,dy+62)
        paste(f"http://127.0.0.1:{server.server_port}/v1/chat/completions")
        keys("Tab")
        paste("fixture-vision")
        keys("Tab")
        paste("test-only-token")
        ui.click(dx+32,dy+192)
        ui.click(dx+48,dy+dh-40)
        focus("截图问答")
        assert not requests
        assert Path("env/data/question-model.txt").read_text()=="fixture-vision"
        for n in range(1,5):
            draft()
            assert selected()=="你好\n世界"
            send()
            wait_request(n)
            if n==3:
                ui.click(x+85,y+125)
                assert "第一段" in selected()
                send()
                release.set()
                ui.flush(.6)
        assert all(r==requests[0] for r in requests)
        path,auth,data = requests[0]
        assert path=="/v1/chat/completions" and auth=="Bearer test-only-token"
        assert data["model"]=="fixture-vision" and data["stream"] is True
        turn, = data["messages"]
        question,first,second = turn["content"]
        assert question["text"].replace("\r","")=="你好\n世界"
        for part,expected,color in [(first,(72,48),(250,126,32)),(second,(160,100),(32,80,48))]:
            with Image.open(BytesIO(base64.b64decode(part["image_url"]["url"].split(",")[1]))) as image:
                print("attachment",image.size,image.getpixel((5,5)))
                assert image.size==expected and image.convert("RGB").getpixel((5,5))==color
        print("PASS two ordered PNGs, truncation, HTTP rejection, cancellation, identical retries")
        draft()
        paste("再问一次")
        keys("ctrl+Return")
        wait_request(5)
        assert requests[-1][2]["messages"]==[turn,{"role":"assistant","content":"第一段与第二段"},
                                            {"role":"user","content":"再问一次"}]
        ui.click(x+85,y+125)
        text = selected()
        assert text.count("第一段")==1 and "最终回答" in text
        assert all(b"test-only-token" not in p.read_bytes() for p in Path("env/data").rglob("*") if p.is_file())
        print("PASS stream and JSON follow-up, clean history, session-only credential")
        app.terminate()
        app.wait(timeout=6)
        with sp.Popen(["./FlyPin.Save",home/"sample.png"]) as reopened:
            try:
                focus("保存图片")
                keys("ctrl+shift+q")
                focus("截图问答")
                keys("ctrl+l")
                dw,dh,dx,dy = focus("问答模型连接")
                ui.click(dx+100,dy+62)
                keys("Tab")
                assert selected()=="fixture-vision"
                keys("Escape")
                assert len(requests)==5
                print("PASS remembered model after process restart, no automatic send")
            finally:
                reopened.terminate()
    finally:
        release.set()
        app.terminate()
        server.shutdown()
        sp.run(["ibus","exit"],timeout=5)

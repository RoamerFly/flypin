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
timed_out = threading.Event()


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
        if n==7:
            self.connection.settimeout(108)
            try:
                if not self.connection.recv(1):
                    timed_out.set()
            except ConnectionResetError:
                timed_out.set()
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


home = launch(timeout=260)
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
        strips = []
        vertical = Image.new("RGB",(45,4317))
        for row in range(vertical.height):
            vertical.paste((row%251,row//251,137),(0,row,vertical.width,row+1))
        for strip in (vertical,vertical.transpose(Image.Transpose.TRANSPOSE)):
            strips.append(strip)
            buffer = BytesIO()
            strip.save(buffer,format="PNG")
            sp.run(["xclip","-selection","clipboard","-t","image/png","-i"],input=buffer.getvalue(),check=True)
            ui.flush(.2)
            ui.click(x+268,y+h-39)
            ui.flush(.6)
        draft()
        paste("长图顺序")
        send()
        wait_request(6)
        parts = requests[-1][2]["messages"][-1]["content"]
        print("parts",[p["type"] for p in parts])
        assert len(parts)==9 and parts[0]["text"]=="长图顺序"
        for i,original in enumerate(strips):
            offset = 1+4*i
            assert ("从上到下" if i==0 else "从左到右") in parts[offset]["text"]
            for index,part in enumerate(parts[offset+1:offset+4]):
                with Image.open(BytesIO(base64.b64decode(part["image_url"]["url"].split(",")[1]))) as tile:
                    start = 1952*index
                    end = min(start+2048,4317)
                    area = (0,start,45,end) if i==0 else (start,0,end,45)
                    reference = original.crop(area)
                    assert tile.size==reference.size and tile.convert("RGB").tobytes()==reference.tobytes()
        print("PASS clipboard vertical and horizontal PNG, six exact tiles with 96px overlaps")
        draft()
        paste("超时后重试")
        started = time.monotonic()
        send()
        wait_request(7)
        assert timed_out.wait(105), "client kept a stalled stream open"
        elapsed = time.monotonic()-started
        assert 88<=elapsed<=103, elapsed
        ui.flush(.7)
        draft()
        assert selected()=="超时后重试"
        send()
        wait_request(8)
        assert requests[-1]==requests[-2]
        assert len(requests[-1][2]["messages"])==7
        ui.click(x+85,y+125)
        text = selected()
        assert text.count("超时后重试")==1 and text.count("第一段与第二段")==3
        print("PASS stalled stream timeout and clean retry",round(elapsed,2),"seconds")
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
                assert len(requests)==8
                print("PASS remembered model after process restart, no automatic send")
            finally:
                reopened.terminate()
    finally:
        release.set()
        app.terminate()
        server.shutdown()
        sp.run(["ibus","exit"],timeout=5)

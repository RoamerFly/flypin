"""Drive the regular paged chat using a private X server and loopback endpoint."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import subprocess as sp
import threading
from PIL import Image
from ime_x11 import focus, keys, paste, selected
import office_x11 as ui

reply = "".join(f"第{i}行  这是一个长回答，检查中英文、emoji🙂 和换行。\n" for i in range(650))
requests = []

class Model(BaseHTTPRequestHandler):
    def log_message(self,*args):
        pass

    def do_POST(self):
        requests.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
        self.send_response(200)
        self.send_header("Content-Type","application/json")
        self.end_headers()
        self.wfile.write(json.dumps({"choices":[{"message":{"content":reply}}]}).encode())

home = ui.launch()
Image.new("RGB",(72,48),"teal").save(home/"sample.png")
with ThreadingHTTPServer(("127.0.0.1",0),Model) as server, sp.Popen(["./FlyPin.Save",home/"sample.png"]) as app:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        focus("保存图片")
        keys("ctrl+shift+q")
        w,h,x,y = focus("截图问答")
        keys("ctrl+l")
        dw,dh,dx,dy = focus("问答模型连接")
        ui.click(dx+100,dy+62)
        paste(f"http://127.0.0.1:{server.server_port}/v1/chat/completions")
        keys("Tab")
        paste("fixture")
        ui.click(dx+48,dy+dh-40)
        focus("截图问答")
        ui.click(x+145,y+h-108)
        paste("测试长文")
        keys("ctrl+Return")
        ui.flush(1)
        assert len(requests)==1
        ui.click(x+145,y+h-108)
        paste("保留草稿")
        def button(left):
            ui.click(x+left,y+h-243)
            ui.flush(.35)

        def page():
            ui.click(x+72,y+128)
            return selected()

        last = page()
        assert "第649行" in last and "第0行" not in last
        button(52)
        middle = page()
        button(52)
        first = page()
        assert first.startswith("我  ·  1 张图\n测试长文\n\n回答\n")
        complete = first + middle + last
        assert complete == "我  ·  1 张图\n测试长文\n\n回答\n"+reply+"\n\n", len(complete)
        button(162)
        assert page()==middle
        button(w-61)
        copied = sp.check_output(["xclip","-selection","clipboard","-o"],timeout=4).decode().replace("\r","")
        assert copied==complete
        button(w-148)
        assert page()==last
        ui.click(x+145,y+h-108)
        assert selected()=="保留草稿" and len(requests)==1
        print("PASS three pages via mouse, clipboard round trip, Unicode, latest and draft")
    finally:
        app.terminate()
        server.shutdown()

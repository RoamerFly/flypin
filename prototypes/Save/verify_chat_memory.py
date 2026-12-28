"""Private desktop soak test with incompressible screenshots and a slow first reply."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import random
import subprocess as sp
import threading
import time

from PIL import Image
from ime_x11 import focus, keys, launch, paste, selected
import office_x11 as ui

home = launch()
sample = home/"noise.png"
Image.frombytes("RGB",(1024,1024),random.Random(830).randbytes(3*1024*1024)).save(sample)
events = []
release = threading.Event()


class Service(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        size = int(self.headers["Content-Length"])
        messages = json.loads(self.rfile.read(size))["messages"]
        lengths = [len(m["content"][1]["image_url"]["url"]) for m in messages if m["role"]=="user"]
        events.append((size,lengths))
        print("request",len(events),size,lengths)
        if len(events)==1:
            assert release.wait(50)
        self.send_response(200)
        self.send_header("Content-Type","application/json")
        self.end_headers()
        self.wfile.write(b'{"choices":[{"message":{"content":"reply"}}]}')


def wait_for(n):
    end = time.monotonic()+22
    while len(events)<n and time.monotonic()<end:
        ui.flush(.1)
    ui.flush(.9)
    assert len(events)==n, events


with ThreadingHTTPServer(("127.0.0.1",0),Service) as server, sp.Popen(["./FlyPin.Save",sample]) as app:
    threading.Thread(target=server.serve_forever,daemon=True).start()
    try:
        focus("保存图片")
        keys("ctrl+shift+q")
        w,h,x,y = focus("截图问答")
        keys("ctrl+l")
        cw,ch,cx,cy = focus("问答模型连接")
        ui.click(cx+90,cy+62)
        paste(f"http://127.0.0.1:{server.server_port}/questions")
        keys("Tab")
        paste("stress")
        ui.click(cx+48,cy+ch-40)
        focus("截图问答")

        def memory(stage):
            status = Path(f"/proc/{app.pid}/status").read_text()
            print(stage, *(line for line in status.splitlines() if line.startswith(("VmRSS:","VmHWM:"))))

        def send():
            ui.click(x+w-60,y+h-38)

        def add():
            ui.click(x+52,y+h-38)
            ui.flush(.55)

        memory("before")
        send()
        wait_for(1)
        per_image = events[0][1][0]
        assert 4_000_000 < per_image < 4_500_000
        for _ in range(7):
            add()
            ui.click(x+w-145,y+h-38)
            ui.flush(.25)
        memory("full")
        ui.click(x+105,y+h-110)
        paste("未发草稿")
        release.set()
        wait_for(7)
        ui.click(x+105,y+h-110)
        assert selected()=="未发草稿"
        memory("drained")
        add()
        send()
        wait_for(8)
        memory("reused")
        # Keep going beyond the first garbage collections. Capture high-water and resident
        # values independently; the allocator can keep freed segments for later requests.
        for i in range(9,25):
            add()
            send()
            wait_for(i)
            if i%4==0:
                memory(f"turn-{i}")
        for i,(_,lengths) in enumerate(events,1):
            assert lengths == [per_image]*min(3,i),events
        print("PASS 32M admission, unsent draft, 16M rolling context, capacity reuse")
    finally:
        release.set()
        app.terminate()
        server.shutdown()
        sp.run(["ibus","exit"],timeout=5)

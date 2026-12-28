"""Exercise queued turns and changes of destination with two private endpoints."""
import json
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import subprocess as sp
import threading
import time

from PIL import Image
from ime_x11 import focus, keys, launch, paste, selected
import office_x11 as ui


class Endpoint(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        srv = self.server
        srv.events.append((self.headers.get("Authorization"), body))
        index = len(srv.events)
        print("received",srv.name,index,body["model"],len(body["messages"]))
        if (srv.name,index) in (("old",1),("new",3)):
            assert srv.release.wait(55)
        if srv.name=="old" and index==2:
            self.send_error(503)
            return
        try:
            self.send_response(200)
            self.send_header("Content-Type","application/json")
            self.end_headers()
            data = {"choices":[{"message":{"content":srv.name+str(index)}}]}
            self.wfile.write(json.dumps(data).encode())
        except (BrokenPipeError,ConnectionResetError):
            pass


def server(name):
    srv = ThreadingHTTPServer(("127.0.0.1",0),Endpoint)
    srv.name = name
    srv.events = []
    srv.release = threading.Event()
    threading.Thread(target=srv.serve_forever,daemon=True).start()
    return srv


def wait(srv,count):
    for _ in range(60):
        if len(srv.events)>=count:
            break
        time.sleep(.1)
    ui.flush(.6)
    assert len(srv.events)==count,(srv.name,count,len(srv.events))


def connect(srv):
    keys("ctrl+l")
    w,h,x,y = focus("问答模型连接")
    ui.click(x+90,y+62)
    paste(f"http://127.0.0.1:{srv.server_port}/v1/chat/completions")
    keys("Tab")
    paste(srv.name)
    if srv.name=="old":
        keys("Tab")
        paste("fixture-only")
    ui.click(x+48,y+h-40)


home = launch()
sample = home/"cover.png"
Image.new("RGB",(86,42),"orange").save(sample)
with server("old") as old, server("new") as new, sp.Popen(["./FlyPin.Save",sample]) as app:
    try:
        focus("保存图片")
        keys("ctrl+shift+q")
        w,h,x,y = focus("截图问答")

        def draft(value=None):
            ui.click(x+105,y+h-110)
            if value is not None:
                paste(value)

        def send():
            ui.click(x+w-60,y+h-38)

        connect(old)
        focus("截图问答")
        draft()
        keys(*"nihao","space")
        keys(*"ce","Escape")
        keys("Return",*"shijie","space")
        assert selected()=="你好\n世界" and not old.events
        send()
        wait(old,1)
        keys("F1")
        focus("选择截图区域")
        ui.move(65,50)
        ui.button(1,1)
        ui.move(183,111)
        ui.button(1,0)
        ui.flush(.6)
        focus("截图问答")
        draft()
        keys(*"shijie","space")
        keys(*"ce","Escape")
        assert selected()=="世界" and len(old.events)==1
        keys("ctrl+Return")
        draft("第三问")
        ui.click(x+w-145,y+h-38)
        draft("未提交的草稿")
        assert len(old.events)==1
        old.release.set()
        wait(old,2)
        assert all(key=="Bearer fixture-only" for key,_ in old.events)
        first,second = [event["messages"] for _,event in old.events]
        assert len(first)==1 and second[:-1]==first+[{"role":"assistant","content":"old1"}]
        assert first[0]["content"][0]["text"]=="你好\n世界"
        retry = second[-1]
        assert retry["content"][0]["text"]=="世界" and len(retry["content"])==2
        assert first[0]["content"][1]!=retry["content"][1]
        draft()
        assert selected()=="未提交的草稿"
        print("PASS libpinyin in multiline draft and after F1, candidate cancelled, exact payload")
        print("PASS F1 while receiving, ordered images, 503 paused the queue, separate draft")
        connect(new)
        dw,dh,dx,dy = focus("切换模型")
        keys("Escape")
        cw,ch,cx,cy = focus("问答模型连接")
        assert not new.events and len(old.events)==2
        ui.click(cx+48,cy+ch-40)
        dw,dh,dx,dy = focus("切换模型")
        ui.click(dx+113,dy+dh-37)
        focus("截图问答")
        draft()
        assert selected()=="未提交的草稿" and not new.events
        send()
        wait(new,2)
        assert len(old.events)==2
        assert all(key is None and data["model"]=="new" for key,data in new.events)
        assert new.events[0][1]["messages"]==[retry]
        assert new.events[1][1]["messages"]==[retry,{"role":"assistant","content":"new1"},
                                               {"role":"user","content":"第三问"}]
        draft()
        assert selected()=="未提交的草稿"
        print("PASS switch cancel, explicit resume, no prior token or completed history, FIFO")
        send()
        wait(new,3)
        draft("停止后保留")
        keys("ctrl+Return")
        send()
        ui.flush(.7)
        new.release.set()
        ui.click(x+220,y+37)
        dw,dh,dx,dy = focus("移除首条")
        ui.click(dx+113,dy+dh-37)
        focus("截图问答")
        assert len(new.events)==3
        send()
        wait(new,4)
        assert new.events[3][1]["messages"]==new.events[2][1]["messages"][:-1]+[
            {"role":"user","content":"停止后保留"}]
        print("PASS stop during queue, discard only head, no stale reply or duplicate")
    finally:
        old.release.set()
        new.release.set()
        app.terminate()
        old.shutdown()
        new.shutdown()
        sp.run(["ibus","exit"],timeout=5)

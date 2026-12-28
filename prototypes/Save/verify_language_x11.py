"""Only synthetic data, Xvfb and an in-process HTTP loopback model."""
import io
import json
import os
import subprocess as sp
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from PIL import Image, ImageGrab
from file_card_x11 import key
import office_x11 as ui

home = ui.launch()
calls = []


class Model(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        system, user = body["messages"]
        assert body["model"] == "fixture"
        if isinstance(user["content"], list):
            assert len(user["content"]) == 2 and user["content"][1]["type"] == "image_url"
            assert "1000" in system["content"]
            answer = '[{"x":100,"y":100,"width":600,"height":350,"text":"Translated"}]'
            calls.append("image")
        else:
            assert user["content"] == "edited words"
            answer = "translation of edited text"
            calls.append("text")
        data = json.dumps({"choices": [{"message": {"content": answer}}]}).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)


def type_text(text):
    sp.run(["xdotool", "type", "--delay", "20", text], check=True)
    ui.flush(.2)


def proof(name):
    ui.flush(.7)
    if folder := os.getenv("FLYPIN_SETTINGS_PROOF"):
        ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).crop((x,y,x+w,y+h)).save(Path(folder)/(name+".png"))


server = HTTPServer(("127.0.0.1", 0), Model)
threading.Thread(target=server.serve_forever, daemon=True).start()
picture = home / "sample.png"
color = (35, 120, 114)
Image.new("RGB", (420, 240), color).save(picture)
original = picture.read_bytes()
app = sp.Popen(["./FlyPin.Save", str(picture)])
try:
    editor = ui.window("保存图片")[0]
    ui.flush(.85)
    key(editor, "ctrl+shift+t")
    ocr = ui.window("识别文字")[0]
    key(ocr, "ctrl+l")
    tool,w,h,x,y = ui.window("翻译与提取")
    assert not calls
    # Bare Xvfb has no window manager to activate the newly opened dialog.
    key(tool, "ctrl+a")
    ui.click(x+100, y+73)
    type_text(f"http://127.0.0.1:{server.server_port}/v1/chat/completions")
    key(tool, "Tab")
    type_text("fixture")
    key(tool, "ctrl+Return")
    proof("overlay")
    assert calls == ["image"], calls
    ui.click(x+188, y+h-33)
    png = sp.check_output(["xclip","-selection","clipboard","-o","-t","image/png"], timeout=5)
    overlay = Image.open(io.BytesIO(png)).convert("RGB")
    assert overlay.size == (420,240) and overlay.getpixel((0,0)) == color
    assert len(overlay.crop((42,24,294,108)).getcolors(100000)) > 1
    assert picture.read_bytes() == original
    print("PASS overlay request, clipboard pixels, dimensions and unchanged original")
    ui.click(x+165, y+35)
    sp.run(["xdotool","key","--delay","100","Home","Return"],check=True)
    ui.flush(.35)
    ui.click(x+98, y+211)
    type_text("edited words")
    key(tool, "ctrl+Return")
    proof("text")
    assert calls == ["image", "text"], calls
    ui.click(x+58, y+h-34)
    assert sp.check_output(["xclip","-selection","clipboard","-o"], timeout=5) == b"translation of edited text"
    print("PASS corrected text sent without image and translation copied")
finally:
    app.terminate()
    app.wait(timeout=8)
    server.shutdown()
    server.server_close()

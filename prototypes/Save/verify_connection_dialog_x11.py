"""Run on Xvfb with an invalid local model address and no outgoing requests."""
from pathlib import Path
import subprocess as sp
import office_x11 as ui
from file_card_x11 import key

ui.launch()
data = Path("env/data")
app = sp.Popen(["./FlyPin.Save"])


def type_text(window, value):
    key(window, "ctrl+a")
    sp.run(["xdotool", "type", "--delay", "40", value], check=True)
    ui.flush(.3)


def check_text(window, expected):
    key(window, "ctrl+a", "ctrl+c")
    text = sp.check_output(["xclip","-selection","clipboard","-o"],timeout=6).decode()
    assert text == expected, text


try:
    editor = ui.window("保存图片")[0]
    key(editor,"ctrl+shift+q")
    chat,w,h,x,y = ui.window("截图问答")
    ui.click(x+145,y+h-108)
    type_text(chat,"keep draft")
    key(chat,"ctrl+l")
    dialog = ui.window("问答模型连接")[0]
    type_text(dialog,"invalid address")
    key(dialog,"Return")
    assert ui.window("问答模型连接")[0] == dialog
    key(dialog,"F1")
    key(ui.window("选择截图区域")[0],"Escape")
    assert ui.window("问答模型连接")[0] == dialog
    check_text(dialog,"invalid address")
    print("PASS F1 cancel preserved invalid connection address and focus")
    sp.run(["./FlyPin.Save","--capture"],check=True,timeout=8)
    picker = ui.window("选择截图区域")[0]
    ui.move(20,20)
    ui.button(1,1)
    ui.move(120,95)
    ui.button(1,0)
    assert ui.window("问答模型连接 · 已复制截图")[0] == dialog
    check_text(dialog,"invalid address")
    key(dialog,"Escape")
    assert ui.window("截图问答")[0] == chat
    ui.click(x+145,y+h-108)
    check_text(chat,"keep draft")
    assert not list(data.rglob("*.flypin"))
    print("PASS forwarded diagnostic returned to settings, draft unchanged, no archive")
    key(chat,"F1")
    key(ui.window("选择截图区域")[0],"Escape")
    assert ui.window("截图问答")[0] == chat
    print("PASS F1 restored question capture after settings closed")
finally:
    app.terminate()
    app.wait(timeout=8)

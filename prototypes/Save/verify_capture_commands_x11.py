"""Cold and warm desktop commands. Only run inside office_x11's private display."""
import io
from pathlib import Path
import subprocess as sp
import office_x11 as ui
import file_card_x11 as cards

ui.launch(timeout=110)
history = Path("env/data/history")


def start(action):
    return sp.Popen(["./FlyPin.Save", action])


def forward(action):
    sp.run(["./FlyPin.Save", action],check=True,timeout=8)
    ui.flush(.4)


def finish(app):
    app.terminate()
    app.wait(timeout=8)


def clipboard():
    return sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)


def select():
    ui.window("选择截图区域")
    ui.flush(.5)
    ui.move(60,75)
    ui.button(1,1)
    ui.move(160,125)
    ui.button(1,0)
    ui.flush(.65)


win = ui.x.XCreateSimpleWindow(ui.d,ui.x.XDefaultRootWindow(ui.d),50,55,160,100,0,0,0xce2188)
ui.x.XMapWindow(ui.d,win)
ui.flush(.25)
app = start("--capture-custom")
try:
    modal = ui.window("自定义 / 延时截图")[0]
    ui.flush(.5)
    cards.key(modal,"Escape")
    ui.window("保存图片")
    assert not list(history.glob("*.flypin"))
    print("PASS cold custom, cancel without archiving")
finally:
    finish(app)

app = start("--capture-copy")
try:
    select()
    main = ui.window("保存图片")[0]
    original = clipboard()
    image = ui.Image.open(io.BytesIO(original)).convert("RGB")
    assert image.size == (100,50) and image.getcolors() == [(5000,(206,33,136))]
    files = list(history.glob("*.flypin"))
    assert len(files) == 1
    forward("--capture-copy")
    picker = ui.window("选择截图区域")[0]
    ui.flush(.3)
    cards.key(picker,"Escape")
    assert ui.window("保存图片")[0] == main
    assert clipboard() == original and list(history.glob("*.flypin")) == files
    print("PASS cold copy and warm cancel preserve clipboard and history")
    cards.key(main,"ctrl+shift+q")
    question = ui.window("截图问答")[0]
    ui.flush(.6)
    ui.x.XSetInputFocus(ui.d,question,2,0)
    ui.flush()
    forward("--capture")
    select()
    current,w,h,x,y = ui.window("截图问答")
    assert current == question
    ui.flush(.45)
    def thumbnails():
        strip = ui.grab_area(x+20,y+80,90,h-160)
        return sum(count for count,color in strip.getcolors(90*h) if color == (206,33,136))
    assert thumbnails() > 800
    print("PASS exact capture color visible in first question thumbnail")
    assert list(history.glob("*.flypin")) == files and clipboard() == original
    print("PASS ordinary capture routes to open question without archiving or replacing clipboard")
    ui.x.XSetInputFocus(ui.d,question,2,0)
    ui.flush()
    forward("--capture-custom")
    modal = ui.window("自定义 / 延时截图")[0]
    cards.key(modal,"Escape")
    ui.x.XSetInputFocus(ui.d,question,2,0)
    ui.flush()
    forward("--capture-copy")
    select()
    assert len(list(history.glob("*.flypin"))) == 2
    assert ui.window("截图问答")[0] == question
    print("PASS explicit custom and copy commands remain distinct while question is open")
finally:
    finish(app)

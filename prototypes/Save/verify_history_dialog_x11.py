"""Check history preference dialogs against the real application in a private Xvfb session."""
import io
from pathlib import Path
import subprocess as sp
import office_x11 as ui
from file_card_x11 import key

ui.launch(timeout=130)
data = Path("env/data")
legacy = data/"settings.xml"
legacy.write_text("<Preferences><HistoryLimit>72</HistoryLimit><RegionHistoryLimit>63</RegionHistoryLimit></Preferences>")
prior = legacy.read_bytes()
app = sp.Popen(["./FlyPin.Save"])
history = "FlyPin · 截图历史"

def check_value(dialog,value):
    key(dialog,"ctrl+a","ctrl+c")
    raw = sp.check_output(["xclip","-selection","clipboard","-t","UTF8_STRING","-o"],timeout=6)
    assert raw.decode().rstrip("\0") == value,(value,raw)


def verify(title,button,filename,old,new,regions=False):
    path = data/filename

    def show(value):
        ui.x.XSetInputFocus(ui.d,owner,2,0)
        ui.flush()
        ui.click(left+button,bottom-34)
        ui.window(title)
        ui.flush(.4)
        dialog,w,h,x,y = ui.window(title)
        ui.click(x+74,y+70)
        check_value(dialog,value)
        return dialog,w,h,x,y

    def closed(dialog):
        ui.flush(.45)
        state = sp.run(["xwininfo","-id",str(dialog)],capture_output=True)
        assert b"IsViewable" not in state.stdout, title
        assert ui.window(history)[0] == owner

    dialog,w,h,x,y = show(old)
    key(dialog,*new)
    key(dialog,"F1")
    key(ui.window("选择截图区域")[0],"Escape")
    assert ui.window(title)[0] == dialog
    check_value(dialog,new)
    # Keep the blinking input caret outside the reference area.
    ui.move(x+10,y+10)
    ui.flush(.4)
    expected = ui.grab_area(x,y+100,w,h-100)
    sp.run(["./FlyPin.Save","--capture"],check=True,timeout=7)
    ui.window("选择截图区域")
    ui.move(x+w,y+h)
    ui.button(1,1)
    ui.move(x,y+100)
    ui.button(1,0)
    assert ui.window(title+" · 已复制截图")[0] == dialog
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
    actual = ui.Image.open(io.BytesIO(png)).convert("RGB")
    assert expected.size == actual.size and expected.tobytes() == actual.tobytes()
    check_value(dialog,new)
    key(dialog,"Escape")
    closed(dialog)
    assert not path.exists()
    print("PASS",title,"F1 cancelled, forwarded exact pixels, draft retained, Esc discarded",actual.size)

    dialog = show(old)[0]
    tabs = ["Tab"] if regions else []
    key(dialog,*"100000",*tabs,"Tab","Tab","space")
    assert ui.window(title)[0] == dialog and not path.exists()
    key(dialog,"shift+Tab","space")
    closed(dialog)
    assert not path.exists()
    dialog = show(old)[0]
    key(dialog,*new,*tabs,"Tab","Tab","space")
    closed(dialog)
    assert path.read_text().strip() == new
    dialog = show(new)[0]
    key(dialog,"Escape")
    closed(dialog)
    assert legacy.read_bytes() == prior and not list(data.rglob("*.tmp"))
    print("PASS",title,"invalid input, cancel, save and reopen",old,"->",new)


try:
    editor = ui.window("保存图片")[0]
    ui.flush(.6)
    key(editor,"ctrl+h")
    ui.window(history)
    ui.flush(.8)
    owner,width,height,left,top = ui.window(history)
    bottom = top+height
    verify("截图历史 · 自动保存",480,"history-limit.txt","72","17")
    verify("截图历史 · 选区记忆",575,"region-limit.txt","63","23",regions=True)
    assert (data/"history-limit.txt").read_text().strip() == "17"
    assert not list(data.rglob("*.flypin"))
    key(owner,"Escape")
finally:
    app.terminate()
    app.wait(timeout=7)

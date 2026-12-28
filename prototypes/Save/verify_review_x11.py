"""Use a private Xvfb display and clipboard. Set FLYPIN_PAIR to the absolute standard archive path."""
import os,io
import subprocess as sp
from pathlib import Path
import office_x11 as ui

home = ui.launch(timeout=60)
folder=Path("env/data/history")
folder.mkdir()
fixture=Path(os.environ["FLYPIN_PAIR"]).read_bytes()
(folder/"case.flypin").write_bytes(fixture)
process=sp.Popen(["./FlyPin.Save"])
try:
    wid,*_=ui.window("保存图片")
    ui.x.XSetInputFocus(ui.d,wid,2,0)
    ui.flush(.6)
    sp.run(["xdotool","key","ctrl+h"],check=True)
    ui.window("FlyPin · 截图历史")
    ui.flush(.8)
    wid,w,h,x,y=ui.window("FlyPin · 截图历史")
    ui.click(x+395,y+430)
    # The initial X11 map can precede CenterOwner positioning.
    ui.window("FlyPin · 复拍对照")
    ui.flush(.8)
    wid,w,h,x,y=ui.window("FlyPin · 复拍对照")
    def drag(a,b,c,d):
        ui.move(x+a,y+b)
        ui.button(1,1)
        ui.move(x+c,y+d)
        ui.button(1,0)
        ui.flush(.5)

    def clipboard(mime):
        return sp.check_output(["xclip","-selection","clipboard","-t",mime,"-o"],timeout=5)

    def description():
        ui.click(x+228,y+586)
        ui.flush(.35)
        value=clipboard("UTF8_STRING").decode()
        print(value)
        assert "2048" in value
        return value

    assert "橙色" in description()
    drag(475,506,800,506)
    assert ui.grab_area(x+495,y+270,1,1).getpixel((0,0)) == (100,155,190)
    drag(800,506,100,506)
    assert ui.grab_area(x+495,y+270,1,1).getpixel((0,0))[0] > 220
    drag(540,320,455,240)
    assert "未检出" in description()
    ui.click(x+144,y+586)
    ui.flush(.6)
    sheet = ui.Image.open(io.BytesIO(clipboard("image/png"))).convert("RGB")
    assert sheet.width == 1316 and sheet.getpixel((1000,208)) == (255,0,51)
    ui.click(x+55,y+586)
    ui.flush(.6)
    assert "橙色" in description()
    assert (folder/"case.flypin").read_bytes()==fixture
    print("PASS X11 slider, reverse drag, text, comparison PNG and undo")
finally:
    process.terminate()
    process.wait(timeout=6)

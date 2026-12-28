"""Verify FlyPin against a frozen Calc sheet and a separate full-size X11 capture."""
import os
from pathlib import Path
import subprocess as sp
import time
import uuid
from PIL import Image, ImageChops
import office_x11 as ui

home = ui.launch()
import uno


def sheet_fixture(pipe):
    local = uno.getComponentContext()
    resolver = local.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", local)
    for _ in range(120):
        try:
            ctx = resolver.resolve(f"uno:pipe,name={pipe};urp;StarOffice.ComponentContext")
            break
        except Exception:
            time.sleep(.1)
    else:
        raise TimeoutError("No private Calc process")
    desktop = ctx.ServiceManager.createInstanceWithContext("com.sun.star.frame.Desktop",ctx)
    doc = desktop.loadComponentFromURL("private:factory/scalc","_blank",0,())
    sheet = doc.Sheets.getByIndex(0)
    cells = sheet.getCellRangeByName("A1:AN100")
    cells.setDataArray(tuple(tuple(f"{row:02}-{col:02}-{(row*83+col*17)%97:02}" for col in range(40))
                             for row in range(100)))
    cells.CharHeight = 11.0
    cells.CharFontName = "Liberation Sans"
    cells.Columns.Width = 2540
    cells.Rows.Height = 635
    if os.getenv("FLYPIN_CALC_LAYOUT")=="varied":
        # Hundredths of a millimetre. Make the frozen column wider than
        # one third of the selection and vary the remaining grid distances.
        cells.Columns.getByIndex(0).Width=6100
        for i,size in enumerate((1840,3490,2400,3870)):
            cells.Columns.getByIndex(i+1).Width=size
        for i,size in enumerate((475,805,635,740,750,465,535,615,805,555,555,735)):
            cells.Rows.getByIndex(i+1).Height=size
    for name,color in [("A1:A100",0xf2c659),("A1:AN1",0x33bdac),("A1",0xcf82a5)]:
        sheet.getCellRangeByName(name).CellBackColor = color
    ctl = doc.CurrentController
    ctl.ZoomValue = 100
    window,*_ = ui.window("libreoffice-calc")
    ui.x.XMoveResizeWindow(ui.d,window,0,0,1380,1510)
    ui.x.XSetInputFocus(ui.d,window,2,0)
    ui.move(1300,1400)
    ui.flush(.8)
    ctl.freezeAtPosition(1,1)
    ui.flush(.8)
    assert ctl.hasFrozenPanes() and ctl.getCount()==4
    return doc, window


def orient(image,horizontal):
    return image.transpose(Image.Transpose.TRANSPOSE) if horizontal else image


def test(doc, window):
    full = ui.grab_area(0,0,1340,1400)
    pixels = full.load()
    # The first cell is pink, the frozen row is teal and the frozen column is gold.
    y = next(j for j in range(full.height) if any(pixels[i,j]==(51,189,172) for i in range(250,400)))
    x = next(i for i in range(full.width) if any(pixels[i,j]==(242,198,89) for j in range(y+80,y+160)))
    left,top = x+6,y+5
    width,height = 656,436
    print("frozen sheet",left,top,doc.CurrentController.getByIndex(3).VisibleRange)
    assert left+1150<full.width and top+1000<full.height
    ref = full.crop((left,top,left+1150,top+1000))
    def view():
        return ui.grab_area(left,top,width,height)
    def check(axis,mode,steps):
        horizontal = axis=="columns"
        reference = orient(ref.crop((0,0,1150 if horizontal else width,height if horizontal else 1000)),horizontal)
        stride = reference.width*3
        def locate():
            sample = orient(view(),horizontal)
            # Start inside the moving body even with a wide frozen column.
            start = 270 if horizontal else 150
            block = sample.crop((0,start,sample.width,sample.height-8)).tobytes()
            raw = reference.tobytes()
            offset = raw.find(block)
            assert offset>=0 and offset%stride==0 and raw.rfind(block)==offset, (axis,mode,offset)
            delta = offset//stride-start
            print("view",axis,mode,delta)
            return delta
        ui.x.XSetInputFocus(ui.d,window,2,0)
        ui.flush(.5)
        offsets = [locate()]
        old = set(Path.cwd().glob("FlyPin_*.png"))
        with sp.Popen(["./FlyPin.Save"]) as app:
            try:
                editor,w,h,a,b = ui.window("保存图片")
                ui.x.XSetInputFocus(ui.d,editor,2,0)
                ui.flush(.6)
                ui.click(a+w-(407 if horizontal else 521), b+h-41)
                ui.window("选择截图区域")
                ui.flush(.5)
                ui.move(left+width,top+height)
                ui.button(1,1)
                ui.move(left,top)
                ui.button(1,0)
                _,bw,bh,bx,by = ui.window("FlyPin 滚动截图")
                if mode=="trim":
                    ui.click(bx+274,by+bh//2)
                ui.x.XSetInputFocus(ui.d,window,2,0)
                ui.move(left+width//2,top+height//2)
                ui.flush(.6)
                pane = doc.CurrentController.getByIndex(3)
                for step in steps:
                    old_range = pane.VisibleRange
                    if horizontal:
                        # The gen backend exposes horizontal scrollbar arrows.
                        ui.click(1310 if step+1>old_range.StartColumn else 7,1457)
                    else:
                        wheel = 5 if step+1>old_range.StartRow else 4
                        ui.button(wheel,1)
                        ui.button(wheel,0)
                    ui.flush(.8)
                    current = pane.VisibleRange
                    assert (current.StartColumn,current.StartRow)==(
                        (1+step,1) if horizontal else (1,1+step)), (step,current)
                    offsets.append(locate())
                    assert offsets[-1]!=offsets[-2]
                ui.click(bx+bw-42,by+bh//2)
                _,w,h,a,b = ui.window("保存图片")
                ui.flush(.6)
                ui.click(a+w-150,b+h-44)
                ui.flush(.6)
                saved, = set(Path.cwd().glob("FlyPin_*.png"))-old
                result = orient(Image.open(saved).convert("RGB"),horizontal)
                assert min(offsets)==0
                expected = reference.crop((0,0,reference.width,(width if horizontal else height)+
                                             (offsets[-1] if mode=="trim" else max(offsets))))
                assert result.size==expected.size,(result.size,expected.size)
                diff = ImageChops.difference(result,expected).getbbox()
                assert not diff,(axis,mode,diff)
                print("PASS Calc frozen panes",axis,mode,offsets,orient(result,horizontal).size)
            finally:
                app.terminate()
    for axis,unit in (("columns",1),("rows",3)):
        check(axis,"resume",[unit,2*unit,unit,2*unit,3*unit,4*unit])
        check(axis,"reverse",[3*unit,2*unit,unit,0])
        check(axis,"trim",[unit,2*unit,3*unit,4*unit,3*unit,2*unit])
        pane = doc.CurrentController.getByIndex(3)
        pane.setFirstVisibleColumn(1)
        pane.setFirstVisibleRow(1)
        ui.flush(.6)


pipe = "flypin"+uuid.uuid4().hex
print(sp.check_output(["libreoffice","--version"]).decode().strip())
with sp.Popen(["libreoffice","-env:UserInstallation="+(home/"private").as_uri(),
               "--norestore","--nofirststartwizard","--nologo","--nodefault",
               "--accept=pipe,name="+pipe+";urp;StarOffice.ComponentContext"]) as office:
    try:
        document,window_id = sheet_fixture(pipe)
        test(document,window_id)
    finally:
        office.terminate()

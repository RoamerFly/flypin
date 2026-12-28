"""Capture a moving X11 test window with the real history commands under private Xvfb."""
import io
import os
from pathlib import Path
import subprocess as sp
from xml.etree import ElementTree as ET
from zipfile import ZipFile
import office_x11 as ui

home = ui.launch(timeout=145)
assert os.geteuid() != 0, "Run under a regular user"
folder = Path("env/data/history")
process = sp.Popen(["./FlyPin.Save"])


def show_target(x, y, w, h, color):
    target = ui.x.XCreateSimpleWindow(ui.d, ui.x.XDefaultRootWindow(ui.d), x, y, w, h, 0, 0, color)
    ui.x.XMapWindow(ui.d, target)
    ui.flush(.35)
    return target


def history():
    ui.window("FlyPin · 截图历史")
    ui.flush(.8)
    window, w, h, x, y = ui.window("FlyPin · 截图历史")
    return x, y+h-33


def select(x, y, w, h):
    ui.window("选择截图区域")
    ui.flush(.4)
    ui.move(x,y)
    ui.button(1,1)
    ui.move(x+w,y+h)
    ui.button(1,0)


def dismiss(title):
    window,*_ = ui.window(title)
    ui.flush(.45)
    ui.x.XSetInputFocus(ui.d,window,2,0)
    ui.flush()
    sp.run(["xdotool","key","Escape"],check=True)
    ui.flush(.5)


def check(n, rect, rgb):
    files = sorted(folder.glob("*.flypin"))
    assert len(files) == n, files
    with ZipFile(files[-1]) as archive:
        anchor = ET.fromstring(archive.read("review.xml")).find("Anchor")
        assert tuple(int(anchor.findtext("Selection/"+k)) for k in ("X","Y","Width","Height")) == rect
        def pixels(name, color):
            image = ui.Image.open(io.BytesIO(archive.read(name))).convert("RGB")
            assert image.size == (320,160),image.size
            assert image.getcolors() == [(320*160,color)],image.getcolors()
        pixels("baseline.png",(24,72,96))
        if n > 1:
            pixels("retake.png",rgb)
    return files[-1].read_bytes()


try:
    main,*_ = ui.window("保存图片")
    ui.x.XSetInputFocus(ui.d,main,2,0)
    ui.flush(.6)
    sp.run(["xdotool","key","ctrl+h"],check=True)
    x,y = history()
    area = (80,80,320,160)
    target = show_target(*area,0x184860)
    ui.click(x+52,y)
    select(*area)
    x,y = history()
    first = check(1,area,None)
    ui.x.XDestroyWindow(ui.d,target)
    target = show_target(*area,0x8844cc)
    ui.click(x+135,y)
    dismiss("复拍对照")
    x,y = history()
    second = check(2,area,(136,68,204))
    ui.click(x+218,y)
    dismiss("选择截图区域")
    x,y = history()
    assert check(2,area,(136,68,204)) == second
    ui.x.XDestroyWindow(ui.d,target)
    shifted = (610,160,160,80)
    target = show_target(*shifted,0xff9900)
    ui.click(x+218,y)
    select(*shifted)
    dismiss("复拍对照")
    x,y = history()
    third = check(3,shifted,(255,153,0))
    ui.x.XDestroyWindow(ui.d,target)
    target = show_target(*shifted,0x227744)
    ui.click(x+135,y)
    dismiss("复拍对照")
    history()
    check(4,shifted,(34,119,68))
    assert [p.read_bytes() for p in sorted(folder.glob("*.flypin"))[:3]] == [first,second,third]
    print("PASS baseline, same place, cancel, moved and scaled target, repeat at new anchor, immutable archives")
    dismiss("截图历史")

    def ordinary():
        editor,*_ = ui.window("保存图片")
        ui.x.XSetInputFocus(ui.d,editor,2,0)
        ui.flush(.25)
        sp.run(["xdotool","key","F1"],check=True)
        select(*shifted)
        ui.window("保存图片")
        ui.flush(.45)

    def contents():
        return {p.name:p.read_bytes() for p in folder.iterdir()}

    before = contents()
    policy = folder.parent/"settings.xml"
    legacy = folder.parent/"capture-regions.txt"
    regions = folder.parent/"capture-regions-v2.txt"
    old = b"bad entry\n-640,0,640,320\n80,80,320,160\n"
    legacy.write_bytes(old)
    policy.write_text("<Preferences><HistoryLimit>0</HistoryLimit></Preferences>")
    ordinary()
    assert contents() == before
    assert regions.read_text().splitlines() == ["610,160,160,80","-640,0,640,320","80,80,320,160"]
    policy.write_text("<Preferences><HistoryLimit>1</HistoryLimit></Preferences>")
    ordinary()
    previous, = folder.glob("*--自动截图.flypin")
    ui.x.XDestroyWindow(ui.d,target)
    target = show_target(*shifted,0x992211)
    ordinary()
    current, = folder.glob("*--自动截图.flypin")
    assert current != previous and not previous.exists()
    with ZipFile(current) as archive:
        assert set(archive.namelist()) == {"review.xml","baseline.png"}
        image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGB")
        assert image.size == shifted[2:] and image.getcolors() == [(160*80,(153,34,17))]
    assert contents() == {**before,current.name:current.read_bytes()}
    print("PASS F1 disabled, enabled, limit one, latest frame pixels, manual records preserved")

    def recall(keys, cancel=False):
        editor,*_ = ui.window("保存图片")
        ui.x.XSetInputFocus(ui.d,editor,2,0)
        ui.flush(.25)
        sp.run(["xdotool","key","F1"],check=True)
        picker,*_ = ui.window("选择截图区域")
        ui.flush(.4)
        ui.x.XSetInputFocus(ui.d,picker,2,0)
        ui.flush()
        for key in keys:
            sp.run(["xdotool","key",key],check=True)
            ui.flush(.15)
        if cancel:
            assert ui.window("选择截图区域")[0] == picker
            dismiss("选择截图区域")
        ui.window("保存图片")
        ui.flush(.45)

    def current_frame(rect, color):
        path, = folder.glob("*--自动截图.flypin")
        with ZipFile(path) as archive:
            selection = ET.fromstring(archive.read("review.xml")).find("Anchor/Selection")
            assert tuple(int(selection.findtext(k)) for k in ("X","Y","Width","Height")) == rect
            image = ui.Image.open(io.BytesIO(archive.read("baseline.png"))).convert("RGB")
            assert image.size == rect[2:]
            assert image.getcolors() == [(rect[2]*rect[3],color)],image.getcolors()

    ui.x.XDestroyWindow(ui.d,target)
    show_target(*shifted,0x774455)
    show_target(*area,0x123456)
    recall(["r","r","shift+r","Return"])
    current_frame(shifted,(119,68,85))
    recall(["r","r","Return"])
    current_frame(area,(18,52,86))
    assert regions.read_text().splitlines()[:2] == ["80,80,320,160","610,160,160,80"]
    prior = regions.read_bytes()
    policy.write_text("<Preferences><HistoryLimit>1</HistoryLimit><RegionHistoryLimit>0</RegionHistoryLimit></Preferences>")
    checkpoint = contents()
    recall(["r","Return"],cancel=True)
    assert contents() == checkpoint
    ordinary()
    current_frame(shifted,(119,68,85))
    assert regions.read_bytes() == prior and legacy.read_bytes() == old
    print("PASS R/R/Shift+R, offscreen skip, current pixels, MRU, independent limits and cancel")
    policy.write_text("<Preferences><HistoryLimit>1</HistoryLimit><RegionHistoryLimit>2</RegionHistoryLimit></Preferences>")
    snapshot = contents()
    data = folder.parent
    original_modes = {p:p.stat().st_mode for p in (data,folder)}
    try:
        for p in original_modes:
            p.chmod(0o555)
        show_target(*shifted,0x32bcde)
        ordinary()
        assert contents() == snapshot and regions.read_bytes() == prior
        _,w,h,x,y = ui.window("保存图片")
        ui.click(x+w-145,y+h-42)
        ui.flush(.8)
        saved, = Path.cwd().glob("FlyPin_*.png")
        with ui.Image.open(saved) as image:
            assert image.size == shifted[2:]
            assert image.convert("RGB").getcolors() == [(160*80,(50,188,222))]
    finally:
        for p,mode in original_modes.items():
            p.chmod(mode)
    ordinary()
    current_frame(shifted,(50,188,222))
    assert regions.read_text().splitlines() == ["610,160,160,80","80,80,320,160"]
    print("PASS read-only history and data, manual PNG retained, automatic write restored")
finally:
    process.terminate()
    process.wait(timeout=6)

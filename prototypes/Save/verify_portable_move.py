"""Move an unmodified self-contained app and its profile between real process launches."""
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time
import xml.etree.ElementTree as ET

from PIL import Image

if os.environ.get("GITHUB_ACTIONS") != "true" or sys.platform not in ("win32", "darwin"):
    sys.exit("Requires a disposable Windows or Mac runner")


def wait_for(test, app):
    for _ in range(150):
        assert app.poll() is None, app.returncode
        if test():
            return
        time.sleep(.1)
    raise TimeoutError("Expected FlyPin window or saved data")


def windows_click(app, action):
    import ctypes as c
    from ctypes import wintypes as w
    ui = c.WinDLL("user32")
    ui.SetProcessDPIAware()
    ui.FindWindowW.restype = ui.GetForegroundWindow.restype = w.HWND
    ui.FindWindowW.argtypes = [w.LPCWSTR, w.LPCWSTR]
    ui.GetDpiForWindow.argtypes = [w.HWND]

    def editor():
        hwnd = ui.FindWindowW(None, "FlyPin  ·  保存图片")
        if hwnd:
            pid = w.DWORD()
            ui.GetWindowThreadProcessId(w.HWND(hwnd), c.byref(pid))
            return hwnd if pid.value == app.pid else None

    wait_for(editor, app)
    hwnd = w.HWND(editor())
    ui.SetForegroundWindow(hwnd)
    wait_for(lambda: ui.IsWindowVisible(hwnd) and ui.GetForegroundWindow()==hwnd.value,app)
    time.sleep(.4)
    assert ui.GetForegroundWindow() == hwnd.value == editor()
    if action == "close":
        assert ui.PostMessageW(hwnd, 0x10, 0, 0)
        return
    rect = w.RECT()
    assert ui.GetClientRect(hwnd, c.byref(rect))
    scale = ui.GetDpiForWindow(hwnd)/96
    assert scale and rect.right >= 810*scale and rect.bottom >= 580*scale
    # A Win32 handle can be visible while Avalonia is still loading the image.
    # Sample only this test window. Require the enabled save button and locate
    # the favorite button by its rendered background, away from its label.
    ui.GetDC.restype = w.HDC
    gdi = c.WinDLL("gdi32")
    gdi.GetPixel.argtypes = [w.HDC,c.c_int,c.c_int]
    gdi.GetPixel.restype = w.DWORD

    def client_point():
        if ui.GetForegroundWindow()!=hwnd.value or editor()!=hwnd.value:
            return None
        dc = w.HDC(ui.GetDC(hwnd))
        try:
            assert ui.GetClientRect(hwnd,c.byref(rect))
            def matches(right,top,color):
                value = gdi.GetPixel(dc,rect.right-round(right*scale),round(top*scale))
                return all(abs(((value >> (8*i)) & 255)-component)<=5 for i,component in enumerate(color))
            if not matches(90,rect.bottom/scale-42,(0,117,99)):
                return None
            if action=="save":
                return rect.right-round(145*scale),rect.bottom-round(42*scale)
            row = [top for top in range(136,191) if matches(30,top,(237,243,242))]
            if len(row)<18:
                return None
            return rect.right-round(62*scale),round(row[len(row)//2]*scale)
        finally:
            ui.ReleaseDC(hwnd,dc)

    # Previous launch may have left the cursor over Save, changing its hover color.
    neutral = w.POINT(50,50)
    assert ui.ClientToScreen(hwnd,c.byref(neutral)) and ui.SetCursorPos(neutral.x,neutral.y)
    wait_for(client_point,app)
    time.sleep(.35)
    px,py = client_point()
    origin = w.POINT()
    assert ui.ClientToScreen(hwnd,c.byref(origin))
    x,y = origin.x+px,origin.y+py
    print("verified editor",action,rect.right,rect.bottom,scale,px,py)
    assert ui.SetCursorPos(x,y)
    time.sleep(.15)
    assert ui.GetForegroundWindow() == hwnd.value == editor()
    ui.mouse_event(2,0,0,0,0)
    time.sleep(.08)
    ui.mouse_event(4,0,0,0,0)


def click(app, action):
    if sys.platform=="darwin":
        sp.run([helper,str(app.pid),action],check=True,timeout=23)
    else:
        windows_click(app,action)


binary = Path(sys.argv[1]).resolve(strict=True)
with tempfile.TemporaryDirectory(prefix="FlyPin-") as temp:
    root = Path(temp).resolve()
    helper = root/"click"
    if sys.platform=="darwin":
        sp.run(["swiftc","tests/platform/PortableClick.swift","-o",helper],check=True,timeout=100)
    first = root/"便携 初始"
    second = root/"新位置"/"FlyPin 移动后"
    second.parent.mkdir()
    shutil.copytree(binary.parent, first)
    profile = first/"env"/"data"
    profile.mkdir(parents=True,exist_ok=True)
    (profile/"导出 图片").mkdir()
    sample = root/"输入 样图.png"
    Image.new("RGB",(117,79),(220,55,30)).save(sample)
    original = sample.read_bytes()
    legacy = r"""<ImageSaveHistory><LastFolder>env\data\导出 图片</LastFolder>
        <LastFormat>.jpg</LastFormat><Recent><string>env/data/导出 图片</string></Recent>
        </ImageSaveHistory>""".encode()
    (profile/"image-save.xml").write_bytes(legacy)
    for stage,folder in enumerate((first,second,first)):
        if stage:
            previous.rename(folder)
        data = folder/"env"/"data"
        exports = data/"导出 图片"
        xml = data/"image-save.xml"
        relative = "env/data/导出 图片"

        def favorites():
            return [p.text for p in ET.parse(xml).findall("Favorites/string")]

        with sp.Popen([folder/binary.name,sample],cwd=root) as app:
            try:
                click(app,"favorite")
                expected = [] if stage==1 else [relative]
                wait_for(lambda: favorites()==expected,app)
                click(app,"save")
                wait_for(lambda: len(list(exports.glob("FlyPin_*.jpg")))==stage+1,app)
                click(app,"close")
                assert app.wait(timeout=12)==0
            finally:
                if app.poll() is None:
                    app.terminate()
        saved = ET.parse(xml)
        assert saved.findtext("LastFolder")==relative and saved.findtext("LastFormat")==".jpg"
        assert [p.text for p in saved.findall("Recent/string")]==[relative]
        assert favorites()==expected and not list(exports.glob("*.tmp"))
        assert not (second if stage==0 or stage==2 else first).exists()
        assert not (root/"env").exists() and sample.read_bytes()==original
        for path in exports.glob("FlyPin_*.jpg"):
            with Image.open(path) as img:
                img.load()
                assert img.format=="JPEG" and img.size==(117,79)
                assert all(abs(a-b)<=4 for a,b in zip(img.getpixel((50,35)),(220,55,30)))
        print("PASS portable process",stage+1,"favorite",bool(expected),"JPEG count",stage+1)
        previous = folder

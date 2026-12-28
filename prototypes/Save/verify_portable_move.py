"""Move an unmodified self-contained app and its profile between real process launches."""
import os
import contextlib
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
        try:
            if test():
                return
        except (FileNotFoundError, PermissionError):
            # An independent reader can observe a Windows replace in progress.
            # A persistent failure still fails the wait and all final XML checks.
            pass
        time.sleep(.1)
    raise TimeoutError("Expected FlyPin window or saved data")


def profile_snapshot(path):
    if sys.platform!="win32":
        return ET.parse(path)
    # Match the app's sharing mode. Ordinary Python open() on Windows can
    # block File.Replace while the external verifier is reading the old XML.
    import ctypes as c
    import msvcrt
    from ctypes import wintypes as w
    kernel = c.WinDLL("kernel32",use_last_error=True)
    create = kernel.CreateFileW
    create.restype = w.HANDLE
    create.argtypes = [w.LPCWSTR,w.DWORD,w.DWORD,w.LPVOID,w.DWORD,w.DWORD,w.HANDLE]
    handle = create(str(path),0x80000000,1|4,None,3,0,None)
    if handle==w.HANDLE(-1).value:
        raise c.WinError(c.get_last_error())
    try:
        fd = msvcrt.open_osfhandle(handle,os.O_RDONLY|os.O_BINARY)
    except OSError:
        kernel.CloseHandle(w.HANDLE(handle))
        raise
    with os.fdopen(fd,"rb") as stream:
        return ET.parse(stream)


def windows_click(app, action):
    import ctypes as c
    from ctypes import wintypes as w
    ui = c.WinDLL("user32")
    ui.SetProcessDPIAware()
    ui.FindWindowExW.restype = ui.GetForegroundWindow.restype = w.HWND
    ui.FindWindowExW.argtypes = [w.HWND, w.HWND, w.LPCWSTR, w.LPCWSTR]

    def editor():
        hwnd = None
        while hwnd := ui.FindWindowExW(None, hwnd, None, "FlyPin  ·  保存图片"):
            pid = w.DWORD()
            ui.GetWindowThreadProcessId(w.HWND(hwnd), c.byref(pid))
            if pid.value == app.pid:
                return hwnd

    wait_for(editor, app)
    hwnd = w.HWND(editor())
    ui.SetForegroundWindow(hwnd)
    wait_for(lambda: ui.IsWindowVisible(hwnd) and ui.GetForegroundWindow()==hwnd.value,app)
    time.sleep(.4)
    assert ui.GetForegroundWindow() == hwnd.value == editor()
    if action == "close":
        assert ui.PostMessageW(hwnd, 0x10, 0, 0)
        return
    # Query the test window's live accessibility tree rather than assuming
    # coordinates, font metrics, compositing mode or a particular button theme.
    script = Path(__file__).with_name("locate_editor_button.ps1")
    result = sp.run(["powershell.exe","-NoProfile","-NonInteractive","-File",str(script),
                     str(hwnd.value),str(app.pid),action],stdout=sp.PIPE,check=True,
                    creationflags=sp.CREATE_NO_WINDOW,timeout=55)
    x,y = map(int,result.stdout.split())
    print("verified editor",action,x,y)
    ui.WindowFromPoint.argtypes = [w.POINT]
    ui.WindowFromPoint.restype = w.HWND
    assert ui.WindowFromPoint(w.POINT(x,y))==hwnd.value==editor()
    assert ui.SetCursorPos(x,y)
    time.sleep(.15)
    assert ui.GetForegroundWindow() == hwnd.value == editor()
    ui.mouse_event(2,0,0,0,0)
    time.sleep(.08)
    ui.mouse_event(4,0,0,0,0)
    if action=="recent":
        for code in (0x28,0x0D):
            time.sleep(.3)
            assert ui.GetForegroundWindow()==hwnd.value
            ui.keybd_event(code,0,0,0)
            ui.keybd_event(code,0,2,0)


def click(app, action):
    if sys.platform=="darwin":
        sp.run([helper,str(app.pid),action],check=True,timeout=35)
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
            return [p.text for p in profile_snapshot(xml).findall("Favorites/string")]

        with sp.Popen([folder/binary.name,sample],cwd=root) as app:
            try:
                click(app,"favorite")
                expected = [] if stage==1 else [relative]
                try:
                    wait_for(lambda: favorites()==expected,app)
                except TimeoutError:
                    print("favorite state",stage,favorites(),"profile files",[p.name for p in data.iterdir()])
                    raise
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

    @contextlib.contextmanager
    def editor(picture):
        with sp.Popen([first/binary.name,picture],cwd=root) as app:
            try:
                yield app
                click(app,"close")
                assert app.wait(timeout=12)==0
            finally:
                if app.poll() is None:
                    app.terminate()

    @contextlib.contextmanager
    def deny_creation(directory):
        # Only modify this test's newly created empty child directories.
        assert directory.parent==profile and not list(directory.iterdir())
        if sys.platform=="win32":
            sid = sp.check_output(["powershell.exe","-NoProfile","-Command",
                                   "[System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value"],
                                  text=True,creationflags=sp.CREATE_NO_WINDOW).strip()
            assert sid.startswith("S-1-")
            sp.run(["icacls",directory,"/deny",f"*{sid}:(WD)"],check=True)
        else:
            directory.chmod(0o555)
        try:
            try:
                (directory/"must-not-exist").touch()
                raise AssertionError("Expected an unwritable export folder")
            except PermissionError:
                pass
            yield
        finally:
            if sys.platform=="win32":
                sp.run(["icacls",directory,"/remove:d","*"+sid],check=True)
            else:
                directory.chmod(0o755)

    def check_png(directory,size,color):
        result, = directory.glob("FlyPin_*.png")
        with Image.open(result) as img:
            img.load()
            assert img.format=="PNG" and img.size==size and img.convert("RGB").getpixel((22,22))==color
        assert not list(directory.glob("*.tmp"))

    left, right = profile/"主窗口", profile/"第二窗口"
    left.mkdir()
    right.mkdir()
    fresh = root/"另一张.png"
    Image.new("RGB",(93,62),(32,115,88)).save(fresh)
    a,b = "env/data/主窗口","env/data/第二窗口"
    baseline = f"""<ImageSaveHistory><LastFolder>{a}</LastFolder>
        <Recent><string>{b}</string></Recent></ImageSaveHistory>""".encode()
    xml.write_bytes(baseline)
    with editor(sample) as primary:
        with deny_creation(left):
            click(primary,"save")
            time.sleep(1)
            assert not list(left.iterdir()) and xml.read_bytes()==baseline
        print("PASS read-only export left no partial files or history writes")
        with editor(fresh) as secondary:
            click(secondary,"recent")
            click(secondary,"favorite")
            wait_for(lambda: favorites()==[b],secondary)
            click(secondary,"save")
            wait_for(lambda: len(list(right.glob("FlyPin_*.png")))==1,secondary)
            check_png(right,(93,62),(32,115,88))
            assert primary.poll() is None
        click(primary,"favorite")
        wait_for(lambda: favorites()==[a,b],primary)
        assert ET.parse(xml).findtext("LastFolder")==b
        before = xml.read_bytes()
        protected = xml if sys.platform=="win32" else profile
        mode = protected.stat().st_mode
        protected.chmod(0o444 if sys.platform=="win32" else 0o555)
        try:
            click(primary,"save")
            wait_for(lambda: len(list(left.glob("FlyPin_*.png")))==1,primary)
            time.sleep(.7)
            check_png(left,(117,79),(220,55,30))
            assert xml.read_bytes()==before
        finally:
            protected.chmod(mode)
        click(primary,"favorite")
        wait_for(lambda: favorites()==[b],primary)
    assert ET.parse(xml).findtext("LastFolder")==b and sample.read_bytes()==original
    assert not list(profile.glob("*.tmp"))
    print("PASS two native editor processes, merged favorites, latest folder and read-only profile retry")

    def choose(app, destination=None):
        click(app,"relink")
        if sys.platform=="darwin":
            result = sp.run([helper,str(app.pid),"choose" if destination else "cancel"],
                            env=dict(os.environ,FLYPIN_TEST_FOLDER=str(destination or "")),timeout=40)
            if result.returncode:
                print("Picker failed, recorded folder:",profile_snapshot(xml).findtext("LastFolder"))
                result.check_returncode()
            return
        import ctypes as c
        from ctypes import wintypes as w
        ui = c.WinDLL("user32")
        ui.GetForegroundWindow.restype = ui.GetDlgItem.restype = w.HWND
        ui.SendMessageW.restype = c.c_ssize_t
        def picker():
            hwnd = w.HWND(ui.GetForegroundWindow())
            pid = w.DWORD()
            ui.GetWindowThreadProcessId(hwnd,c.byref(pid))
            name = c.create_unicode_buffer(256)
            ui.GetClassNameW(hwnd,name,256)
            if pid.value==app.pid and name.value=="#32770":
                ui.GetWindowTextW(hwnd,name,256)
                if "选择新目录" in name.value:
                    return hwnd
        wait_for(picker,app)
        dialog = picker()
        if destination:
            # The Shell folder picker has a file-name edit and an IDOK button.
            wait_for(lambda: ui.GetDlgItem(dialog,1152),app)
            edit = w.HWND(ui.GetDlgItem(dialog,1152))
            assert ui.SendMessageW(edit,0xC,0,c.c_wchar_p(str(destination)))
            time.sleep(.4)
        assert picker().value==dialog.value
        button = w.HWND(ui.GetDlgItem(dialog,1 if destination else 2))
        assert button.value and ui.IsWindowEnabled(button)
        assert ui.PostMessageW(button,0xF5,0,0)
        wait_for(lambda: not ui.IsWindow(dialog),app)

    missing = profile/"旧路径"
    new = profile/"新目录 含空格"
    new.mkdir()
    entry = "env/data/旧路径"
    old = f"""<ImageSaveHistory><LastFolder>{entry}</LastFolder><LastFormat>.jpg</LastFormat>
        <Recent><string>{entry}</string></Recent>
        <Favorites><string>{entry}</string></Favorites></ImageSaveHistory>""".encode()
    xml.write_bytes(old)
    expected_path = "env/data/新目录 含空格"
    def linked():
        doc = profile_snapshot(xml)
        return all([node.text for node in doc.findall(key)]==[expected_path]
                   for key in ("LastFolder","Recent/string","Favorites/string"))
    with editor(sample) as app:
        choose(app)
        time.sleep(.6)
        assert xml.read_bytes()==old and not list(profile.glob("*.bak"))
        print("PASS cancelled native folder picker kept profile intact")
        choose(app,new)
        try:
            wait_for(linked,app)
        except TimeoutError:
            doc = profile_snapshot(xml)
            print("Expected portable child",new,"actual entries",
                  [node.text for key in ("LastFolder","Recent/string","Favorites/string")
                   for node in doc.findall(key)],"backup",len(list(profile.glob("*.bak"))))
            raise
        backup, = profile.glob("image-save.xml.*.bak")
        assert backup.read_bytes()==old and not missing.exists()
    with editor(sample) as app:
        click(app,"save")
        wait_for(lambda: len(list(new.glob("FlyPin_*.jpg")))==1,app)
    saved, = new.glob("FlyPin_*.jpg")
    with Image.open(saved) as img:
        img.load()
        assert img.size==(117,79) and img.format=="JPEG"
        assert all(abs(a-b)<=4 for a,b in zip(img.getpixel((50,35)),(220,55,30)))
    assert linked() and backup.read_bytes()==old and not missing.exists() and sample.read_bytes()==original
    print("PASS native picker relink, backup, restart and JPEG export")

    if sys.platform == "darwin":
        import base64

        def read_folder(app):
            output = sp.check_output([helper,str(app.pid),"read-folder"],text=True,timeout=35)
            value, = [line.split("=",1)[1] for line in output.splitlines() if line.startswith("folder64=")]
            return base64.b64decode(value,validate=True).decode()

        # Distinguish a real selection from cancellation even when the chosen
        # directory equals the prefilled path. CurrentFolder trims the marker.
        target = profile/"初始 目录 #1"
        target.mkdir()
        relative = "env/data/" + target.name
        history = ET.parse(xml)
        history.find("LastFolder").text = relative + " "
        history.write(xml,encoding="utf-8")
        before = xml.read_bytes()
        with editor(sample) as app:
            original_field = read_folder(app)
            assert original_field.endswith(" ") and Path(original_field.rstrip()).samefile(target)
            click(app,"change")
            click(app,"cancel")
            assert read_folder(app)==original_field and xml.read_bytes()==before
            click(app,"change")
            click(app,"confirm-current")
            selected = read_folder(app)
            assert selected==selected.strip() and Path(selected).samefile(target), repr(selected)
            assert xml.read_bytes()==before
            click(app,"save")
            wait_for(lambda: len(list(target.glob("FlyPin_*.jpg")))==1,app)
        result, = target.glob("FlyPin_*.jpg")
        with Image.open(result) as img:
            img.load()
            assert img.size==(117,79) and img.format=="JPEG"
        assert ET.parse(xml).findtext("LastFolder")==relative
        assert list(new.glob("FlyPin_*.jpg"))==[saved] and backup.read_bytes()==old
        assert sample.read_bytes()==original
        print("PASS macOS initial folder, cancellation, direct confirmation and portable JPEG")

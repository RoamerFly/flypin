"""Real F1 + selection on a disposable GitHub-hosted Windows runner only.

Publish win-x64 FlyPin.Save with WindowsInputObserver.targets into RUNNER_TEMP/flypin-input-publish.
Run with Python 3.12 and Pillow. Upload only flypin-input-proof/checks.txt.
Never take a screenshot here. Compare only a new image owned by the tested process.
"""
import ctypes as c
from ctypes import wintypes as w
from hashlib import sha256
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import threading
import time
from xml.sax.saxutils import escape


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


require(sys.platform == "win32" and os.environ.get("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.environ.get("GITHUB_ACTIONS") == "true" and os.environ.get("RUNNER_OS") == "Windows"
        and os.environ.get("GITHUB_RUN_ID", "").isdigit(), "Only a hosted Windows Actions runner is allowed")
base = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
publish = base / "flypin-input-publish"
exe = publish / "FlyPin.Save.exe"
out = base / "flypin-input-proof"
out.mkdir()
log = out / "checks.txt"
start = time.monotonic()
process = None


def note(message):
    with log.open("a", encoding="utf-8") as f:
        f.write(f"{time.monotonic()-start:.2f}s {message}\n")
    print(message, flush=True)


def abort(command):
    note(f"FAIL {command}: timed out waiting for the disposable desktop or application")
    if process is not None and process.poll() is None:
        process.kill()
    os._exit(2)


u, g, k = (c.WinDLL(name, use_last_error=True) for name in ("user32", "gdi32", "kernel32"))
ptr = c.c_void_p
for fn in (u.GetThreadDesktop, u.OpenInputDesktop, u.GetProcessWindowStation, u.GetForegroundWindow,
           u.GetActiveWindow, u.GetFocus,
           u.GetClipboardOwner, u.GetClipboardData, u.GetShellWindow, u.CreateWindowExW,
           u.WindowFromPoint, u.LoadCursorW, u.BeginPaint, g.CreateSolidBrush, k.GetModuleHandleW, k.GlobalLock):
    fn.restype = ptr
k.GlobalSize.restype = c.c_size_t
u.DefWindowProcW.restype = c.c_ssize_t
u.WindowFromPoint.argtypes = (w.POINT,)
u.CreateWindowExW.argtypes = (w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, c.c_int, c.c_int,
                              c.c_int, c.c_int, ptr, ptr, ptr, ptr)
callback = c.WINFUNCTYPE(c.c_ssize_t, ptr, w.UINT, w.WPARAM, w.LPARAM)
enumerator = c.WINFUNCTYPE(w.BOOL, ptr, w.LPARAM)
picker_title, save_title = "选择截图区域", "保存图片"
x, y, width, height = 144, 144, 480, 240
colors = [(38, 93, 152), (204, 84, 48), (65, 167, 119), (227, 184, 61)]


def desktop():
    def name(handle):
        value, count = c.create_unicode_buffer(128), w.DWORD()
        require(handle and u.GetUserObjectInformationW(ptr(handle), 2, value, c.sizeof(value), c.byref(count)),
                "SCREEN UNAVAILABLE: cannot query interactive desktop")
        return value.value.lower()

    active = u.OpenInputDesktop(0, False, 1)  # DESKTOP_READOBJECTS
    require(active, "SCREEN UNAVAILABLE: runner has no input desktop")
    try:
        require(name(active) == name(u.GetThreadDesktop(k.GetCurrentThreadId())) == "default"
                and name(u.GetProcessWindowStation()) == "winsta0" and u.GetShellWindow(),
                "SCREEN UNAVAILABLE: need unlocked WinSta0/Default with interactive shell")
    finally:
        u.CloseDesktop(ptr(active))


def pump():
    msg = w.MSG()
    while u.PeekMessageW(c.byref(msg), None, 0, 0, 1):
        u.TranslateMessage(c.byref(msg))
        u.DispatchMessageW(c.byref(msg))
    if process is not None:
        require(process.poll() is None, "FlyPin unexpectedly exited")


def wait(predicate, step, seconds=6):
    stop = time.monotonic() + seconds
    while time.monotonic() < stop:
        pump()
        result = predicate()
        if result:
            return result
        time.sleep(.025)
    raise RuntimeError("Timed out: " + step)


def settle(seconds, check=None):
    stop = time.monotonic() + seconds
    while time.monotonic() < stop:
        pump()
        if check:
            check()
        time.sleep(.02)


def pid(hwnd):
    value = w.DWORD()
    if hwnd:
        u.GetWindowThreadProcessId(ptr(hwnd), c.byref(value))
    return value.value


def visible():
    items = []

    @enumerator
    def collect(hwnd, _):
        if pid(hwnd) == process.pid and u.IsWindowVisible(ptr(hwnd)):
            box = w.RECT()
            if u.GetWindowRect(ptr(hwnd), c.byref(box)) and box.right > box.left and box.bottom > box.top:
                title = c.create_unicode_buffer(120)
                u.GetWindowTextW(ptr(hwnd), title, len(title))
                items.append((hwnd, title.value))
        return True

    require(u.EnumWindows(collect, 0), "Cannot enumerate application windows")
    return items


def events():
    path = process.folder / "input-events.txt"
    try:
        return path.read_text(encoding="utf-8").splitlines()
    except (FileNotFoundError, PermissionError):
        return []


def stage(target):
    windows = visible()
    if target is None:
        return not windows
    if len(windows) == 1 and windows[0][1] == target and u.GetForegroundWindow() == windows[0][0]:
        return windows[0][0]
    return None


def trace(origin, back, sequence, source_events=None):
    """Classify only our HWNDs. Never record unrelated window names, IDs or pixels."""
    previous = None
    names = {picker_title: "picker", save_title: "save", "FlyPin · 截图与复拍": "workbench"}

    def observe(step):
        nonlocal previous
        views = visible()
        app = {h: names.get(t, "other") for h, t in views}

        def who(hwnd):
            if not hwnd:
                return "none"
            if hwnd == origin:
                return "source"
            if hwnd == back:
                return "cover"
            if pid(hwnd) == process.pid:
                return "FlyPin." + app.get(hwnd, "hidden")
            if pid(hwnd) == pid(u.GetShellWindow()):
                return "Explorer"
            if pid(hwnd) == os.getpid():
                return "fixture.other"
            return "external"

        point = w.POINT()
        hit = who(u.WindowFromPoint(point)) if u.GetCursorPos(c.byref(point)) else "unavailable"
        if source_events is not None:
            state = (f"fg={who(u.GetForegroundWindow())} active={who(u.GetActiveWindow())} "
                     f"focus={who(u.GetFocus())} pointer={hit} visible={','.join(app.values()) or 'none'} "
                     f"changed={u.GetClipboardSequenceNumber() != sequence}")
        else:
            state = (f"foreground={who(u.GetForegroundWindow())} pointer={hit} "
                     f"visible={','.join(app.values()) or 'none'} "
                     f"clipboardChanged={u.GetClipboardSequenceNumber() != sequence} "
                     f"clipboardOwner={who(u.GetClipboardOwner())}")
        if (step, state) != previous:
            note(f"{step} {state}")
            previous = step, state

    return observe


def focus(hwnd):
    desktop()
    require(u.GetForegroundWindow() == hwnd and pid(hwnd) in (os.getpid(), process.pid),
            "SCREEN UNAVAILABLE: focus moved outside the expected fixture or FlyPin window")


def press(hwnd, key, ctrl=False):
    focus(hwnd)
    def send(code, up=False):
        scan = u.MapVirtualKeyW(code, 0)
        require(0 < scan < 256, "Windows virtual key mapping")
        u.keybd_event(code, scan, 2 if up else 0, 0)
    if ctrl:
        send(0xa2)  # left Ctrl
    try:
        if ctrl:
            settle(.12)
            focus(hwnd)
            require(u.GetAsyncKeyState(17) & 0x8000, "Ctrl not down on test desktop")
        send(key)
        try:
            settle(.06)
        finally:
            send(key, True)
    finally:
        if ctrl:
            send(0xa2, True)


class WindowClass(c.Structure):
    _fields_ = [("style", w.UINT), ("procedure", callback), ("class_extra", c.c_int), ("window_extra", c.c_int),
                ("instance", ptr), ("icon", ptr), ("cursor", ptr), ("brush", ptr),
                ("menu", w.LPCWSTR), ("name", w.LPCWSTR)]


# A normal framed document must participate in the system activation order.
# Keep its client origin at (32,32) so the same pixel oracle applies.
def document_rect(sw, sh):
    box = w.RECT(32, 32, sw-32, sh-32)
    require(u.AdjustWindowRectEx(c.byref(box), 0x00CF0000, False, 0x40000), "Cannot size test document")
    return box.left, box.top, box.right-box.left, box.bottom-box.top


# Two opaque test windows cover the screen. The foreground one is inset to
# exercise the normal desktop path instead of fullscreen passive commands.
def windows(sw, sh, command, source_case=None, *, normal_backdrop=False, normal_source=False):
    brushes = [g.CreateSolidBrush(r | green << 8 | b << 16) for r, green, b in colors]
    require(all(brushes), "GDI fixture brush allocation")
    painted = set()
    source_test = command in ("maximized", "fullscreen")
    topmost = command in ("topmost-handoff", "topmost-tray")
    require(not normal_backdrop or topmost, "Expected a borderless popup comparison")
    require(not normal_source or normal_backdrop, "Source control needs a normal backdrop")
    require((source_case is not None) == (source_test or topmost), "Invalid source focus fixture route")
    source_events = []
    origin = None

    @callback
    def draw(hwnd, message, wp, lp):
        if (source_test or topmost) and hwnd == origin:
            if message == 0x100 and wp in (0x70, 0x75, 0x1b, 0x0d):  # WM_KEYDOWN
                source_events.append({0x70: "F1", 0x75: "F6", 0x1b: "Esc", 0x0d: "Enter"}[wp])
            elif message == 0x20a:
                source_events.append(f"wheel={c.c_short(wp >> 16).value}")
            elif message == 6 and not (wp & 0xffff):  # WM_ACTIVATE / WA_INACTIVE
                source_events.append("deactivated")
            elif topmost and message in (6, 7, 8):  # WA_ACTIVE, WM_SETFOCUS, WM_KILLFOCUS
                source_events.append({6: "activated", 7: "focus", 8: "blur"}[message])
        if message == 15:
            paint = c.create_string_buffer(160)
            dc = u.BeginPaint(ptr(hwnd), paint)
            ok = bool(dc)
            for index, brush in enumerate(brushes):
                offset = 0 if command == "fullscreen" else 32
                cx, cy = x - offset + width//2, y - offset + height//2
                rect = w.RECT(cx if index & 1 else 0, cy if index & 2 else 0,
                              sw if index & 1 else cx, sh if index & 2 else cy)
                ok = ok and bool(u.FillRect(ptr(dc), c.byref(rect), ptr(brush)))
            u.EndPaint(ptr(hwnd), paint)
            if ok:
                painted.add(hwnd)
            return 0
        return u.DefWindowProcW(ptr(hwnd), message, w.WPARAM(wp), w.LPARAM(lp))

    cls = WindowClass(0, draw, 0, 0, k.GetModuleHandleW(None), None, u.LoadCursorW(None, 32512),
                      None, None, "FlyPinSyntheticInput-" + command)
    require(u.RegisterClassW(c.byref(cls)), "Fixture class registration")

    def create(offset):
        # The backdrop is not an alternative activation target when the picker
        # closes. Only the inset source may take focus in this test process.
        framed = source_test or command in ("tray-fresh", "tray-legacy", "handoff")
        style = (0x40000 if offset else 0x08000000 | 0x80) if framed else (
            8 if offset else 8 | 0x08000000 | 0x80)
        if (normal_source if offset else normal_backdrop):
            style &= ~8  # Change WS_EX_TOPMOST independently for each popup.
        document = framed and offset and command != "fullscreen"
        bounds = document_rect(sw, sh) if document else (offset, offset, sw-2*offset, sh-2*offset)
        if offset and command == "fullscreen":
            bounds = (0, 0, sw, sh)
        hwnd = u.CreateWindowExW(style, cls.name, "FlyPin synthetic " + ("target" if offset else "cover"),
                                 0x00CF0000 if document else 0x80000000, *bounds, None, None, cls.instance, None)
        require(hwnd, "SCREEN UNAVAILABLE: fixture creation failed")
        show = 3 if command == "maximized" else 5  # SW_SHOWMAXIMIZED / SW_SHOW
        u.ShowWindow(ptr(hwnd), show if offset else 4)
        u.UpdateWindow(ptr(hwnd))
        return hwnd

    back, origin = create(0), create(32)
    try:
        wait(lambda: {back, origin} <= painted, "SCREEN UNAVAILABLE: GDI target was not painted")
        u.SetForegroundWindow(ptr(origin))
        require(u.SetCursorPos(x, y) and u.WindowFromPoint(w.POINT(x, y)) == origin,
                "SCREEN UNAVAILABLE: input does not hit our synthetic target")
        if u.GetForegroundWindow() != origin:
            u.mouse_event(2, 0, 0, 0, 0)
            u.mouse_event(4, 0, 0, 0, 0)
        wait(lambda: u.GetForegroundWindow() == origin, "SCREEN UNAVAILABLE: fixture cannot take focus")
        if not source_test:
            client = w.POINT()
            require(u.ClientToScreen(ptr(origin), c.byref(client)) and (client.x, client.y) == (32, 32),
                    "Unexpected document client origin")
        settle(.35)
        if source_case is not None:
            source_case(origin, back, sw, sh, command, source_events)
        else:
            scenario(origin, back, sw, sh, command)
    finally:
        for hwnd in (origin, back):
            u.DestroyWindow(ptr(hwnd))
        u.UnregisterClassW(cls.name, ptr(cls.instance))
        for brush in brushes:
            g.DeleteObject(ptr(brush))


def image_check(sequence, command):
    from PIL import Image, BmpImagePlugin

    def read():
        if u.GetClipboardSequenceNumber() == sequence or pid(u.GetClipboardOwner()) != process.pid:
            return None
        if not u.OpenClipboard(None):
            return None
        try:
            require(pid(u.GetClipboardOwner()) == process.pid, "Clipboard ownership changed")
            for fmt in (u.RegisterClipboardFormatW("PNG"), 17, 8):  # PNG, CF_DIBV5, CF_DIB
                if not fmt or not u.IsClipboardFormatAvailable(fmt):
                    continue
                data = u.GetClipboardData(fmt)
                if not data:
                    continue
                count = k.GlobalSize(ptr(data))
                require(0 < count <= width*height*8+65536, "Unexpected clipboard bitmap size")
                address = k.GlobalLock(ptr(data))
                require(address, "Cannot lock image")
                try:
                    return fmt, c.string_at(address, count)
                finally:
                    k.GlobalUnlock(ptr(data))
        finally:
            u.CloseClipboard()

    fmt, payload = wait(read, "new FlyPin-owned clipboard bitmap")
    with io.BytesIO(payload) as data:
        image = BmpImagePlugin.DibImageFile(data) if fmt in (8, 17) else Image.open(data, formats=["PNG"])
        require(image.size == (width, height), f"Wrong crop dimensions {image.size}")
        actual = image.convert("RGB").tobytes()
    expected = b"".join((bytes(colors[i])*int(width/2) + bytes(colors[i+1])*int(width/2))*int(height/2)
                        for i in (0, 2))
    require(actual == expected, "Clipboard pixels do not match all four synthetic quadrants")
    note(f"PASS {command} exact RGB {width}x{height} SHA256 {sha256(expected).hexdigest()}")


def approach_picker(picker, move):
    # A cold Avalonia view may not yet receive pointer events at the instant
    # the HWND first becomes active. Approach the target without pressing
    # any buttons until the picker itself acknowledges an actual move.
    count = 0
    def tracking():
        nonlocal count
        focus(picker)
        require(not (u.GetAsyncKeyState(1) & 0x8000), "Unexpected drag before the trial")
        i = -1 - count % 2
        count += 1
        move(i)
        return any(line.startswith("hover ") for line in events()[first:])
    first = len(events())
    wait(tracking, "picker receiving pointer movement")
    note(f"Picker tracking after {count} approach moves")
    move(0)
    wait(lambda: [s for s in events()[first:] if s.startswith("hover ")][-1:] == [f"hover {x},{y}"],
         "application hit the starting pixel")


def scenario(origin, back, sw, sh, command):
    before = u.GetClipboardSequenceNumber()
    observe = trace(origin, back, before)
    try:
        focus(origin)
        require(stage(None), "Unexpected FlyPin window before F1")
        for px, py in ((0, 0), (sw-1, 0), (0, sh-1), (sw-1, sh-1), (x, y), (x+width, y+height)):
            expected = origin if 32 <= px < sw-32 and 32 <= py < sh-32 else back
            require(u.WindowFromPoint(w.POINT(px, py)) == expected,
                    "SCREEN UNAVAILABLE: synthetic cover obscured")
        require(u.SetCursorPos(x, y), "Cursor positioning failed")
        observe(f"{command} before launch")
        if command == "direct":
            # Same resident as the ordinary tray icon. Only this explicit
            # request should copy on mouse-up without a confirmation key.
            other = sp.Popen([str(process.folder / exe.name), "--capture-copy"], cwd=process.folder, env=process.fixture_env,
                             stdin=sp.DEVNULL, stdout=sp.DEVNULL, stderr=sp.DEVNULL)
            try:
                wait(lambda: other.poll() is not None, "Direct capture handoff", 8)
                require(other.returncode == 0, "Secondary instance rejected direct capture")
            finally:
                if other.poll() is None:
                    other.terminate()
                    other.wait(timeout=3)
        else:
            press(origin, 0x70)
        picker = wait(lambda: stage(picker_title), "Missing foreground selection window", 14)
        wait(lambda: any(line.startswith("ready ") for line in events()), "active picker with layout")
        settle(.15)
        focus(picker)

        def move(i):
            px, py = x+width*i//12, y+height*i//12
            require(u.WindowFromPoint(w.POINT(px, py)) == picker, "Pointer outside selection")
            u.mouse_event(0x8001, ((px*2+1)*32768)//sw, ((py*2+1)*32768)//sh, 0, 0)
            settle(.065)
            point = w.POINT()
            require(u.GetCursorPos(c.byref(point)) and (point.x,point.y)==(px,py),
                    "Mouse did not reach requested physical pixel")

        # A foreground HWND and a measured control can precede hit testing
        # on the cold first frame. Require a real move in from a different
        # point, then check for a drag anchor before moving with the button.
        approach_picker(picker, move)
        focus(picker)
        u.mouse_event(2, 0, 0, 0, 0)
        try:
            wait(lambda: any(s.startswith("pressed anchor=True ") for s in events()), "drag start in picker", 3)
            require(u.GetAsyncKeyState(1) & 0x8000, "Left button not down")
            for i in range(1, 13):
                focus(picker)
                move(i)
        finally:
            u.mouse_event(4, 0, 0, 0, 0)

        if command == "direct":
            wait(lambda: stage(None) and u.GetForegroundWindow() == origin,
                 "Direct mouse-up did not finish and restore the original source")
            image_check(before, command)
            note("PASS secondary direct-copy command finished on mouse-up in resident process")
            return

        def selected():
            require(stage(picker_title) == picker and u.GetClipboardSequenceNumber() == before,
                    "Mouse release left the picker, changed clipboard or opened another window")

        def ready():
            selected()
            return f"toolbar {x},{y},{width},{height}" in events()

        wait(ready, "exact selection plus visible, laid-out toolbar")
        settle(.2, selected)
        # Only compare the known test colours on the foreground picker over
        # our fixture. A foreground window alone does not imply a selection.
        u.GetDC.restype = ptr
        # A GPU-composited Avalonia window's own DC can be empty. Read just
        # these five points on the synthetic surface from the composed output.
        dc = u.GetDC(None)
        require(dc, "Missing picker surface")
        try:
            def matches(px, py, quadrant):
                require(u.WindowFromPoint(w.POINT(px,py)) == picker, "Picker obscured")
                value = g.GetPixel(ptr(dc), px, py)
                return all(abs(((value >> (8*i)) & 255) - c) < 4 for i,c in enumerate(colors[quadrant]))
            hits = [matches(x+width*(1+2*(i%2))//4, y+height*(1+2*(i//2))//4, i) for i in range(4)]
            dimmed = not matches(x-60, y+30, 0)
            note(f"{command} selection quadrants={sum(hits)}/4 outsideDimmed={dimmed}")
        finally:
            u.ReleaseDC(None,ptr(dc))
        observe(f"{command} after release")
        note(f"PASS {command}: F1 and drag retained the focused selection and toolbar")
        if command in ("copy", "enter"):
            press(picker, ord("C") if command == "copy" else 0x0d, ctrl=command=="copy")

            def restored():
                observe(f"after {command}")
                return stage(None) and u.GetForegroundWindow() == origin

            failures = []
            try:
                wait(restored, "copy did not restore the original source foreground")
                settle(.25, lambda: require(restored(), "source immediately lost focus after copy"))
                note("PASS copied; original foreground restored without an editor")
            except RuntimeError as error:
                failures.append(str(error))
                if command == "copy" and stage(picker_title) == picker and u.GetClipboardSequenceNumber() == before:
                    # Retain the Ctrl+C failure even if the primary action works.
                    press(picker, 0x0d)
                    settle(.65)
                    observe("diagnostic Enter after Ctrl+C failure")
            # Clipboard verification is independent of foreground restoration.
            # Never activate a window to rescue a failed focus assertion.
            try:
                image_check(before,command)
            except Exception as error:
                failures.append(str(error))
            require(not failures, " / ".join(failures))
        else:
            # A normal save dialog must be able to appear over the fixture.
            for hwnd in (back, origin):
                require(u.SetWindowPos(ptr(hwnd), ptr(-2), 0, 0, 0, 0, 0x13), "Cannot lower synthetic cover")
            press(picker, ord("S"), ctrl=True)

            def saving():
                observe("after Ctrl+S")
                return stage(save_title)

            save = wait(saving, "Ctrl+S did not open only the save page", 10)
            settle(.45)
            require(stage(save_title) == save, "Save page lost focus or opened another window")
            require(any(line.startswith("key S mods=Control ") and "enabled=True bar=True" in line
                        for line in events()), "Ctrl+S not delivered to the ready picker")
            require(f"save {width}x{height} isolated=True" in events(), "Unexpected save preview or destination")
            u.GetWindow.restype = ptr
            require("save owner=False" in events() and not u.GetWindow(ptr(save), 4),
                    "Tray save unexpectedly created a native or managed owner")
            press(save, 0x1b)

            def original():
                observe("after Esc")
                return stage(None) and u.GetForegroundWindow() == origin

            wait(original, "Esc did not return focus to original window")
            settle(.45, lambda: require(original(), "Source lost focus after Esc"))
            require(u.GetClipboardSequenceNumber() == before, "Cancel changed clipboard")
            require("closed exported=False" in events() and not any(process.destination.iterdir())
                    and process.history.read_bytes() == process.seed, "Cancel exported or changed save history")
            note("PASS Ctrl+S sole save page; Esc restored source without export, extra window or copy")
    finally:
        observe(f"{command} final")
        for line in events():
            note(f"{command} app: {line}")


def run_one(command, scratch, sw, sh):
    global process
    scratch.mkdir()
    folder = shutil.copytree(publish, scratch / "app")
    destination = scratch / "exports"
    destination.mkdir()
    history = folder / "env" / "data" / "image-save.xml"
    seed = (f"<ImageSaveHistory><LastFolder>{escape(str(destination))}</LastFolder>"
            "<LastFormat>.png</LastFormat></ImageSaveHistory>").encode()
    if command == "save":
        history.parent.mkdir(parents=True)
        history.write_bytes(seed)
    env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC") if key in os.environ}
    env.update(TEMP=str(scratch), TMP=str(scratch), USERPROFILE=str(scratch), LOCALAPPDATA=str(scratch),
               APPDATA=str(scratch), PATH=str(Path(env['SystemRoot'])/'System32'), DOTNET_EnableDiagnostics="0")
    env.update(FLYPIN_INPUT_OBSERVE="1", FLYPIN_INPUT_EXPORT=str(destination))
    process = sp.Popen([str(folder / exe.name)], cwd=folder, env=env, stdin=sp.DEVNULL, stdout=sp.DEVNULL, stderr=sp.DEVNULL)
    process.folder, process.destination, process.history, process.seed = folder, destination, history, seed
    process.fixture_env = env
    try:
        u.WaitForInputIdle(ptr(int(process._handle)), 10000)
        settle(2)
        require(stage(None), "Unexpected startup window instead of resident tray mode")
        windows(sw, sh, command)
    finally:
        if process.poll() is None:
            process.terminate()
        process.wait(timeout=4)


def main():
    require(exe.resolve(strict=True) == exe and not (publish / "env").exists()
            and all((publish / n).is_file() for n in ("FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Expected a fresh self-contained win-x64 publish without env or profile")
    scratch = base / "flypin-input-session"
    scratch.mkdir()
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    sw, sh = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    require(u.GetSystemMetrics(80) == 1 and sw >= 800 and sh >= 600,
            "SCREEN UNAVAILABLE: need one interactive monitor at least 800x600")
    note(f"Hosted WinSta0/Default {sw}x{sh}; no screen images written")
    failures = []
    commands = sys.argv[1:] or ["copy", "save"]
    require(commands and set(commands) <= {"copy","save","enter","direct"} and len(commands) == len(set(commands)),
            "Expected distinct clipboard or save operations")
    for command in commands:
        # Independent processes and fixtures allow Ctrl+S diagnostics even if
        # Ctrl+C left an editor up or returned focus to the wrong window.
        watchdog = threading.Timer(52, abort, args=(command,))
        watchdog.daemon = True
        watchdog.start()
        try:
            desktop()
            run_one(command, scratch / command, sw, sh)
        except Exception as error:
            note(f"FAIL {command}: {error}")
            failures.append(command)
            require(process is None or process.poll() is not None, "Previous FlyPin process still alive")
        finally:
            watchdog.cancel()
    require(not failures, "failed scenarios: " + ", ".join(failures))


if __name__ == "__main__":
    try:
        main()
        note("PASS")
    except Exception as error:
        note("FAIL " + str(error))
        raise

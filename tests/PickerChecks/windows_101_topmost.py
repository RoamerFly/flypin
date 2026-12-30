"""X101 control on a disposable Windows Actions runner, unmodified WinForms 1.0.1."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess as sp
import sys
import threading
import time


if not (sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit() and len(sys.argv) == 1):
    raise RuntimeError("Only an isolated hosted Windows Actions job with no arguments is allowed")

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_tray_input as tray
from windows_tray_input import win, u, g, ptr, require, wait, settle, pid, note, x, y, width, height

EXE = tray.root / "flypin-win101" / "FlyPin.exe"
PICKER = "FlyPin · 截图选区"
shell = c.WinDLL("shell32")
u.GetAncestor.restype = ptr
win.k.OpenProcess.restype = ptr
phase = "initialization"


def step(name):
    global phase
    phase = name
    note(f"X101 phase={name}")


def app_window(hwnd, title):
    # The original constructs a hidden workbench and prewarms a hidden
    # screenshot chat. Never print raw titles, error dialog text or paths.
    known = {tray.TRAY_NAME: "workbench", PICKER: "picker", "FlyPin · 截图问答": "chat",
             "FlyPin": "dialog", "FlyPin 图片贴图": "pin-dialog", "截图": "capture-dialog",
             "Microsoft .NET Framework": "framework-error", "": "untitled"}
    kind = c.create_unicode_buffer(128)
    u.GetClassNameW(ptr(hwnd), kind, len(kind))
    family = ("WinForms" if kind.value.startswith("WindowsForms10.") else
              "dialog" if kind.value == "#32770" else "native")
    return family + "." + known.get(title, "other")


def startup_owner(hwnd, origin, back, views):
    if hwnd == origin:
        return "source"
    if hwnd == back:
        return "cover"
    owner = pid(hwnd)
    if not owner:
        return "none"
    if owner == win.process.pid:
        if hwnd in views:
            return "FlyPin." + views[hwnd]
        title = c.create_unicode_buffer(120)
        u.GetWindowTextW(ptr(hwnd), title, len(title))
        return "FlyPin.hidden." + app_window(hwnd, title.value)
    if owner == os.getpid():
        return "fixture.other"
    if owner == pid(u.GetShellWindow()):
        return "Explorer"
    # Only classify the current foreground process, never other processes,
    # and only report a fixed set of Windows/runner components.
    handle = win.k.OpenProcess(0x1000, False, owner)  # PROCESS_QUERY_LIMITED_INFORMATION
    if handle:
        try:
            path, size = c.create_unicode_buffer(1024), w.DWORD(1024)
            if win.k.QueryFullProcessImageNameW(ptr(handle), 0, path, c.byref(size)):
                name = Path(path.value).name.lower()
                if name in ("werfault.exe", "wermgr.exe", "smartscreen.exe", "consent.exe", "conhost.exe",
                            "windowsterminal.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "runner.worker.exe",
                            "shellexperiencehost.exe", "startmenuexperiencehost.exe", "textinputhost.exe",
                            "applicationframehost.exe", "searchhost.exe", "explorer.exe"):
                    return "external." + name
        finally:
            win.k.CloseHandle(ptr(handle))
    return "external.other"


def check_build():
    data = EXE.parent / "env"
    require(EXE.is_file() and EXE.resolve(strict=True) == EXE and data.resolve() == data
            and (not data.exists() or data.is_dir() and not any(data.iterdir())),
            "Require a fresh isolated WinForms build and no saved preferences")
    api = c.WinDLL("version")
    size = api.GetFileVersionInfoSizeW(str(EXE), None)
    require(0 < size < 1 << 20, "Missing WinForms version information")
    info, version, length = c.create_string_buffer(size), c.POINTER(w.DWORD)(), w.UINT()
    require(api.GetFileVersionInfoW(str(EXE), 0, size, info)
            and api.VerQueryValueW(info, "\\", c.byref(version), c.byref(length)) and length.value >= 16
            and version[0] == 0xFEEF04BD and version[2:4] == [0x10000, 0x10000],
            "Expected FlyPin.exe file version 1.0.1.0")


def winforms(hwnd):
    kind = c.create_unicode_buffer(128)
    return (pid(hwnd) == win.process.pid and u.GetClassNameW(ptr(hwnd), kind, len(kind))
            and kind.value.startswith("WindowsForms10."))


def notification():
    # 5aa87bb Workbench has one .NET Framework NotifyIcon. Use the first
    # identifier only to query Explorer, never as a substitute for a Shell
    # registration and a positive identification of the actual icon.
    matches = []

    @win.enumerator
    def inspect(hwnd, _):
        if winforms(hwnd) and not u.IsWindowVisible(ptr(hwnd)):
            slot = tray.NotifyId(c.sizeof(tray.NotifyId), hwnd, 1)
            if shell.Shell_NotifyIconGetRect(c.byref(slot), c.byref(w.RECT())) == 0:
                matches.append(slot)
        return True

    require(u.EnumWindows(inspect, 0), "Cannot enumerate WinForms callback windows")
    require(len(matches) <= 1, "Ambiguous WinForms notification identity")
    return matches[0] if matches else None


def startup(origin, back, source_events):
    step("startup-observe")
    previous = ready_since = focused_since = calibrated = None
    disturbed = False

    def stable():
        nonlocal previous, ready_since, focused_since, calibrated, disturbed
        fg = u.GetForegroundWindow()
        views = {h: app_window(h, title) for h, title in win.visible()}
        role = startup_owner(fg, origin, back, views)
        active, focus = u.GetActiveWindow() == origin, u.GetFocus() == origin
        slot = notification()
        state = (role, tuple(sorted(views.values())), active, focus, bool(slot), len(source_events))
        if state != previous:
            note(f"X101 startup fg={role} visible={','.join(state[1]) or 'none'} "
                 f"sourceActive={active} sourceFocus={focus} tray={bool(slot)} "
                 f"sourceEvents={','.join(source_events) or 'none'}")
            previous = state

        focused = fg == origin and active and focus
        disturbed |= not focused or "deactivated" in source_events or "blur" in source_events
        if not slot or views:
            ready_since = focused_since = None
            return
        now = time.monotonic()
        if ready_since is None:
            ready_since = now
        if focused:
            if focused_since is None:
                focused_since = now
            if now - focused_since >= .55:
                result = "calibrated" if calibrated is not None else "automatic" if disturbed else "preserved"
                note(f"X101 startup stable={result} calibrationAttempted={calibrated is not None}")
                return slot
            return
        focused_since = None
        if now - ready_since < 2 or calibrated is not None:
            return

        # This single startup-only attempt must target our exact disposable
        # source. Never dismiss dialogs or click through an unexpected window.
        step("startup-calibration")
        win.desktop()
        kind = c.create_unicode_buffer(128)
        require(pid(origin) == os.getpid() and u.IsWindowVisible(ptr(origin)) and u.IsWindowEnabled(ptr(origin))
                and u.GetClassNameW(ptr(origin), kind, len(kind)) and kind.value == "FlyPinSyntheticInput-topmost-tray"
                and u.GetWindowLongW(ptr(origin), -20) & 8 and u.WindowFromPoint(w.POINT(x, y)) == origin
                and win.stage(None) and winforms(slot.hwnd), "Cannot verify startup source for calibration")
        calibrated = bool(u.SetForegroundWindow(ptr(origin)))
        note(f"X101 startup SetForegroundWindow(source) returned={calibrated}")

    return wait(stable, "registered tray, no visible FlyPin windows and stable initial source focus", 12)


def open_picker(origin, trace, slot, sw, sh):
    def address():
        require(winforms(slot.hwnd) and not u.IsWindowVisible(ptr(slot.hwnd)),
                "WinForms callback disappeared or changed owner")
        return slot

    # The cross-platform test program logs its callback. The original has
    # no observer, so override only the source of this address in this job.
    previous, tray.address = tray.address, address
    try:
        step("tray-identification")
        point = tray.check_icon(origin, trace)
        step("tray-click")
        trace("before tray click")
        require(win.stage(None), "Unexpected WinForms window before the tray click")
        _, explorer = tray.tray_host(point)
        tray.click(point, explorer, icon=True)
    finally:
        tray.address = previous
    step("picker-visible")
    trace("after tray click")

    def visible():
        trace("waiting for picker")
        host = selector(sw, sh)
        if host and permitted_foreground(host, explorer) and u.WindowFromPoint(w.POINT(x, y)) == host:
            return host

    host = wait(visible, "sole full-screen WinForms picker over the confirmed Explorer tray", 14)
    # FullscreenCapture.cs sets WS_EX_NOACTIVATE only for a passive
    # selector. Explorer retaining foreground alone does not imply this.
    passive = bool(u.GetWindowLongW(ptr(host), -20) & 0x08000000)
    note(f"X101 selector WS_EX_NOACTIVATE={passive} initiallyActive={u.GetForegroundWindow() == host}")
    return host, explorer


def bounds(hwnd):
    box = w.RECT()
    if u.GetWindowRect(ptr(hwnd), c.byref(box)):
        return box.left, box.top, box.right - box.left, box.bottom - box.top


def selector(sw, sh):
    views = win.visible()
    if len(views) != 1 or views[0][1] != PICKER:
        return None
    host = views[0][0]
    client, origin = w.RECT(), w.POINT()
    if (winforms(host) and u.IsWindowEnabled(ptr(host)) and u.GetWindowLongW(ptr(host), -20) & 8
            and bounds(host) == (0, 0, sw, sh) and u.GetClientRect(ptr(host), c.byref(client))
            and (client.left, client.top, client.right, client.bottom) == (0, 0, sw, sh)
            and u.ClientToScreen(ptr(host), c.byref(origin)) and (origin.x, origin.y) == (0, 0)):
        return host


def permitted_foreground(host, explorer):
    fg = u.GetForegroundWindow()
    return fg == host or (explorer and pid(fg) == explorer == pid(u.GetShellWindow()))


def toolbar(host):
    # SelectionToolbar.PlaceToolbar at (144,144) + 480x240, default icon
    # layout. The group dividers precede Edit and More. Check the native
    # panel and every visible button without reading other windows' text.
    children = {}

    @win.enumerator
    def inspect(hwnd, _):
        if winforms(hwnd) and u.IsWindowVisible(ptr(hwnd)):
            children[hwnd] = u.GetAncestor(ptr(hwnd), 1), bounds(hwnd)
        return True

    u.EnumChildWindows(ptr(host), inspect, 0)
    top = y + height + 10
    panels = [h for h, item in children.items() if item == (host, (0, top, 669, 41))]
    if len(panels) != 1:
        return False
    buttons = [box for parent, box in children.values() if parent == panels[0]]
    expected = [(5 + i * 36 + 7 * (i >= 6) + 7 * (i == 17), top + 4, 34, 34) for i in range(18)]
    return len(buttons) == 18 and all(box in buttons for box in expected)


def selection_pixels(host):
    # Read four points on the confirmed picker only. Each must be a
    # different undimmed quadrant of the synthetic source.
    u.GetDC.restype = ptr
    dc = u.GetDC(ptr(host))
    require(dc, "Cannot sample the selected fixture")
    try:
        for i, (red, green, blue) in enumerate(win.colors):
            px = x + width * (1 + 2 * (i & 1)) // 4
            py = y + height * (1 + 2 * (i >> 1)) // 4
            require(u.WindowFromPoint(w.POINT(px, py)) == host and winforms(host)
                    and g.GetPixel(ptr(dc), px, py) == red | green << 8 | blue << 16,
                    "Missing unshaded synthetic selection quadrant")
    finally:
        u.ReleaseDC(ptr(host), ptr(dc))


def select(host, explorer, sw, sh, before, trace):
    def guard(px, py, check_cursor=True):
        win.desktop()
        cursor = w.POINT()
        require(selector(sw, sh) == host and permitted_foreground(host, explorer)
                and (not check_cursor or u.GetCursorPos(c.byref(cursor)) and (cursor.x, cursor.y) == (px, py))
                and u.WindowFromPoint(w.POINT(px, py)) == host,
                "Pointer, foreground or picker identity changed during drag")

    def move(px, py):
        guard(px, py, check_cursor=False)
        u.mouse_event(0x8001, ((px*2+1)*32768)//sw, ((py*2+1)*32768)//sh, 0, 0)
        settle(.055)
        guard(px, py)

    step("selection-drag")
    settle(.3)
    require(not toolbar(host) and not u.GetAsyncKeyState(1) & 0x8000, "Unexpected toolbar or left button down")
    move(x, y)
    trace("before picker down")
    guard(x, y)
    u.mouse_event(2, 0, 0, 0, 0)
    try:
        settle(.1)
        trace("after picker down")
        note(f"X101 picker activeAfterDown={u.GetForegroundWindow() == host}")
        guard(x, y)
        require(u.GetAsyncKeyState(1) & 0x8000, "Missing left button press")
        for i in range(1, 13):
            move(x + width*i//12, y + height*i//12)
    finally:
        u.mouse_event(4, 0, 0, 0, 0)
    trace("after picker up")
    step("selection-toolbar")
    wait(lambda: toolbar(host), "WinForms selection panel with 18 default buttons")
    settle(.25)
    trace("retained picker")
    require(selector(sw, sh) == host and toolbar(host) and u.GetClipboardSequenceNumber() == before,
            "Mouse-up must retain this selector and toolbar without copying")
    step("selection-colors")
    selection_pixels(host)
    note("X101 WinForms retained the selection, four source colors and 18 toolbar buttons")


def measure(origin, back, host, before, trace, source_events):
    step("picker-Esc")
    trace("before tray Esc")
    if win.stage(PICKER) != host:
        note(f"X101 picker inactive after drag EscSent=0 clipboardChanged={u.GetClipboardSequenceNumber() != before}")
        raise RuntimeError("Picker did not take foreground after drag, refusing keyboard input")
    require(winforms(host) and not u.GetAsyncKeyState(0x1b) & 0x8000, "Picker identity changed or Esc already held")
    require("deactivated" in source_events and "blur" in source_events,
            "Source never relinquished foreground and keyboard focus")
    win.press(host, 0x1b)
    step("foreground-return")

    # Observe the same six-second return interval as the port. Do not
    # re-focus a window, move the mouse or send a follow-up key.
    def observe():
        trace("after tray Esc")
        return win.stage(None) and u.GetForegroundWindow() == origin

    deadline = time.monotonic() + 6
    while time.monotonic() < deadline and not observe():
        settle(.025)
    settle(.3, observe)
    fg = u.GetForegroundWindow()
    owner = pid(fg)
    if fg == origin:
        role = "source"
    elif fg == back:
        role = "cover"
    elif not owner:
        role = "none"
    elif owner == win.process.pid:
        role = "FlyPin"
    elif owner == os.getpid():
        role = "fixture.other"
    elif owner == pid(u.GetShellWindow()):
        role = "Explorer"
    else:
        role = "external"
    active, focus = u.GetActiveWindow() == origin, u.GetFocus() == origin
    closed, changed = win.stage(None), u.GetClipboardSequenceNumber() != before
    keys = [key for key in source_events if key in ("Esc", "F1", "F6", "Enter")]
    note(f"RESULT X101 WinForms 1.0.1 foreground={role} sourceActive={active} sourceFocus={focus} "
         f"pickerClosed={closed} EscSent=1 sourceKeyDown={','.join(keys) or 'none'} clipboardChanged={changed}")
    require(closed and not changed and not keys,
            "Esc did not cleanly dismiss the original selector or source received unexpected input")
    require((role == "source" and active and focus) or (role in ("external", "Explorer") and not active and not focus),
            "Inconclusive foreground after Esc")
    note(f"X101 original measurement complete, sourceRestored={role == 'source'}")


def scenario(origin, back, sw, sh, route, source_events):
    step("launch")
    tray.topmost_fixture(origin, back, sw, sh)
    source_events.clear()
    before = u.GetClipboardSequenceNumber()
    env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC") if key in os.environ}
    env.update({key: str(tray.session) for key in ("TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA")})
    env["PATH"] = str(Path(env["SystemRoot"]) / "System32")
    proc = win.process = sp.Popen([str(EXE)], cwd=EXE.parent, env=env, stdin=sp.DEVNULL,
                                  stdout=sp.DEVNULL, stderr=sp.DEVNULL)
    try:
        slot = startup(origin, back, source_events)
        require(u.GetClipboardSequenceNumber() == before, "Startup changed the clipboard")
        require(not any(key in ("Esc", "F1", "F6", "Enter") for key in source_events),
                "Unexpected startup keyboard input")
        source_events.clear()  # Startup transitions must not satisfy the Esc test.
        step("taskbar-layout")
        trace = win.trace(origin, back, before, source_events)
        trace("resident")
        area = w.RECT()
        require(u.SystemParametersInfoW(48, 0, c.byref(area), 0) and area.left == area.top == 0
                and area.right == sw and y + height + 32 < area.bottom < sh, "Expected a bottom taskbar")
        for window, pad in ((back, 0), (origin, 32)):
            require(u.SetWindowPos(ptr(window), None, pad, pad, sw-2*pad, area.bottom-2*pad, 0x14),
                    "Cannot uncover the taskbar")
        settle(.25)
        tray.topmost_fixture(origin, back, sw, sh)
        require(win.stage(None) and not source_events, "Unstable source before tray measurement")
        host, explorer = open_picker(origin, trace, slot, sw, sh)
        trace("selector")
        select(host, explorer, sw, sh, before, trace)
        measure(origin, back, host, before, trace, source_events)
    finally:
        note("X101 source events=" + (",".join(source_events) or "none"))
        if proc.poll() is None:
            proc.kill()
        else:
            note(f"X101 unexpected WinForms exit code=0x{proc.returncode & 0xffffffff:08x}")
        proc.wait(timeout=5)
        win.process = None


def main():
    step("build-check")
    check_build()
    step("desktop-check")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    win.desktop()
    sw, sh = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    require(u.GetSystemMetrics(80) == 1 and sw >= 800 and sh >= 600, "Single interactive monitor required")
    win.picker_title = PICKER
    tray.normal_backdrop, tray.normal_source = True, False
    watchdog = threading.Timer(70, win.abort, args=("X101",))
    watchdog.daemon = True
    watchdog.start()
    try:
        step("source-fixture")
        win.windows(sw, sh, "topmost-tray", source_case=scenario, normal_backdrop=True)
    finally:
        watchdog.cancel()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        # Actions publishes checks.txt as notices. Keep the failure visible
        # there without exporting arbitrary exception text, paths or titles.
        frame = error.__traceback__
        while frame.tb_next:
            frame = frame.tb_next
        detail = str(error) if type(error) is RuntimeError else type(error).__name__
        code = getattr(error, "winerror", None) or getattr(error, "hresult", None)
        note(f"FAIL X101 phase={phase} function={frame.tb_frame.f_code.co_name} line={frame.tb_lineno} "
             f"code={code} detail={detail}")
        sys.exit(1)

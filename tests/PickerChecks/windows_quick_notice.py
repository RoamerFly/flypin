"""F03-20. Disposable Windows Server 2022/2025 only. No registration or shell settings changes."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess as sp
import sys
import threading
import time


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


require(sys.platform == "win32" and sys.getwindowsversion().build in (20348, 26100)
        and sys.getwindowsversion().product_type == 3 and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit() and len(sys.argv) == 1,
        "Only a fresh GitHub hosted Windows Server 2022/2025 job is allowed")

import comtypes.client
from comtypes import COMError
import winreg

base = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
app = base / "flypin-quick-publish"
exe = app / "FlyPin.Save.exe"
proof = base / "flypin-quick-proof"
session = base / "flypin-quick-session"
proof.mkdir()
session.mkdir()
title = "截图已保存，点击定位文件"
started = time.monotonic()
u, k, shell = (c.WinDLL(name, use_last_error=True) for name in ("user32", "kernel32", "shell32"))
ptr = c.c_void_p
for fn in (u.GetForegroundWindow, u.GetShellWindow, u.GetAncestor, u.WindowFromPoint, k.OpenProcess,
           u.GetProcessWindowStation, u.GetThreadDesktop, u.OpenInputDesktop):
    fn.restype = ptr
u.WindowFromPoint.argtypes = (w.POINT,)


def note(message):
    line = f"{time.monotonic()-started:.2f}s F03-20 {message}"
    with (proof / "checks.txt").open("a", encoding="utf-8") as report:
        report.write(line + "\n")
    print(line, flush=True)


def desktop():
    def name(handle):
        text, size = c.create_unicode_buffer(100), w.DWORD()
        require(u.GetUserObjectInformationW(ptr(handle), 2, text, c.sizeof(text), c.byref(size)),
                "Cannot identify input desktop")
        return text.value.lower()
    active = u.OpenInputDesktop(0, False, 1)
    require(active, "No input desktop")
    try:
        require(name(active) == name(u.GetThreadDesktop(k.GetCurrentThreadId())) == "default"
                and name(u.GetProcessWindowStation()) == "winsta0" and u.GetShellWindow()
                and u.GetSystemMetrics(80) == 1, "Private interactive Explorer desktop required")
    finally:
        u.CloseDesktop(ptr(active))


def pid(hwnd):
    owner = w.DWORD()
    u.GetWindowThreadProcessId(ptr(hwnd), c.byref(owner))
    return owner.value


def kind(hwnd):
    text = c.create_unicode_buffer(128)
    u.GetClassNameW(ptr(hwnd), text, len(text))
    return text.value


def shell_host(hwnd):
    """Verify a known Windows shell executable before inspecting its UIA tree."""
    handle = k.OpenProcess(0x1000, False, pid(hwnd))
    if not handle:
        return False
    try:
        result, length = c.create_unicode_buffer(2048), w.DWORD(2048)
        if not k.QueryFullProcessImageNameW(ptr(handle), 0, result, c.byref(length)):
            return False
        root = Path(os.environ["SystemRoot"])
        return Path(result.value) in (
            root / "explorer.exe", root / "System32/ShellHost.exe",
            root / "System32/ApplicationFrameHost.exe",
            root / "SystemApps/ShellExperienceHost_cw5n1h2txyewy/ShellExperienceHost.exe",
            root / "SystemApps/MicrosoftWindows.Client.CBS_cw5n1h2txyewy/ShellHost.exe")
    finally:
        k.CloseHandle(ptr(handle))


def context():
    state = c.c_int()
    hr = shell.SHQueryUserNotificationState(c.byref(state))
    names = ["unknown", "not-present", "busy", "full-screen", "presentation", "accepts", "quiet-time", "app"]
    state_name = names[state.value] if hr == 0 and 0 < state.value < len(names) else "unavailable"
    note(f"SHQueryUserNotificationState hr={hr} {state_name}")
    settings = []
    for hive, path, key in (
        (winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled"),
        (winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "EnableBalloonTips"),
        (winreg.HKEY_LOCAL_MACHINE, r"Software\Policies\Microsoft\Windows\CurrentVersion\PushNotifications",
         "NoToastApplicationNotification"),
    ):
        try:
            with winreg.OpenKey(hive, path, access=winreg.KEY_READ) as item:
                value, data_type = winreg.QueryValueEx(item, key)
                settings.append(f"{key}={value if data_type == winreg.REG_DWORD else 'other'}")
        except FileNotFoundError:
            settings.append(key+"=unset")
        except OSError:
            settings.append(key+"=unavailable")
    note("read-only " + " ".join(settings))
    return state_name


class NotifyId(c.Structure):
    _fields_ = [("size", w.DWORD), ("owner", w.HWND), ("id", w.UINT), ("guid", c.c_byte*16)]


def icon(slot, actor):
    box = w.RECT()
    return (pid(slot.owner) == actor.pid and shell.Shell_NotifyIconGetRect(c.byref(slot), c.byref(box)) == 0
            and box.right > box.left and box.bottom > box.top)


def notification(file, stats, only=None):
    # No guessed offsets. Require a visible title and exact unique path in
    # the same shell window. Never log unrelated notification content.
    roots = []

    @c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def collect(hwnd, _):
        # Server desktop builds can host the notification within the taskbar
        # UIA tree rather than a separate top-level toast. Never click a tray
        # icon or an approximate location: require the full title and path.
        if u.IsWindowVisible(ptr(hwnd)) and kind(hwnd) not in ("Progman", "WorkerW", "CabinetWClass"):
            roots.append(hwnd)
        return True

    if only:
        roots.append(only)
    else:
        u.EnumWindows(collect, 0)
    for hwnd in roots:
        if not u.IsWindowVisible(ptr(hwnd)) or not shell_host(hwnd):
            continue
        stats.add("shell="+kind(hwnd))
        try:
            root = ui.ElementFromHandle(hwnd)
            items = root.FindAll(4, ui.CreateTrueCondition())
            candidates = []
            heading = body = False
            taskbar = kind(hwnd) in ("Shell_TrayWnd", "Shell_SecondaryTrayWnd")
            if taskbar:
                stats.add("tray-tree-examined")
            for n in range(-1, min(512 if taskbar else 220, items.Length)):
                node = root if n == -1 else items.GetElement(n)
                if node.CurrentIsOffscreen or not node.CurrentIsEnabled:
                    continue
                label = (node.CurrentName or "") + "\n" + (node.CurrentHelpText or "")
                if title in label:
                    heading = True
                    stats.add("exact-title")
                if str(file) in label:
                    body = True
                    stats.add("exact-path")
                if title not in label and str(file) not in label:
                    continue
                box = node.CurrentBoundingRectangle
                width, height = box.right-box.left, box.bottom-box.top
                if 50 <= width <= 640 and 10 <= height <= 200:
                    point = ((box.left+box.right)//2, (box.top+box.bottom)//2)
                    candidates.append((width*height, point))
            if not (heading and body):
                continue
            for _, point in sorted(candidates):
                if hit(point, hwnd):
                    return hwnd, point
        except (COMError, OSError, AttributeError):
            stats.add("uia-unavailable")


def hit(point, hwnd):
    target = u.WindowFromPoint(w.POINT(*point))
    return (target and u.GetAncestor(ptr(target), 2) == hwnd and pid(target) == pid(hwnd)
            and u.IsWindowVisible(ptr(hwnd)))


def click(point, hwnd, verified):
    desktop()
    require(hit(point, hwnd) and not any(u.GetAsyncKeyState(key) & 0x8000 for key in (1, 2, 16, 17, 18)),
            "Unexpected input state or obscured action")
    require(u.SetCursorPos(*point), "Cannot approach verified notice")
    time.sleep(.08)
    cursor = w.POINT()
    require(verified() and u.GetCursorPos(c.byref(cursor)) and (cursor.x, cursor.y) == point
            and hit(point, hwnd), "Notice changed before click")
    u.mouse_event(2, 0, 0, 0, 0)
    time.sleep(.065)
    u.mouse_event(4, 0, 0, 0, 0)


def selected(file, observations=None):
    # Observe Explorer's actual view. Never set focus or select an item.
    def record(message):
        if observations is not None and message not in observations and len(observations) < 16:
            observations.add(message)
            note(message)
    try:
        windows = automation.Windows()
        count = windows.Count
        foreground = u.GetForegroundWindow()
        record(f"Shell views={count}, foreground Explorer={kind(foreground)=='CabinetWClass'}")
    except (COMError, AttributeError, OSError, TypeError) as error:
        record("Shell enumeration "+type(error).__name__)
        return
    for i in range(count):
        try:
            browser = windows.Item(i)
            if not browser:
                continue
            hwnd = int(browser.HWND)
            recognized = kind(hwnd) == "CabinetWClass" and shell_host(hwnd)
            visible = bool(u.IsWindowVisible(ptr(hwnd)))
            record(f"Explorer view={i} shell-host={recognized} visible={visible} foreground={foreground==hwnd}")
            if not recognized or not visible:
                continue
            view = browser.Document
            if Path(view.Folder.Self.Path) != file.parent:
                record("Explorer window present, awaiting exact quick-save directory")
                continue
            items = view.SelectedItems()
            n = items.Count
            exact = n == 1 and Path(items.Item(0).Path) == file
            focus = view.FocusedItem
            active = focus is not None and Path(focus.Path) == file
            record(f"Explorer folder confirmed selected={n} exact={exact} focused={active}")
            if exact and active and file.is_file():
                return hwnd
        except (COMError, AttributeError, OSError, TypeError) as error:
            record(f"Shell view={i} {type(error).__name__} code={getattr(error, 'hresult', None)}")


def run(mode):
    route = session / mode
    file = route / ("快存 "+os.environ["GITHUB_RUN_ID"]) / "复拍, 确认 02.png"
    require(not route.exists(), "Fresh quick-save profile required")
    actor = sp.Popen([str(exe), mode], cwd=app, stdin=sp.DEVNULL, stdout=sp.PIPE, stderr=sp.DEVNULL,
                     creationflags=sp.CREATE_NO_WINDOW, text=True, encoding="utf-8", errors="replace")
    events = []

    def receive():
        for raw in actor.stdout:
            if raw.startswith("FP "):
                events.append(raw[3:].strip())
    reader = threading.Thread(target=receive, daemon=True)
    reader.start()

    def event(*prefixes):
        return next((line for line in events if line.startswith(prefixes)), None)

    def wait(check, label, seconds=8):
        deadline = time.monotonic()+seconds
        while time.monotonic() < deadline:
            require(actor.poll() is None and not event("error "), event("error ") or "App exited at "+label)
            value = check()
            if value:
                return value
            time.sleep(.025)
        raise RuntimeError("Timed out waiting for "+label)

    try:
        first = wait(lambda: event("tray ", "no-tray"), "hidden workbench", 12)
        if mode == "native":
            _, hwnd, uid = first.split()
            slot = NotifyId(c.sizeof(NotifyId), int(hwnd), int(uid))
            wait(lambda: icon(slot, actor), "own shell icon")
            note("FlyPin PID, notification HWND, icon ID and Shell_NotifyIconGetRect agree")
            state = context()
        else:
            require(first == "no-tray", "Unexpected tray on fallback")
        (route / "save").touch()
        ready = wait(lambda: event("native accepted", "popup "), "actual QuickWrite")
        require(file.is_file() and file.stat().st_size > 0 and len(list(file.parent.iterdir())) == 2,
                "Expected quick save beside a similar decoy")
        note(f"{mode} " + ("system request accepted" if ready.startswith("native") else "application notice"))
        if ready.startswith("native"):
            stats = set()
            stop = time.monotonic()+8
            notice = None
            while time.monotonic() < stop and not event("shell timeout", "shell hide"):
                notice = notification(file, stats)
                if notice:
                    break
                time.sleep(.07)
            note("notification observations " + (" ".join(sorted(stats)) or "no accessible toast host"))
            if not notice:
                return "limited"
            hwnd, point = notice
            require(not selected(file), "Explorer unexpectedly selected the fixture before notice click")
            click(point, hwnd, lambda: icon(slot, actor) and notification(file, stats, hwnd) == notice
                  and not event("shell timeout", "shell hide"))
            wait(lambda: event("shell click"), "native NIN_BALLOONUSERCLICK", 4)
            require(event("shell show"), "Missing native NIN_BALLOONSHOW")
            result = "native"
        elif mode=="native" and os.getenv("FLYPIN_WAIT_NATIVE")=="1":
            note("LIMITED native delivery unavailable, fallback left untouched")
            return "limited"
        else:
            _, handle, x, y = ready.split()
            hwnd, point = int(handle), (int(x), int(y))

            def current():
                text = c.create_unicode_buffer(120)
                return (actor.poll() is None and pid(hwnd) == actor.pid
                        and u.GetWindowTextW(ptr(hwnd), text, len(text)) and text.value == title)
            wait(lambda: current() and hit(point, hwnd), "own application notice", 1.8)
            time.sleep(.2)
            click(point, hwnd, current)
            wait(lambda: event("button click"), "actual locate button click", 3)
            require(event("button popup closed") and event("button click closed=True reveal-error=False"),
                    "Product did not close its own notice or Explorer launch failed")
            result = "quiet-time" if mode == "native" and state == "quiet-time" else "fallback"
        observations = set()
        window = wait(lambda: selected(file, observations), "Explorer exact selection and focus", 11)
        time.sleep(.2)
        require(selected(file) == window, "Explorer selection changed")
        if result == "quiet-time":
            require(not event("shell "), "Quiet-time delivery also attempted a balloon")
            note("QUIET-TIME single non-activating FlyPin notice; native balloon suppressed, not verified")
        note(f"PASS {result} click -> Explorer exact folder, one selected and focused Chinese path "
             f"with spaces/comma, distinct from decoy, foreground={u.GetForegroundWindow()==window}")
        return result
    finally:
        if route.is_dir():
            (route / "done").touch()
        try:
            actor.wait(timeout=4)
        except sp.TimeoutExpired:
            actor.kill()
            actor.wait(timeout=3)
        reader.join(timeout=1)
        note(mode+" callback trace "+", ".join(row for row in events if row.startswith(
            ("shell ", "native accepted", "button ", "reveal ", "error ", "finished "))))
        require(actor.returncode == 0 and event("finished "), "Quick notice actor did not complete cleanly")


def main():
    global ui, automation
    require(exe.resolve(strict=True) == exe and not (app / "env").exists() and all((app / file).is_file()
            for file in ("FlyPin.Save.dll", "hostfxr.dll", "coreclr.dll")), "Expected clean isolated self-contained build")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    desktop()
    api = comtypes.client.GetModule("UIAutomationCore.dll")
    ui = comtypes.client.CreateObject(api.CUIAutomation, interface=api.IUIAutomation)
    automation = comtypes.client.CreateObject("Shell.Application", dynamic=True)
    mode = os.getenv("FLYPIN_QUICK_NOTICE", "auto")
    require(mode in ("auto", "native", "fallback"), "Unknown notice mode")
    if sys.getwindowsversion().build == 20348:
        require(mode == "native", "Only test the outstanding native balloon")
        state=context()
        if state=="quiet-time" and os.getenv("FLYPIN_WAIT_NATIVE")=="1":
            # New profiles can begin in a shell-imposed quiet period.
            # Do not request any notification until the shell itself permits it.
            until=time.monotonic()+65*60
            while state=="quiet-time" and time.monotonic()<until:
                time.sleep(60)
                desktop()
                state=context()
        if state != "accepts":
            note("LIMITED notifications unavailable. No click or repeat of quiet-time coverage.")
            return 2
    note("starting "+mode)
    result = run("fallback" if mode == "fallback" else "native")
    if result in ("native", "quiet-time") or mode == "fallback":
        return 0
    note("LIMITED native notification not verified; shell acceptance alone is not a visible balloon")
    if result == "limited" and mode == "auto":
        run("fallback")
    return 2


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as error:
        note("FAIL "+(str(error) if isinstance(error, RuntimeError) else type(error).__name__))
        sys.exit(1)

"""F01-14 on a hosted Windows Server 2025 console using only the system Display UI."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import re
import subprocess as sp
import sys
import time


if not (sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit() and sys.argv[1:] in ([], ["--measure"])
        and sys.getwindowsversion().build == 26100 and sys.getwindowsversion().product_type == 3):
    raise RuntimeError("Requires a disposable Windows Server 2025 Actions VM")

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_dpi_arrow as dpi
from windows_dpi_arrow import u, k, win, pid, ptr, note, wait, settle, require

windows = Path(os.environ["SystemRoot"])
settings = windows / "ImmersiveControlPanel" / "SystemSettings.exe"
frame = windows / "System32" / "ApplicationFrameHost.exe"
k.OpenProcess.restype = ptr
shell = c.WinDLL("shell32")
shell.ShellExecuteW.restype = c.c_ssize_t


class Unavailable(Exception):
    """A preflight condition was not met, before any scale change."""


def verify(condition, reason):
    if not condition:
        raise Unavailable(reason)


def image(process):
    handle = k.OpenProcess(0x1000, False, process)  # PROCESS_QUERY_LIMITED_INFORMATION
    if handle:
        try:
            text, size = c.create_unicode_buffer(1024), w.DWORD(1024)
            if k.QueryFullProcessImageNameW(ptr(handle), 0, text, c.byref(size)):
                return Path(text.value)
        finally:
            k.CloseHandle(ptr(handle))


def probe():
    # New, hidden PMv2 window each time. A surviving process's system DPI
    # can be stale after an interactive scaling change.
    hwnd = u.CreateWindowExW(0x08000000, "STATIC", "FlyPin DPI probe", 0x80000000,
                             40, 40, 8, 8, None, None, k.GetModuleHandleW(None), None)
    require(hwnd, "Cannot create DPI probe")
    try:
        value = u.GetDpiForWindow(ptr(hwnd))
        require(value > 0, "DPI probe unavailable")
        return value
    finally:
        u.DestroyWindow(ptr(hwnd))


def console():
    win.desktop()
    require(u.GetSystemMetrics(80) == 1 and not u.GetSystemMetrics(0x1000)
            and not u.GetSystemMetrics(0x2001), "One local console display required")


def clean(value):
    return " ".join((value or "").replace("\u200e", "").replace("\u200f", "").casefold().split())


def percent(value):
    match = re.fullmatch(r"(\d{2,3})\s*%\s*(?:\(recommended\)|[（(]推荐[）)])?", clean(value))
    return int(match[1]) if match else None


def controls(ui, element, kind):
    result = element.FindAll(4, ui.CreatePropertyCondition(30003, kind))  # Descendants, ControlType
    return [result.GetElement(i) for i in range(result.Length)]


def display_control(item, scale):
    # Windows 11 split rows can expose an accessibility label on the
    # container instead of using the ComboBox's name directly.
    labels = ("scale", "缩放", "change the size of text, apps, and other items",
              "更改文本、应用等项目的大小") if scale else ("display resolution", "显示分辨率")
    name = clean(item.CurrentName)
    aid = clean(item.CurrentAutomationId)
    ids = ("scale", "dpi") if scale else ("resolution",)
    return (name in labels or any(name.startswith(label + ", ") for label in labels)
            or aid.startswith("systemsettings_display_") and any(token in aid for token in ids))


class Display:
    def __init__(self):
        import comtypes.client
        from comtypes import COMError
        self.error = COMError
        self.api = comtypes.client.GetModule("UIAutomationCore.dll")
        self.ui = comtypes.client.CreateObject(self.api.CUIAutomation, interface=self.api.IUIAutomation)
        self.hwnd = self.owner = None
        self.report = None

    def describe(self, text):
        if self.report != text:
            note("F01-14 UIA " + text)
            self.report = text

    def locate(self):
        hwnd = u.GetForegroundWindow()
        if not hwnd or image(pid(hwnd)) not in (settings, frame):
            self.describe("no foreground Windows Settings host")
            return
        title = c.create_unicode_buffer(128)
        u.GetWindowTextW(ptr(hwnd), title, len(title))
        if clean(title.value) not in ("settings", "设置", "display - settings", "显示 - 设置"):
            self.describe("unrecognized Settings window")
            return
        root = self.ui.ElementFromHandle(hwnd)
        if root.CurrentProcessId != pid(hwnd):
            return
        boxes = controls(self.ui, root, 50003)  # ComboBox
        boxes = [b for b in boxes if image(b.CurrentProcessId) == settings]
        scales = [b for b in boxes if display_control(b, True)]
        resolutions = [b for b in boxes if display_control(b, False)]
        enabled = len(scales) == 1 and scales[0].CurrentIsEnabled and not scales[0].CurrentIsOffscreen
        self.describe(f"Settings boxes={len(boxes)} scale={len(scales)} resolution={len(resolutions)} "
                      f"scaleAvailable={bool(enabled)}")
        if (not enabled or len(resolutions) != 1
                or scales[0].CurrentProcessId != resolutions[0].CurrentProcessId):
            return
        self.hwnd, self.owner = hwnd, scales[0].CurrentProcessId
        return scales[0]

    def retry(self, action, reason, seconds=6):
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            try:
                value = action()
                if value:
                    return value
            except self.error:
                pass  # The Settings visual tree can reload during a DPI transition.
            settle(.15)
        raise Unavailable(reason)

    def open(self):
        console()
        verify(shell.ShellExecuteW(None, "open", "ms-settings:display", None, None, 1) > 32,
               "System Display settings URI unavailable")
        return self.retry(self.locate, "Unique enabled scale field on the Windows Display page unavailable", 10)

    def pattern(self, item, ident, interface):
        handle = item.GetCurrentPattern(ident)
        verify(handle, "Required Settings accessibility pattern unavailable")
        return handle.QueryInterface(interface)

    def guard(self, combo):
        console()
        verify(u.GetForegroundWindow() == self.hwnd and image(pid(self.hwnd)) in (settings, frame)
               and combo.CurrentProcessId == self.owner and image(self.owner) == settings
               and display_control(combo, True) and combo.CurrentIsEnabled,
               "Windows Display scale field lost its verified owner")

    def options(self, combo):
        self.guard(combo)
        expand = self.pattern(combo, 10005, self.api.IUIAutomationExpandCollapsePattern)
        if expand.CurrentExpandCollapseState == 0:
            expand.Expand()
        def rows():
            self.guard(combo)
            if expand.CurrentExpandCollapseState != 1:
                return
            items = controls(self.ui, combo, 50007)  # ListItem
            found = {}
            for item in items:
                level = percent(item.CurrentName)
                if level not in (100, 125):
                    continue
                verify(level not in found and item.CurrentProcessId == self.owner and item.CurrentIsEnabled
                       and not item.CurrentIsOffscreen, "Ambiguous or unavailable scale option")
                pattern = self.pattern(item, 10010, self.api.IUIAutomationSelectionItemPattern)
                container = pattern.CurrentSelectionContainer
                verify(container and self.ui.CompareElements(container, combo),
                       "Percentage is not an item in the verified Display scale control")
                found[level] = pattern
            self.describe(f"scale rows={len(items)} verified={sorted(found)}")
            if len(found) == 2:
                return found
        return self.retry(rows, "Cannot verify both 100% and 125% as enabled Scale items")

    def apply(self, combo, items, before, after):
        self.guard(combo)
        verify(items[before].CurrentIsSelected and not items[after].CurrentIsSelected,
               "Unexpected starting selection in Display settings")
        note(f"F01-14 verified Scale {before}% -> {after}% via SelectionItem.Select")
        items[after].Select()

    def confirm(self, level):
        def selected():
            combo = self.locate()
            if not combo:
                return
            selection = self.pattern(combo, 10001, self.api.IUIAutomationSelectionPattern)
            chosen = selection.GetCurrentSelection()
            if chosen.Length != 1:
                return
            item = chosen.GetElement(0)
            return (item.CurrentProcessId == self.owner and percent(item.CurrentName) == level
                    and probe() == (120 if level == 125 else 96))
        self.retry(selected, "Display selection and live window DPI did not agree", 8)
        note(f"F01-14 Settings selected={level}% verified windowDPI={probe()}")

    def restore(self):
        for attempt in range(3):
            try:
                combo = self.open()
                items = self.options(combo)
                if items[125].CurrentIsSelected:
                    self.apply(combo, items, 125, 100)
                self.confirm(100)
                return
            except (Unavailable, self.error):
                note(f"F01-14 100% readback pending attempt={attempt+1} windowDPI={probe()}")
                settle(.45)
        raise RuntimeError("Could not verify restored 100% Windows Display scale")


def exercise(mode):
    ui = Display()
    try:
        combo = ui.open()
        items = ui.options(combo)
        verify(items[100].CurrentIsSelected and not items[125].CurrentIsSelected and probe() == 96,
               "Original Scale was not exactly 100% with a 96 DPI window")
        ui.confirm(100)
        verify(dpi.matches(mode), "Desktop mode changed during scale preflight")
    except (Unavailable, ui.error) as error:
        reason = str(error) if isinstance(error, Unavailable) else "Missing required UIA pattern"
        note("SKIP F01-14 125% " + reason)
        return False
    try:
        ui.apply(combo, items, 100, 125)
        ui.confirm(125)
        require(dpi.matches(mode) and probe() == 120, "Expected a live 120 DPI desktop")
        result = sp.run([sys.executable, "-I", "-B", "-X", "utf8", str(Path(__file__).resolve()), "--measure"],
                        stdin=sp.DEVNULL, timeout=130)
        require(result.returncode == 0, f"125% worker exit={result.returncode}")
        require(dpi.matches(mode) and probe() == 120, "Scale or mode changed during the test")
    finally:
        ui.restore()
    return True


def controller():
    original = dpi.current()
    verify(dpi.matches(original) and probe() == 96, "Need an initially stable 96 DPI hosted desktop")
    exe = win.publish / "FlyPin.Save.exe"
    require(exe.resolve(strict=True) == exe and not (win.publish / "env").exists()
            and all((win.publish / n).is_file() for n in ("FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Expected a fresh isolated WindowsInputObserver build")
    mode = dpi.choose(original, dpi.listed())
    if not mode:
        return
    # A larger listed mode may be needed to expose 125% in the Settings
    # dropdown. There are no input trials at the original 96 DPI.
    require(dpi.matches(original), "Unexpected mode change during preflight")
    switching = mode.key != original.key
    dpi.worker.mkdir()
    try:
        if switching:
            require(dpi.change(mode, test=False) == 0, "Temporary mode rejected")
            wait(lambda: dpi.matches(mode), "temporary display geometry")
            settle(.8)
        verify(dpi.matches(mode) and probe() == 96, "Mode switch changed initial scaling")
        note(f"F01-14 Settings preflight at {mode} actualDPI=96")
        measured = exercise(mode)
    finally:
        if switching:
            dpi.restore(original)
        require(dpi.matches(original) and probe() == 96, "Original mode and window DPI not restored")
        note("F01-14 verified original resolution and 96 DPI after cleanup")
    if measured:
        note("PASS F01-14 Windows Settings 125% and 120 DPI, WASD, source pixels, lens and HEX")


def run_worker():
    require(probe() == 120, "Child process did not inherit real 125% scaling")
    scenario = dpi.scenario

    def checked(origin, back, sw, sh, command):
        require(u.GetDpiForWindow(ptr(origin)) == 120, "Source must have real 120 DPI before any F1")
        # The shared scenario verifies each picker matches its source DPI.
        scenario(origin, back, sw, sh, command)

    dpi.scenario = checked
    dpi.run_worker()


def main():
    require(c.sizeof(dpi.Mode) == 220 and dpi.Mode.width.offset == 172, "Unexpected DEVMODEW layout")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    require(u.AreDpiAwarenessContextsEqual(ptr(u.GetThreadDpiAwarenessContext()), ptr(-4)),
            "Per-monitor v2 awareness required")
    if u.GetSystemMetrics(0x1000) or u.GetSystemMetrics(0x2001):
        require(not dpi.measure, "Worker no longer owns the local console")
        note("SKIP F01-14 125% Settings unavailable on a remote session")
        return
    console()
    if dpi.measure:
        run_worker()
    else:
        controller()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        detail = str(error) if isinstance(error, (RuntimeError, Unavailable)) else type(error).__name__
        note(f"FAIL F01-14 125% worker={dpi.measure} {detail}")
        sys.exit(1)

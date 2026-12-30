"""Real shell and nested capture cases for an isolated GitHub-hosted Windows VM.

Publish with WindowsTrayObserver.targets into RUNNER_TEMP/flypin-tray-publish.
Upload only flypin-tray-proof/checks.txt. Read only our process's clipboard data.
"""
import base64
import ctypes as c
from ctypes import wintypes as w
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import threading

if not (sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit()):
    raise RuntimeError("Only hosted Windows Actions VMs are supported")

root = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
session = root / "flypin-tray-session"
session.mkdir()
publish = root / "flypin-tray-publish"
proof = root / "flypin-tray-proof"
proof.mkdir()
# The original helper creates its own output folder on import. Give this
# entry point a separate root even if a previous input test ran on this VM.
os.environ["RUNNER_TEMP"] = str(session)
sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win
from windows_classic_input import (u, g, k, ptr, require, note, wait, settle, stage, focus, press, events,
                                   pid, picker_title, x, y, width, height)
os.environ["RUNNER_TEMP"] = str(root)
win.log = proof / "checks.txt"


def state(depth=0, **expected):
    rows = [line for line in events() if line.startswith(f"layer={depth} ")]
    if rows:
        fields = dict(part.split("=") for part in rows[-1].split())
        if all(fields.get(key) == value for key, value in expected.items()):
            return fields


def coords(data, key):
    return tuple(map(int, data[key].split(",")))


def move(host, sw, sh, px, py):
    focus(host)
    require(u.WindowFromPoint(w.POINT(px, py)) == host, "Target lies outside picker")
    u.mouse_event(0x8001, ((px*2+1)*32768)//sw, ((py*2+1)*32768)//sh, 0, 0)
    settle(.055)
    point = w.POINT()
    require(u.GetCursorPos(c.byref(point)) and (point.x, point.y) == (px, py)
            and u.WindowFromPoint(point) == host, "Pointer missed picker target")


def drag(host, sw, sh, start, end, first=False):
    from_event = len(events())
    if first:
        require(start == (x,y), "Unexpected initial selection origin")
        win.approach_picker(host, lambda i: move(host, sw, sh, x+width*i//12, y+height*i//12))
    else:
        move(host, sw, sh, *start)
        wait(lambda: [s for s in events() if s.startswith("hover ")][-1:] == [f"hover {start[0]},{start[1]}"],
             "drag starting pixel")
    focus(host)
    u.mouse_event(2, 0, 0, 0, 0)
    try:
        if first:
            wait(lambda: any(s.startswith("pressed anchor=True ") for s in events()[from_event:]), "drag anchor")
        else:
            settle(.1)
        require(u.GetAsyncKeyState(1) & 0x8000, "Missing left button press")
        for i in range(1, 13):
            move(host, sw, sh, *(a + (b-a)*i//12 for a, b in zip(start, end)))
    finally:
        u.mouse_event(4, 0, 0, 0, 0)


class Cursor(c.Structure):
    _fields_ = [("size", w.DWORD), ("flags", w.DWORD), ("handle", ptr), ("at", w.POINT)]


class Icon(c.Structure):
    _fields_ = [("icon", w.BOOL), ("x", w.DWORD), ("y", w.DWORD), ("mask", ptr), ("color", ptr)]


class Bitmap(c.Structure):
    _fields_ = [("kind", w.LONG), ("width", w.LONG), ("height", w.LONG), ("stride", w.LONG),
                ("planes", w.WORD), ("bits", w.WORD), ("data", ptr)]


def cursor_samples(target):
    """Independent Win32 reference. Opaque glyph pixels agree on black and white."""
    cursor = Cursor(c.sizeof(Cursor))
    require(u.GetCursorInfo(c.byref(cursor)) and cursor.flags & 1 and cursor.handle
            and (cursor.at.x, cursor.at.y) == target, "No visible cursor on the hovered button")
    info, bitmap = Icon(), Bitmap()
    require(u.GetIconInfo(ptr(cursor.handle), c.byref(info)), "Cursor hotspot unavailable")
    g.CreateCompatibleDC.restype = g.CreateBitmap.restype = g.SelectObject.restype = ptr
    dc = g.CreateCompatibleDC(None)
    surface = old = None
    try:
        require(dc and g.GetObjectW(ptr(info.color or info.mask), c.sizeof(bitmap), c.byref(bitmap)),
                "Cursor geometry unavailable")
        cw, ch = bitmap.width, bitmap.height if info.color else bitmap.height//2
        require(0 < cw <= 256 and 0 < ch <= 256, "Unexpected cursor size")
        surface = g.CreateBitmap(cw, ch, 1, 32, None)
        old = g.SelectObject(ptr(dc), ptr(surface))
        require(surface and old, "Cannot prepare cursor reference")

        def stamp(fill):
            require(g.PatBlt(ptr(dc), 0, 0, cw, ch, fill) and
                    u.DrawIconEx(ptr(dc), 0, 0, ptr(cursor.handle), cw, ch, 0, None, 3), "Cursor render failed")
            g.GdiFlush()
            return {(target[0]-info.x+i, target[1]-info.y+j): g.GetPixel(ptr(dc), i, j)
                    for i in range(cw) for j in range(ch)}

        dark, light = stamp(0x42), stamp(0xFF0062)
        samples = {p: (v & 255, v >> 8 & 255, v >> 16 & 255) for p, v in dark.items()
                   if 0 <= v <= 0xffffff and v == light[p]}
        require(len(samples) > 12 and len(set(samples.values())) > 1, "No distinctive opaque cursor pixels")
        return samples
    finally:
        if old:
            g.SelectObject(ptr(dc), ptr(old))
        for item in (surface, info.color, info.mask):
            if item:
                g.DeleteObject(ptr(item))
        if dc:
            g.DeleteDC(ptr(dc))


def read_nested(before, sw, sh):
    from PIL import Image, BmpImagePlugin

    def read():
        if (u.GetClipboardSequenceNumber() == before or pid(u.GetClipboardOwner()) != win.process.pid
                or not u.OpenClipboard(None)):
            return None
        try:
            require(pid(u.GetClipboardOwner()) == win.process.pid, "Unexpected clipboard owner")
            for fmt in (u.RegisterClipboardFormatW("PNG"), 17, 8):
                if not fmt or not u.IsClipboardFormatAvailable(fmt):
                    continue
                handle = u.GetClipboardData(fmt)
                if not handle:
                    continue
                length = k.GlobalSize(ptr(handle))
                require(0 < length < sw*sh*8 + 65536, "Unexpected bitmap size")
                address = k.GlobalLock(ptr(handle))
                require(address, "Cannot map nested bitmap")
                try:
                    return fmt, c.string_at(address, length)
                finally:
                    k.GlobalUnlock(ptr(handle))
        finally:
            u.CloseClipboard()

    fmt, raw = wait(read, "FlyPin-owned nested clipboard image")
    with io.BytesIO(raw) as data:
        im = BmpImagePlugin.DibImageFile(data) if fmt in (17, 8) else Image.open(data, formats=["PNG"])
        require(im.size == (sw, sh), f"Nested image bounds {im.size} do not match parent")
        return im.convert("RGB")


def check_pixels(image, layout, samples):
    # The parent draws an eight-pixel vermilion arrow across both upper quadrants.
    require(all(image.getpixel((x+60+360*(i%2), y+36+168*(i//2))) == color
                for i, color in enumerate(win.colors)), "Parent selection background changed")
    arrow = sum(image.getpixel((col, y+90)) == (216, 74, 47) for col in range(x+100, x+380))
    require(arrow >= 270, f"Missing arrow shaft {arrow}/280")
    # Check the deposited image itself. Both the toolbar and caption must
    # contain the correct solid surface and contrasting glyphs inside it.
    counts = []
    for key in ("bar", "tip"):
        left, top, right, bottom = coords(layout, key)
        require(0 <= left < right <= image.width and 0 <= top < bottom <= image.height, "Overlay out of bounds")
        area = image.crop((left+4, top+4, right-4, bottom-4))
        pixels = list(area.getdata())
        palette = [(243, 248, 246), (7, 29, 32)]
        bg = max(palette, key=pixels.count)
        solid = pixels.count(bg)
        glyphs = sum(sum(rgb) < 300 if bg == palette[0] else sum(rgb) > 540 for rgb in pixels)
        counts.append(f"{key}={solid}/{glyphs}")
        require(solid >= len(pixels)*.4 and glyphs >= (130 if key == "bar" else 20),
                f"Missing {key} background or text, solid={solid} glyphs={glyphs}")
    hits = sum(image.getpixel(point) == color for point, color in samples.items())
    require(hits >= len(samples)*.96, f"Missing or displaced system pointer {hits}/{len(samples)}")
    note(f"PASS F01-33 F1 twice, source {image.width}x{image.height}, arrow={arrow}/280 " +
         " ".join(counts) + f" cursor={hits}/{len(samples)}")


def nested(host, origin, sw, sh, before, layout):
    move(host, sw, sh, *coords(layout, "arrow"))
    u.mouse_event(2, 0, 0, 0, 0)
    u.mouse_event(4, 0, 0, 0, 0)
    wait(lambda: state(drawing="True"), "arrow button selected")
    drag(host, sw, sh, (x+65, y+90), (x+415, y+90))
    wait(lambda: state(marked="True"), "arrow committed")
    target = coords(layout, "save")
    move(host, sw, sh, *target)
    wait(lambda: "tip" in (state(marked="True", cursor="True") or {}), "hovering save displays caption")
    settle(.35)
    layout = state(marked="True", cursor="True")
    require(layout and "tip" in layout, "Hover caption did not stay visible")
    samples = cursor_samples(target)
    press(host, 0x70)
    wait(lambda: stage(picker_title + " · 第 1 层") == host and state(1), "second F1 in same selector")
    press(host, ord("A"), ctrl=True)
    wait(lambda: state(1, rect=f"0,0,{sw},{sh}"), "entire nested frame selected")
    press(host, 0x0D)
    wait(lambda: stage(None) and u.GetForegroundWindow() == origin, "source focus after nested copy")
    check_pixels(read_nested(before, sw, sh), layout, samples)


class NotifyId(c.Structure):
    _fields_ = [("size", w.DWORD), ("hwnd", ptr), ("id", w.UINT), ("guid", c.c_byte * 16)]


def address():
    found = [s.split() for s in events() if s.startswith("tray ")]
    if not found:
        return None
    _, hwnd, uid = found[-1]
    require(pid(int(hwnd)) == win.process.pid, "Tray callback belongs to a different process")
    return NotifyId(c.sizeof(NotifyId), int(hwnd), int(uid))


def icon_point():
    slot = address()
    require(slot, "Missing tray address")
    box = w.RECT()
    result = c.WinDLL("shell32").Shell_NotifyIconGetRect(c.byref(slot), c.byref(box))
    require(result == 0, f"Tray icon unavailable or in shell overflow, HRESULT={result:#x}")
    require(4 <= box.right-box.left <= 96 and 4 <= box.bottom-box.top <= 96, "Unexpected tray rectangle")
    return (box.left+box.right)//2, (box.top+box.bottom)//2


def tray_host(point):
    # GetShellWindow identifies Explorer's desktop, not the taskbar HWND.
    # Validate the actual hit and restrict accessibility lookup to its root.
    shell = pid(u.GetShellWindow())
    hit = u.WindowFromPoint(w.POINT(*point))
    u.GetAncestor.restype = ptr
    host = u.GetAncestor(ptr(hit), 2)  # GA_ROOT
    kind = c.create_unicode_buffer(80)
    require(shell and host and pid(hit) == pid(host) == shell and
            u.GetClassNameW(ptr(host), kind, len(kind)) and kind.value in
            ("Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
             "TopLevelWindowForOverflowXamlIsland"), "Icon is not exposed in an Explorer tray host")
    return host, shell


def automation(body):
    # The child Windows PowerShell process does not inherit Python's DPI
    # context. UIA and Shell_NotifyIconGetRect must agree on physical pixels.
    command = """
$ErrorActionPreference = 'Stop'
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class FlyPinDpi {
    [DllImport("user32.dll")]
    public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
'@
if ([FlyPinDpi]::SetThreadDpiAwarenessContext([IntPtr](-4)) -eq [IntPtr]::Zero) {exit 6}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
$tree = [Windows.Automation.TreeScope]
$element = [Windows.Automation.AutomationElement]
""" + body
    shell = Path(os.environ["SystemRoot"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
    encoded = base64.b64encode(command.encode("utf-16-le")).decode("ascii")
    with sp.Popen([str(shell), "-NoProfile", "-NonInteractive", "-EncodedCommand", encoded],
                  creationflags=sp.CREATE_NO_WINDOW, stdout=sp.PIPE, stderr=sp.DEVNULL) as helper:
        try:
            wait(lambda: helper.poll() is not None, "Windows accessibility query", 12)
            detail = helper.stdout.read().decode("ascii", errors="replace").strip()
            require(helper.returncode == 0,
                    f"No unique accessible FlyPin control, exit {helper.returncode} {detail[:170]}")
            return detail
        finally:
            if helper.poll() is None:
                helper.kill()


def check_icon():
    point = icon_point()
    host, shell = tray_host(point)
    data = automation(f"""
$p = [Windows.Point]::new({point[0]}, {point[1]})
$name = 'FlyPin · 截图与复拍'
$root = $element::FromHandle([IntPtr]{host})
if ($root.Current.ProcessId -ne {shell}) {{exit 2}}
function Test-FlyPinIcon($candidate) {{
    $v = $candidate.Current
    return ($v.ProcessId -eq {shell} -and $v.Name -ceq $name -and $v.IsEnabled -and
            !$v.IsOffscreen -and $v.BoundingRectangle.Contains($p))
}}
$e = $element::FromPoint($p)
$inside = $null -ne $e -and $e.Current.ProcessId -eq {shell}
for ($i=0; $i -lt 12 -and $null -ne $e; $i++) {{
    if ($e.Current.ProcessId -ne {shell} -or $e.Equals($root)) {{break}}
    if (Test-FlyPinIcon $e) {{
        Write-Output 'FlyPin hit'
        exit 0
    }}
    $e = [Windows.Automation.TreeWalker]::RawViewWalker.GetParent($e)
}}
# FromPoint can stop at the XAML host rather than the actual icon.
# Query just our exact name under that taskbar and require one live hit.
$filter = [Windows.Automation.PropertyCondition]::new($element::NameProperty, $name)
$items = $root.FindAll($tree::Descendants, $filter)
$matchesAtPoint = @($items | Where-Object {{ Test-FlyPinIcon $_ }})
if ($matchesAtPoint.Count -eq 1) {{
    Write-Output 'FlyPin descendant'
    exit 0
}}
Write-Output "hitShell=$inside depth=$i exactName=$($items.Count) atPoint=$($matchesAtPoint.Count)"
exit 3
""")
    require(data in ("FlyPin hit", "FlyPin descendant") and icon_point() == point and
            tray_host(point) == (host, shell), "Accessibility did not confirm a stable FlyPin icon")
    note(f"Shell callback and physical tray hit agree with UIA {data}")
    return point


def menu_point():
    # The menu can be a native popup or an Avalonia popup. Search only
    # FlyPin's displayed top-level HWNDs using the exact localized command.
    handles = [h for h, _ in win.visible()]
    require(handles, "No visible FlyPin menu")
    data = automation(f"""
$hits = @()
foreach ($h in @({','.join(map(str, handles))})) {{
    $top = $element::FromHandle([IntPtr]$h)
    if ($top.Current.ProcessId -ne {win.process.pid}) {{exit 4}}
    foreach ($e in $top.FindAll($tree::Descendants,[Windows.Automation.Condition]::TrueCondition)) {{
        $v = $e.Current
        if ($v.ProcessId -eq {win.process.pid} -and $v.Name -match '^截图并复制(\\s|$)' -and
            $v.IsEnabled -and !$v.IsOffscreen -and $v.BoundingRectangle.Width -gt 0 -and
            $v.BoundingRectangle.Height -gt 0) {{
            $r = $v.BoundingRectangle
            $hits += ('{{0}},{{1}}' -f [int]($r.X+$r.Width/2),[int]($r.Y+$r.Height/2))
        }}
    }}
}}
if (($hits | Select-Object -Unique | Measure-Object).Count -ne 1) {{exit 5}}
Write-Output $hits[0]
""")
    point = tuple(map(int, data.split(",")))
    require(len(point) == 2 and pid(u.WindowFromPoint(w.POINT(*point))) == win.process.pid,
            "Direct-copy item does not hit the FlyPin menu")
    return point


def click(point, expected_pid, right=False, icon=False):
    win.desktop()
    require(u.SetCursorPos(*point), "Cannot position pointer on tray control")
    settle(.12)
    current = w.POINT()
    require(u.GetCursorPos(c.byref(current)) and (current.x, current.y) == point and
            pid(u.WindowFromPoint(current)) == expected_pid and
            (not icon or (icon_point() == point and tray_host(point)[1] == expected_pid)),
            "Tray target moved, refusing click")
    u.mouse_event(8 if right else 2, 0, 0, 0, 0)
    u.mouse_event(16 if right else 4, 0, 0, 0, 0)


def selector(start):
    host = wait(lambda: stage(picker_title), "only the picker has foreground focus", 14)
    wait(lambda: any(s.startswith("ready ") for s in events()[start:]), "active measured picker")
    require("editor-opened" not in events(), "An editor appeared before capture")
    return host


def release(host, sw, sh, before, text):
    drag(host, sw, sh, (x, y), (x+width, y+height), first=True)
    layout = wait(lambda: state(rect=f"{x},{y},{width},{height}", text=str(text)), "selected area and toolbar")
    settle(.25)
    require(stage(picker_title) == host and u.GetClipboardSequenceNumber() == before,
            "Ordinary mouse-up must retain the same selection without copying")
    return layout


def cancel(host, origin, before):
    press(host, 0x1b)
    wait(lambda: stage(None) and u.GetForegroundWindow() == origin, "one Esc returns to the original source")
    settle(.3)
    require(stage(None) and u.GetClipboardSequenceNumber() == before and u.GetForegroundWindow() == origin,
            "Esc changed clipboard, lost focus or showed a document")


def tray_actions(origin, back, sw, sh, route, before):
    # Uncover just the taskbar strip. The validation crop stays strictly
    # within the synthetic source. No UI outside the target icon is clicked.
    area = w.RECT()
    require(u.SystemParametersInfoW(48, 0, c.byref(area), 0) and area.left == area.top == 0
            and area.right == sw and y + height + 32 < area.bottom < sh, "Expected a bottom taskbar")
    for window, pad in ((back, 0), (origin, 32)):
        require(u.SetWindowPos(ptr(window), None, pad, pad, sw-2*pad, area.bottom-2*pad, 0x14),
                "Cannot uncover taskbar")
    settle(.25)
    focus(origin)
    point = check_icon()
    require(u.GetForegroundWindow() == origin and stage(None), "Unexpected foreground change")
    start = len(events())
    click(point, pid(u.GetShellWindow()), icon=True)
    host = selector(start)
    release(host, sw, sh, before, route == "legacy")
    cancel(host, origin, before)
    note(f"PASS F10-05 {route} actual tray click, retained toolbar and one Esc restored source")
    note(f"PASS F10-01 {route} cold start, F1 and clickable tray without showing an editor")
    if route != "fresh":
        return
    point = check_icon()
    focus(origin)
    start = len(events())
    click(point, pid(u.GetShellWindow()), right=True, icon=True)
    wait(lambda: win.visible(), "FlyPin-owned menu")
    settle(.25)
    click(menu_point(), win.process.pid)
    host = selector(start)
    drag(host, sw, sh, (x, y), (x+width, y+height), first=True)
    wait(lambda: stage(None) and u.GetForegroundWindow() == origin, "menu direct-copy restored source")
    require(not any(s.startswith("toolbar ") for s in events()[start:]), "Direct mode displayed a toolbar")
    win.image_check(before, "menu direct")
    note("PASS F01-02 left click retains toolbar, tray menu direct copy returns exact pixels and source focus")


def scenario(origin, back, sw, sh, route):
    before = u.GetClipboardSequenceNumber()
    require(u.GetForegroundWindow() == origin and pid(origin) == os.getpid(), "Inactive fixture at launch")
    scratch = session / route
    app = shutil.copytree(publish, scratch / "app")
    legacy = app / "env/data/settings.xml"
    if route == "legacy":
        legacy.parent.mkdir(parents=True)
        legacy.write_text("<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F1</CaptureKey>"
                          "<CaptureTextButtons>true</CaptureTextButtons></Preferences>", encoding="utf-8")
    env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC") if key in os.environ}
    env.update(TEMP=str(scratch), TMP=str(scratch), USERPROFILE=str(scratch), LOCALAPPDATA=str(scratch),
               APPDATA=str(scratch), PATH=str(Path(env["SystemRoot"]) / "System32"), DOTNET_EnableDiagnostics="0",
               FLYPIN_INPUT_OBSERVE="1", FLYPIN_TRAY_OBSERVE="1")
    proc = win.process = sp.Popen([str(app / "FlyPin.Save.exe")], cwd=app, env=env, stdin=sp.DEVNULL,
                                  stdout=sp.DEVNULL, stderr=sp.DEVNULL)
    proc.folder = app
    try:
        def idle():
            require(stage(None) and u.GetForegroundWindow() == origin and "editor-opened" not in events(),
                    "Cold startup disturbed source or briefly opened an editor")
        wait(lambda: (idle(), "resident" in events())[1], "resident startup", 12)
        settle(.35, idle)
        note(f"{route} resident startup kept source active")
        for px, py in ((0, 0), (sw-1, 0), (0, sh-1), (sw-1, sh-1), (x, y), (x+width, y+height)):
            expected = origin if 32 <= px < sw-32 and 32 <= py < sh-32 else back
            require(u.WindowFromPoint(w.POINT(px, py)) == expected, "Synthetic source obscured before F1")
        start = len(events())
        press(origin, 0x70)
        host = selector(start)
        if route == "nested":
            nested(host, origin, sw, sh, before, release(host, sw, sh, before, False))
        else:
            wait(lambda: state(text=str(route == "legacy")), "expected toolbar preference after cold start")
            cancel(host, origin, before)
            note(f"{route} F1 first visible window was the picker, text buttons={route == 'legacy'}")
            wait(address, "tray callback address", 3)
            note(f"{route} FlyPin tray address belongs to the resident process")
            tray_actions(origin, back, sw, sh, route, before)
        require("editor-opened" not in events(), "Unexpected editor during tray or nested flow")
    except Exception:
        for line in events():
            if not line.startswith(("tray ", "hover ")):
                note(f"{route} observer {line}")
        raise
    finally:
        if proc.poll() is None:
            proc.terminate()
        proc.wait(timeout=5)
        win.process = None


def main():
    require(publish.resolve(strict=True) == publish and not (publish / "env").exists() and
            all((publish / f).is_file() for f in ("FlyPin.Save.exe", "FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Fresh self-contained tray observer build required")
    routes = sys.argv[1:] or ["nested", "fresh", "legacy"]
    require(set(routes) <= {"nested", "fresh", "legacy"} and len(routes) == len(set(routes)), "Unknown route")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    win.desktop()
    sw, sh = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    require(u.GetSystemMetrics(80) == 1 and sw >= 800 and sh >= 600, "Single interactive test monitor required")
    note(f"WinSta0/Default {sw}x{sh} only synthetic fixtures, no screenshots retained")
    win.scenario = scenario
    failed = []
    for route in routes:
        watchdog = threading.Timer(70, win.abort, args=(route,))
        watchdog.daemon = True
        watchdog.start()
        try:
            win.windows(sw, sh, route)
        except Exception as error:
            failed.append(route)
            note(f"FAIL {route} {error}")
        finally:
            watchdog.cancel()
    require(not failed, "Unverified " + ", ".join(failed))
    note("PASS")


if __name__ == "__main__":
    main()

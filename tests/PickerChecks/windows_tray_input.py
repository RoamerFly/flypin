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
normal_source = sys.argv[1:2] == ["--normal-popups"]
normal_backdrop = normal_source or sys.argv[1:2] == ["--normal-backdrop"]


def state(depth=0, since=0, **expected):
    rows = [line for line in events()[since:] if line.startswith(f"layer={depth} ")]
    if rows:
        fields = dict(part.split("=") for part in rows[-1].split())
        if all(fields.get(key) == value for key, value in expected.items()):
            return fields


def coords(data, key):
    return tuple(map(int, data[key].split(",")))


def move(host, sw, sh, px, py, foreground=None):
    focus(foreground or host)
    require(u.WindowFromPoint(w.POINT(px, py)) == host, "Target lies outside picker")
    u.mouse_event(0x8001, ((px*2+1)*32768)//sw, ((py*2+1)*32768)//sh, 0, 0)
    settle(.055)
    point = w.POINT()
    require(u.GetCursorPos(c.byref(point)) and (point.x, point.y) == (px, py)
            and u.WindowFromPoint(point) == host, "Pointer missed picker target")


def drag(host, sw, sh, start, end, first=False, foreground=None):
    from_event = len(events())
    owner = foreground or host
    if first:
        require(start == (x,y), "Unexpected initial selection origin")
        win.approach_picker(owner, lambda i: move(host, sw, sh, x+width*i//12, y+height*i//12, owner))
    else:
        move(host, sw, sh, *start, foreground=owner)
        wait(lambda: [s for s in events() if s.startswith("hover ")][-1:] == [f"hover {start[0]},{start[1]}"],
             "drag starting pixel")
    focus(owner)
    require(u.WindowFromPoint(w.POINT(*start)) == host and pid(host) == win.process.pid,
            "Picker no longer owns the drag point")
    u.mouse_event(2, 0, 0, 0, 0)
    try:
        if first:
            wait(lambda: any(s.startswith("pressed anchor=True ") for s in events()[from_event:]), "drag anchor")
        else:
            settle(.1)
        require(u.GetAsyncKeyState(1) & 0x8000, "Missing left button press")
        for i in range(1, 13):
            move(host, sw, sh, *(a + (b-a)*i//12 for a, b in zip(start, end)), foreground=owner)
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


def icon_box():
    slot = address()
    require(slot, "Missing tray address")
    box = w.RECT()
    result = c.WinDLL("shell32").Shell_NotifyIconGetRect(c.byref(slot), c.byref(box))
    require(result == 0, f"Tray icon unavailable or in shell overflow, HRESULT={result:#x}")
    require(4 <= box.right-box.left <= 96 and 4 <= box.bottom-box.top <= 96, "Unexpected tray rectangle")
    return box.left, box.top, box.right, box.bottom


def icon_point():
    left, top, right, bottom = icon_box()
    return (left+right)//2, (top+bottom)//2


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


def centered_chevron(pixel):
    # Only called for the exact 32 by 48 taskbar slot at 96 DPI. Use the
    # observed polarity (light and dark themes). Never log the sampled tile.
    colors = {(x, y): pixel(x, y) for y in range(48) for x in range(32)}
    bg = tuple(sorted(rgb[i] for rgb in colors.values())[len(colors)//2] for i in range(3))
    sign = -1 if sum(bg) >= 384 else 1
    contrast = {p: sign*(sum(rgb)-sum(bg))/3 for p, rgb in colors.items()}
    ink = {p: value for p, value in contrast.items() if value >= 32}
    # Ignore only a solid, full-width, single-color line on the top edge.
    # A gap or a differing pixel leaves the entire row in the shape test.
    top_edge = all((x, 0) in ink and colors[x, 0] == colors[0, 0] for x in range(32))
    if top_edge:
        ink = {p: value for p, value in ink.items() if p[1] != 0}
    # Keep the thin taskbar boundary out of the flatness statistic. An
    # unrelated mark anywhere in the slot must still fail the shape test.
    flat = sum(max(abs(a-b) for a, b in zip(rgb, bg)) <= 10 for (x, y), rgb in colors.items() if 0 < y < 47)
    color = sum(max(rgb)-min(rgb) > 35 for rgb in colors.values())
    xs = sorted({x for x, y in ink})
    ys = sorted({y for x, y in ink})
    stats = (f"Shell slot {'light' if sign < 0 else 'dark'} flat={flat}/1472 color={color} "
             f"contrast={min(contrast.values()):.0f}..{max(contrast.values()):.0f} topEdge={top_edge} ink={len(ink)}")
    if not xs:
        note(stats + " empty")
        return False
    width, height = xs[-1]-xs[0]+1, ys[-1]-ys[0]+1
    dx, dy = (xs[0]+xs[-1]-31)/2, (ys[0]+ys[-1]-47)/2
    stats += f" bounds={width}x{height} offset={dx},{dy} columns={len(xs)} rows={len(ys)}"
    if not (10 <= width <= 14 and 5 <= height <= 9 and len(xs) == width and len(ys) == height):
        note(stats)
        return False

    # A single thin connected stroke per column. Fit both arms separately
    # through the weighted centers, including the apex on odd-width glyphs.
    columns = [[y for y in ys if (x, y) in ink] for x in xs]
    connected = (all(col[-1]-col[0]+1 == len(col) <= 3 for col in columns) and
                 all(a[-1]+1 >= b[0] and b[-1]+1 >= a[0] for a, b in zip(columns, columns[1:])))
    centers = [sum(y*ink[x, y] for y in col)/sum(ink[x, y] for y in col)
               for x, col in zip(xs, columns)]
    count = (width+1)//2
    axis = [i-(count-1)/2 for i in range(count)]
    slopes, residuals = [], []
    for arm in (centers[:count], centers[-count:]):
        slope = sum(x*y for x, y in zip(axis, arm))/sum(x*x for x in axis)
        slopes.append(slope)
        residuals.extend(abs(y-sum(arm)/count-slope*x) for x, y in zip(axis, arm))
    mirror = max(abs(a-b) for a, b in zip(centers, reversed(centers)))
    note(stats + f" connected={connected} slopes={slopes[0]:.2f},{slopes[1]:.2f} "
         f"maxResidual={max(residuals):.2f} mirror={mirror:.2f}")
    return (flat >= 1390 and color == 0 and min(contrast.values()) >= -28 and max(ink.values()) >= 100
            and width <= len(ink) <= 3*width and abs(dx) <= 1 and abs(dy) <= 1.5 and connected
            and -1.20 <= slopes[0] <= -.75 and .75 <= slopes[1] <= 1.20
            and abs(sum(slopes)) <= .20 and max(residuals) <= .65 and mirror <= .85)


def verify_tray_pixels(box, host, allow_chevron=False):
    # Some hosted Explorer builds expose only the taskbar root to UIA.
    # Compare the actual icon (DesktopTray.InstallTray) to its embedded
    # artwork. Only sample the shell's rectangle for our own HWND and ID,
    # never other tray slots or a screenshot of the surrounding desktop.
    from PIL import Image
    left, top, right, bottom = box
    width, height = right-left, bottom-top
    dpi = u.GetDpiForWindow(ptr(host))
    side = min(width, height, u.GetSystemMetricsForDpi(49, dpi))  # SM_CXSMICON
    require(12 <= side <= 64 and box == icon_box(), "Invalid or moving tray icon bounds")
    with Image.open(Path(__file__).resolve().parents[2] / "assets" / "flypin.png") as source:
        reference = source.convert("RGBA").resize((32, 32), Image.Resampling.BOX)
    u.GetDC.restype = g.CreateCompatibleDC.restype = g.CreateCompatibleBitmap.restype = g.SelectObject.restype = ptr
    screen = u.GetDC(None)
    require(screen, "No composited display for tray check")
    dc = canvas = old = None
    try:
        dc = g.CreateCompatibleDC(ptr(screen))
        canvas = g.CreateCompatibleBitmap(ptr(screen), width, height)
        require(dc and canvas, "Cannot allocate isolated tray sample")
        old = g.SelectObject(ptr(dc), ptr(canvas))
        require(old and g.BitBlt(ptr(dc), 0, 0, width, height, ptr(screen), left, top, 0x00CC0020),
                "Cannot sample the reported tray slot")
        samples = {}

        def pixel(px, py):
            if (px, py) not in samples:
                value = g.GetPixel(ptr(dc), px, py)
                require(value >= 0, "Unavailable tray pixel")
                samples[px, py] = (value & 255, (value >> 8) & 255, (value >> 16) & 255)
            return samples[px, py]

        # The taskbar may round its centering by one physical pixel. Match
        # only a centered small icon, never search the desktop for a logo.
        best = None
        for size in range(max(12, side-1), min(width, height, side+1)+1):
            pattern = reference.resize((size, size), Image.Resampling.BOX)
            opaque = [(px, py, rgb[:3]) for py in range(size) for px in range(size)
                      if (rgb := pattern.getpixel((px, py)))[3] >= 235]
            require(len(opaque) > size*size*.70, "Unexpected embedded icon mask")
            for dx in range(-1, 2):
                for dy in range(-1, 2):
                    x0, y0 = (width-size)//2+dx, (height-size)//2+dy
                    if x0 < 0 or y0 < 0 or x0+size > width or y0+size > height:
                        continue
                    total = dark = bright = green = 0
                    for px, py, expected in opaque:
                        actual = pixel(px+x0, py+y0)
                        total += sum(abs(a-b) for a, b in zip(actual, expected))
                        r, gr, b = actual
                        dark += max(expected) < 85 and r < 50 and gr > r+12 and b > r+12 and max(actual) < 100
                        bright += min(expected) > 155 and min(actual) > 130
                        green += expected[1]-expected[0] > 80 and gr-r > 65 and gr > 95
                    candidate = (total/(3*len(opaque)), size, len(opaque), dark, bright, green)
                    if best is None or candidate < best:
                        best = candidate
        error, size, count, dark, bright, green = best
        note(f"Tray {width}x{height} at {dpi} dpi, logo {size}px RGB mean error {error:.2f}, "
             f"dark={dark} bright={bright} green={green} out of {count}")
        if error <= 32 and dark >= count*.25 and bright >= count*.04 and green >= count*.04:
            return "artwork"
        if allow_chevron and (width, height, dpi) == (32, 48, 96):
            kind, area = c.create_unicode_buffer(80), w.RECT()
            require(u.GetClassNameW(ptr(host), kind, len(kind)) and kind.value == "Shell_TrayWnd"
                    and u.GetWindowRect(ptr(host), c.byref(area))
                    and area.left <= left < right <= area.right and area.top == top and area.bottom == bottom,
                    "Reported rectangle is not a full-height Explorer notification slot")
            if centered_chevron(pixel):
                return "chevron"
        raise RuntimeError("Unidentified Explorer notification slot, refusing click")
    finally:
        if old:
            g.SelectObject(ptr(dc), ptr(old))
        if canvas:
            g.DeleteObject(ptr(canvas))
        if dc:
            g.DeleteDC(ptr(dc))
        u.ReleaseDC(None, ptr(screen))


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


TRAY_NAME = "FlyPin · 截图与复拍"
CHEVRON_NAMES = ("Show hidden icons", "显示隐藏的图标")


def tray_children(host, shell, point):
    # XAML islands can have independent providers. Only consider visible
    # Explorer children inside this taskbar and directly under the point.
    children = []

    @win.enumerator
    def collect(hwnd, _):
        box = w.RECT()
        if (pid(hwnd) == shell and u.IsWindowVisible(ptr(hwnd))
                and u.GetWindowRect(ptr(hwnd), c.byref(box))
                and box.left <= point[0] < box.right and box.top <= point[1] < box.bottom
                and u.GetAncestor(ptr(hwnd), 2) == host):
            children.append(hwnd)
        return True

    u.EnumChildWindows(ptr(host), collect, 0)
    return children


def tray_nodes(ui, host, shell, point):
    """Only query the two known controls in the native UIA3 providers."""
    x, y = point
    children = tray_children(host, shell, point)
    counts = [0, 0]

    def matching(root, prop, value, index):
        condition = ui.CreatePropertyCondition(prop, value)
        items = root.FindAll(7, condition)  # TreeScope_Subtree
        counts[index] += items.Length
        result = []
        for i in range(items.Length):
            item = items.GetElement(i)
            box = item.CurrentBoundingRectangle
            if (item.CurrentProcessId == shell and item.CurrentIsEnabled and not item.CurrentIsOffscreen
                    and box.left <= x < box.right and box.top <= y < box.bottom
                    and box.right-box.left <= 96 and box.bottom-box.top <= 96):
                result.append(item)
        return result

    for hwnd in [host, *children]:
        root = ui.ElementFromHandle(hwnd)
        require(root and root.CurrentProcessId == shell, "Unexpected taskbar accessibility owner")
        # UIA_NamePropertyId, UIA_ClassNamePropertyId
        icons = matching(root, 30005, TRAY_NAME, 0)
        chevrons = matching(root, 30012, "SystemTray.ChevronIconView", 1)
        if not chevrons:
            for name in CHEVRON_NAMES:
                chevrons.extend(item for item in matching(root, 30005, name, 1)
                                if item.CurrentControlType == 50000)  # UIA_ButtonControlTypeId
        if icons or chevrons:
            break
    note(f"UIA3 at Shell notification slot: FlyPin={len(icons)} chevron={len(chevrons)} "
         f"children={len(children)} unfiltered matches={counts}")
    require(len(icons)+len(chevrons) <= 1, "Ambiguous notification slot")
    return icons, chevrons


def hover_tray(ui, box, host, shell, point):
    # A hosted taskbar can expose neither XAML descendants nor a focused
    # element. In that case require a NEW tooltip, from Explorer, next to
    # this exact Shell_NotifyIconGetRect position and bearing a known label.
    def nearby_popups():
        found = set()

        @win.enumerator
        def collect(hwnd, _):
            area = w.RECT()
            if (pid(hwnd) == shell and u.IsWindowVisible(ptr(hwnd))
                    and u.GetWindowRect(ptr(hwnd), c.byref(area)) and hwnd != host
                    and 0 < area.right-area.left <= 400 and 0 < area.bottom-area.top <= 100
                    and area.left-64 <= point[0] <= area.right+64
                    and area.top-96 <= point[1] <= area.bottom+96):
                found.add(hwnd)
            return True

        require(u.EnumWindows(collect, 0), "Unable to enumerate Explorer tooltip windows")
        return found

    before = nearby_popups()
    win.desktop()
    require(icon_box() == box and tray_host(point) == (host, shell) and u.SetCursorPos(*point),
            "Notification slot changed before hover")
    observed = set()
    for _ in range(20):
        settle(.12)
        current = w.POINT()
        require(u.GetCursorPos(c.byref(current)) and (current.x, current.y) == point and
                icon_box() == box and tray_host(point) == (host, shell), "Unstable notification hover")
        popups = nearby_popups() - before
        observed.update(popups)
        matches = []
        for hwnd in popups:
            kind = c.create_unicode_buffer(100)
            require(pid(hwnd) == shell and u.GetClassNameW(ptr(hwnd), kind, len(kind)),
                    "Explorer popup changed during hover")
            tooltip = kind.value in ("tooltips_class32", "Xaml_WindowedPopupClass",
                                     "Microsoft.UI.Content.PopupWindowSiteBridge")
            if tooltip:
                title = c.create_unicode_buffer(128)
                u.GetWindowTextW(ptr(hwnd), title, len(title))
                if title.value in (TRAY_NAME, *CHEVRON_NAMES):
                    matches.append(title.value)
                    continue
            root = ui.ElementFromHandle(hwnd)
            require(root and root.CurrentProcessId == shell, "Unexpected tooltip owner")
            for name in (TRAY_NAME, *CHEVRON_NAMES):
                items = root.FindAll(7, ui.CreatePropertyCondition(30005, name))
                for i in range(items.Length):
                    item = items.GetElement(i)
                    if (item.CurrentProcessId == shell and not item.CurrentIsOffscreen and
                            (tooltip or item.CurrentControlType == 50022)):  # UIA_ToolTipControlTypeId
                        matches.append(name)
                        break
        if matches:
            require(len(matches) == 1, "Ambiguous hovered notification tooltip")
            result = "FlyPin" if matches[0] == TRAY_NAME else "chevron"
            note(f"Matched Explorer {result} tooltip at the confirmed Shell slot")
            return result
    note(f"Explorer hover matched no known tooltip, new nearby popups={len(observed)}")
    return None


def expand_tray(api, item):
    # Invoke the identified Explorer control by its UIA pattern, never by
    # coordinates or an unscoped keyboard shortcut. Do not click other icons.
    from comtypes import COMError
    for code, interface in ((10000, api.IUIAutomationInvokePattern),
                            (10015, api.IUIAutomationTogglePattern),
                            (10005, api.IUIAutomationExpandCollapsePattern)):
        try:
            pattern = item.GetCurrentPattern(code)
        except COMError:
            continue
        if not pattern:
            continue
        control = pattern.QueryInterface(interface)
        if code == 10000:
            control.Invoke()
        elif code == 10015:
            require(control.CurrentToggleState == 0, "Tray overflow already open")
            control.Toggle()
        else:
            require(control.CurrentExpandCollapseState == 0, "Tray overflow not collapsed")
            control.Expand()
        note("Opened identified Explorer hidden-icons control through UIA3")
        return
    raise RuntimeError("No action pattern for the confirmed hidden-icons control")


def check_icon(origin, trace=None):
    # Windows PowerShell's managed UIA client can see only the Explorer
    # root on recent runners. Use native UIA for the taskbar XAML subtree.
    import comtypes.client
    api = comtypes.client.GetModule("UIAutomationCore.dll")
    ui = comtypes.client.CreateObject(api.CUIAutomation, interface=api.IUIAutomation)
    focus(origin)
    box = icon_box()
    point = icon_point()
    host, shell = tray_host(point)
    icons, chevrons = tray_nodes(ui, host, shell, point)
    require(icon_box() == box and tray_host(point) == (host, shell), "Unstable FlyPin notification slot")
    hint = None if icons or chevrons else hover_tray(ui, box, host, shell, point)
    if not icons and not chevrons and not hint:
        hint = verify_tray_pixels(box, host, allow_chevron=True)
    foreground = (origin,)
    if chevrons or hint == "chevron":
        focus(origin)
        require(icon_box() == box and tray_host(point) == (host, shell), "Changed overflow control")
        if trace:
            trace("before overflow")
        if chevrons:
            expand_tray(api, chevrons[0])
        else:
            # Identified at the process-specific Shell position by an
            # exact tooltip or the centered monochrome two-stroke glyph.
            click(point, shell, icon=True)
            note("Clicked confirmed Explorer hidden-icons control")
        seen = False

        def exposed():
            nonlocal seen
            if not seen:
                u.FindWindowW.restype = ptr
                for kind in ("TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"):
                    popup = u.FindWindowW(kind, None)
                    if popup and pid(popup) == shell and u.IsWindowVisible(ptr(popup)):
                        note("Explorer overflow host became visible")
                        seen = True
                        break
            return icon_box() != box

        wait(exposed, "Shell to expose FlyPin's own notification rectangle")
        settle(.35)
        if trace:
            trace("after overflow")
        box = icon_box()
        point = icon_point()
        overflow, owner = tray_host(point)
        kind = c.create_unicode_buffer(80)
        require(owner == shell and u.GetClassNameW(ptr(overflow), kind, len(kind)) and
                kind.value in ("NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland"),
                "Expected FlyPin in Explorer's visible overflow")
        icons, chevrons = tray_nodes(ui, overflow, shell, point)
        require(not chevrons, "Shell still reports the overflow chevron")
        foreground = (origin, host, overflow)
        host = overflow
        hint = None if icons else hover_tray(ui, box, host, shell, point)
        require(hint != "chevron", "Explorer did not expose the application icon")
        if not icons and not hint:
            hint = verify_tray_pixels(box, host)
    require(icons or hint in ("FlyPin", "artwork"), "No positive FlyPin icon identification")
    require(icon_box() == box and tray_host(point) == (host, shell) and u.GetForegroundWindow() in foreground,
            "Tray host or foreground changed after identification")
    method = "UIA3" if icons else ("tooltip" if hint == "FlyPin" else "artwork")
    note(f"Confirmed FlyPin callback, shell slot and tray host, identification={method}")
    return point


class MenuInfo(c.Structure):
    _fields_ = [("size", w.DWORD), ("box", w.RECT), ("menu", ptr), ("window", ptr), ("focus", w.DWORD)]


def native_menu_points(handles):
    for handle in handles:
        kind = c.create_unicode_buffer(40)
        if not u.GetClassNameW(ptr(handle), kind, len(kind)) or kind.value != "#32768":
            continue
        require(pid(handle) == win.process.pid, "Popup belongs to a different process")
        info = MenuInfo(c.sizeof(MenuInfo))
        if not u.GetMenuBarInfo(ptr(handle), -4, 0, c.byref(info)) or not info.menu:  # OBJID_CLIENT
            continue
        count = u.GetMenuItemCount(ptr(info.menu))
        require(0 < count <= 100, "Unexpected native FlyPin menu")
        for index in range(count):
            label = c.create_unicode_buffer(128)
            if not u.GetMenuStringW(ptr(info.menu), index, label, len(label), 0x400):  # MF_BYPOSITION
                continue
            if label.value.split(None, 1)[:1] != ["截图并复制"]:
                continue
            box = w.RECT()
            require(not u.GetMenuState(ptr(info.menu), index, 0x400) & 3 and
                    u.GetMenuItemRect(None, ptr(info.menu), index, c.byref(box)) and
                    box.left < box.right and box.top < box.bottom, "Direct-copy item is not actionable")
            yield (box.left+box.right)//2, (box.top+box.bottom)//2


def menu_point():
    # The menu can be a native popup or an Avalonia popup. Search only
    # FlyPin's displayed top-level HWNDs using the exact localized command.
    handles = [h for h, _ in win.visible()]
    require(handles, "No visible FlyPin menu")
    native = list(native_menu_points(handles))
    if native:
        require(len(native) == 1 and pid(u.WindowFromPoint(w.POINT(*native[0]))) == win.process.pid,
                "Expected exactly one visible direct-copy command in FlyPin")
        note("Identified enabled direct-copy command in FlyPin's native menu")
        return native[0]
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


def cancel(host, origin, before, trace=None):
    press(host, 0x1b)
    def returned():
        if trace:
            trace("after tray Esc")
        return stage(None) and u.GetForegroundWindow() == origin
    wait(returned, "one Esc returns to the original source")
    settle(.3)
    require(stage(None) and u.GetClipboardSequenceNumber() == before and u.GetForegroundWindow() == origin,
            "Esc changed clipboard, lost focus or showed a document")


def tray_actions(origin, back, sw, sh, route, before, source_events=None):
    # Uncover just the taskbar strip. The validation crop stays strictly
    # within the synthetic source. Only the target or the confirmed Explorer
    # overflow control may be clicked in the notification area.
    area = w.RECT()
    require(u.SystemParametersInfoW(48, 0, c.byref(area), 0) and area.left == area.top == 0
            and area.right == sw and y + height + 32 < area.bottom < sh, "Expected a bottom taskbar")
    trace = win.trace(origin, back, before, source_events)
    for window, pad in ((back, 0), (origin, 32)):
        bounds = win.document_rect(sw, area.bottom) if pad and u.GetWindowLongW(ptr(window), -20) & 0x40000 else (
            pad, pad, sw-2*pad, area.bottom-2*pad)
        require(u.SetWindowPos(ptr(window), None, *bounds, 0x14),
                "Cannot uncover taskbar")
    settle(.25)
    focus(origin)
    point = check_icon(origin, trace if source_events is not None else None)
    trace("before tray click")
    require(stage(None), "FlyPin opened a window before the click")
    start = len(events())
    click(point, pid(u.GetShellWindow()), icon=True)
    trace("after tray click")
    host = selector(start)
    release(host, sw, sh, before, route == "legacy")
    if source_events is not None:
        trace("before tray Esc")
    cancel(host, origin, before, trace)
    if source_events is not None:
        return
    note(f"PASS F10-05 {route} actual tray click, retained toolbar and one Esc restored source")
    note(f"PASS F10-01 {route} cold start and clickable tray without showing an editor")
    if route != "fresh":
        return
    point = check_icon(origin)
    require(stage(None), "FlyPin opened a window before the menu click")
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


def source_geometry(origin, sw, sh, full):
    # The independent fixture owns a normal maximized document or a borderless
    # application window whose *client*, not just the frame, fills the display.
    require(pid(origin) == os.getpid() and u.IsWindowVisible(ptr(origin)) and not u.IsIconic(ptr(origin)),
            "Missing external fixture")
    pos, client = w.POINT(), w.RECT()
    require(u.ClientToScreen(ptr(origin), c.byref(pos)) and u.GetClientRect(ptr(origin), c.byref(client)),
            "Source client bounds unavailable")
    style = u.GetWindowLongW(ptr(origin), -16)
    bounds = pos.x, pos.y, client.right, client.bottom
    if full:
        require(style & 0x80000000 and not style & 0x00c00000 and not u.IsZoomed(ptr(origin))
                and bounds == (0, 0, sw, sh), f"Expected a borderless screen-sized client, got {bounds}")
    else:
        require(style & 0x00c00000 == 0x00c00000 and u.IsZoomed(ptr(origin)) and pos.y > 0
                and client.bottom < sh, f"Expected a maximized titled document, got {bounds}")
    return bounds


def toolbar_samples(host, box, sw, sh):
    left, top, right, bottom = box
    require(0 <= left < right <= sw and 0 <= top < bottom <= sh and
            right-left >= 120 and bottom-top >= 20, "Missing or clipped toolbar")
    u.GetDC.restype = ptr
    dc = u.GetDC(None)
    require(dc, "Missing composited display")
    samples = []
    try:
        for i in range(16):
            for j in range(4):
                px = left + (2*i+1)*(right-left)//32
                py = top + (2*j+1)*(bottom-top)//8
                require(u.WindowFromPoint(w.POINT(px, py)) == host, "Picker toolbar hidden behind another window")
                value = g.GetPixel(ptr(dc), px, py)
                require(value >= 0, "Toolbar sample unavailable")
                samples.append((value & 255, value >> 8 & 255, value >> 16 & 255))
    finally:
        u.ReleaseDC(None, ptr(dc))
    hits = max(samples.count(theme) for theme in ((243, 248, 246), (7, 29, 32)))
    require(hits >= 26 and len(set(samples)) > 1, f"Toolbar surface not visible ({hits}/64)")
    return hits


def source_focus(origin, sw, sh, route, before, source):
    full = route == "fullscreen"
    bounds = source_geometry(origin, sw, sh, full)
    note(f"{route} independent source client={bounds}, display={sw}x{sh}")
    target = (x+width//2, y+height//2)
    selected = f"{x},{y},{width},{height}"
    expected = dict(passive=str(full), onRelease="True")
    # Avalonia can flag a clicked passive window as active. Measure the
    # foreground and the independent source thread's native keyboard focus.
    if full:
        u.GetActiveWindow.restype = u.GetFocus.restype = ptr
    else:
        expected["active"] = "True"

    def source_focused():
        return u.GetForegroundWindow() == u.GetActiveWindow() == u.GetFocus() == origin

    def wheel(owner, hit):
        focus(owner)
        point = w.POINT()
        require(u.GetCursorPos(c.byref(point)) and (point.x, point.y) == target and
                pid(hit) in (os.getpid(), win.process.pid) and u.WindowFromPoint(point) == hit,
                "Unexpected wheel target")
        u.mouse_event(0x0800, 0, 0, -120, 0)
        settle(.2)

    for trial in (1, 2):
        focus(origin)
        require(stage(None) and u.WindowFromPoint(w.POINT(*target)) == origin, "Source obscured before F1")
        start = len(events())
        source.clear()
        press(origin, 0x70)

        def measured_picker():
            windows = win.visible()
            if len(windows) != 1 or windows[0][1] != picker_title:
                return None
            handle = windows[0][0]
            if not (source_focused() if full else u.GetForegroundWindow() == handle):
                return None
            if not state(since=start, **expected):
                return None
            if not full and "ready passive=False toolbarOnRelease=True" not in events()[start:]:
                return None
            return handle

        host = wait(measured_picker, f"{route} measured picker {trial}", 14)
        owner = origin if full else host
        require(bool(u.GetWindowLongW(ptr(host), -20) & 0x08000000) == full,
                "Unexpected picker WS_EX_NOACTIVATE")
        drag(host, sw, sh, (x, y), (x+width, y+height), first=True, foreground=owner)
        layout = wait(lambda: state(since=start, rect=selected, **expected), "retained selection and toolbar")
        settle(.3)
        if full:
            note(f"fullscreen round {trial} Avalonia active={layout['active']} "
                 f"source foreground={u.GetForegroundWindow() == origin} "
                 f"active={u.GetActiveWindow() == origin} focus={u.GetFocus() == origin}")
        require(measured_picker() == host and u.GetClipboardSequenceNumber() == before,
                "Mouse-up changed picker, foreground or clipboard")
        hits = toolbar_samples(host, coords(layout, "bar"), sw, sh)
        move(host, sw, sh, *target, foreground=owner)
        wheel(owner, host)
        press(owner, 0x75)
        settle(.25)
        picker = [s[7:] for s in events()[start:] if s.startswith("picker ")]
        note(f"{route} round {trial} passive={full} toolbar={hits}/64 picker={picker} source={source}")
        require(picker == (["wheel=-120"] if full else ["wheel=-120", "F6"]),
                "Unexpected picker wheel or F6 delivery")
        expected_source = ["F6"] if full else ["deactivated"]
        require(source == expected_source, "Source received unexpected input or lost fullscreen focus")
        require(measured_picker() == host and state(since=start, rect=selected, **expected),
                "Wheel or F6 dismissed the retained selection")
        copy = full and trial == 2
        if copy:
            press(owner, 0x0d)
            wait(lambda: stage(None) and source_focused(), "Enter closes the passive picker")
            win.image_check(before, "fullscreen Enter")
            before = u.GetClipboardSequenceNumber()
        else:
            cancel(owner, origin, before)
        if full:
            require(source_focused(), "Picker command changed fullscreen keyboard focus")
        require(source == expected_source and source_geometry(origin, sw, sh, full) == bounds,
                "Picker command leaked to the source, changed activation or altered the client")
        require(sum(line.startswith("closing ") for line in events()[start:]) == 1 and
                "editor-opened" not in events() and not any(s.startswith("save ") for s in events()),
                "Unexpected picker count, save or editor")
        wheel(origin, origin)
        press(origin, 0x75)
        settle(.2)
        require(source == expected_source + ["wheel=-120", "F6"] and stage(None)
                and u.GetForegroundWindow() == origin and u.GetClipboardSequenceNumber() == before,
                f"Source did not regain isolated wheel/F6 delivery after Esc: {source}")
        if full:
            # The independent source only logs these keys. Both must be
            # available again as soon as the picker closes.
            press(origin, 0x1b)
            press(origin, 0x0d)
            settle(.2)
            require(source == expected_source + ["wheel=-120", "F6", "Esc", "Enter"] and
                    source_focused() and stage(None) and u.GetClipboardSequenceNumber() == before,
                    f"Temporary commands were not released: {source}")
            note(f"fullscreen round {trial} {'Enter copied' if copy else 'Esc cancelled'}, "
                 "source retained focus and regained wheel, F6, Esc and Enter")
        else:
            note(f"{route} round {trial} Esc restored source, wheel and F6 delivered once, clipboard unchanged")
    note(f"PASS F01-36 {route} two F1 selections, retained toolbar, Esc, F6 and wheel ownership")


def scenario(origin, back, sw, sh, route, source_events=None):
    # The isolated peer reserves F1 only for this cold-start test. The
    # application must report the collision and retry on its own timer.
    held = False
    def release_f1():
        nonlocal held
        if held:
            require(u.UnregisterHotKey(ptr(origin), 0x4311), "Could not release synthetic F1")
            held = False
    try:
        if route == "conflict":
            held = bool(u.RegisterHotKey(ptr(origin), 0x4311, 0x4000, 0x70))
            require(held, "F1 was already in use on the isolated desktop")
        run_resident(origin, back, sw, sh, route, release_f1, source_events)
    finally:
        release_f1()


def handoff(origin, back, before, app, env, source_events=None):
    from PIL import Image
    trace = win.trace(origin, back, before, source_events)
    slot = wait(address, "main notification icon")
    icon_box()
    def send(*args):
        with sp.Popen([str(app / "FlyPin.Save.exe"), *args], cwd=app, env=env,
                      stdin=sp.DEVNULL, stdout=sp.DEVNULL, stderr=sp.DEVNULL) as child:
            try:
                wait(lambda: child.poll() is not None, "secondary instance did not exit", 10)
                require(child.returncode == 0 and child.pid != win.process.pid, "Failed secondary activation")
            finally:
                if child.poll() is None:
                    child.terminate()
    def observed(expected):
        rows = [s for s in events() if s.startswith("handoff ")]
        return rows and rows[-1] == "handoff " + expected + " tray=1"
    def stable():
        now = address()
        require(now and (slot.hwnd, slot.id) == (now.hwnd, now.id) and icon_box(), "Resident icon changed")
        require("editor-opened" not in events() and not any(s.startswith("save ") for s in events())
                and u.GetClipboardSequenceNumber() == before, "Unexpected editor, save or clipboard handoff")
    send()
    wait(lambda: observed("notice=True delay=False pins=0"), "duplicate notice text in original process")
    stable()
    trace("duplicate notice")
    note("F10-02 second process exited and original tray displayed the duplicate notice")
    send("--capture-custom")
    wait(lambda: observed("notice=False delay=True pins=0"), "delay setup must replace duplicate notice")
    setup = wait(lambda: next((h for h, title in win.visible()
                               if title == "自定义截图" and h == u.GetForegroundWindow()), None),
                 "foreground delayed settings")
    trace("delay setup")
    press(setup, 0x1b)
    def returned():
        trace("after delay dismissal")
        return stage(None) and u.GetForegroundWindow() == origin
    wait(returned, "delay dismissal restored source")
    stable()
    if source_events is not None:
        settle(.3)
        stable()
        return
    start = len(events())
    press(origin, 0x70)
    host = selector(start)
    cancel(host, origin, before)
    require(sum(s.startswith("ready ") for s in events()[start:]) == 1, "Duplicate capture after activation")
    note("F10-02 delayed command replaced the notice, then a single global F1 reached the resident")
    picture = app.parent / "双开 测试.png"
    Image.new("RGB", (93, 61), (144, 238, 144)).save(picture)
    send("--pin-file", str(picture))
    wait(lambda: observed("notice=False delay=False pins=1") and len(win.visible()) == 1,
         "one pin in original process")
    stable()
    note("PASS F10-02 single image, resident tray unchanged, secondary instances exited, no save or extra editor")


def topmost_fixture(origin, back, sw, sh):
    # X72 has two topmost popups. The two controls remove that flag
    # first from the cover alone, then from both windows.
    cover = 0x08000000 | 0x80 | (0 if normal_backdrop else 8)
    for hwnd, expected in ((origin, 0 if normal_source else 8), (back, cover)):
        style = u.GetWindowLongW(ptr(hwnd), -16)
        extended = u.GetWindowLongW(ptr(hwnd), -20)
        require(pid(hwnd) == os.getpid() and style & 0x80000000 and not style & 0x00c00000
                and extended & (0x08000000 | 0x40000 | 0x80 | 8) == expected,
                "Unexpected popup pair")
    require(u.GetForegroundWindow() == u.GetActiveWindow() == u.GetFocus() == origin,
            "Source lacks initial foreground or keyboard focus")
    u.GetWindowDpiAwarenessContext.restype = ptr
    context = u.GetWindowDpiAwarenessContext(ptr(origin))
    dpi = u.GetDpiForWindow(ptr(origin))
    require(context and dpi > 0, "Source window DPI unavailable")
    pmv2 = bool(u.AreDpiAwarenessContextsEqual(ptr(context), ptr(-4)))
    note(f"X72 popup topmost source={not normal_source}, topmost cover={not normal_backdrop}, display={sw}x{sh} dpi={dpi} PMv2={pmv2}")


def run_resident(origin, back, sw, sh, route, release_f1, source_events):
    before = u.GetClipboardSequenceNumber()
    require(u.GetForegroundWindow() == origin and pid(origin) == os.getpid(), "Inactive fixture at launch")
    scratch = session / route
    tray_only = route.startswith("tray-")
    route = route.removeprefix("tray-")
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
    topmost = route in ("topmost-handoff", "topmost-tray")
    if topmost:
        require(source_events is not None, "Missing topmost source observer")
        topmost_fixture(origin, back, sw, sh)
        source_events.clear()
        env["FLYPIN_TEST_TOPMOST"] = str(origin)
    if route in ("handoff", "topmost-handoff"):
        env["FLYPIN_TEST_HANDOFF"] = "1"
    if route in ("maximized", "fullscreen"):
        env["FLYPIN_TEST_SOURCE_FOCUS"] = "1"
    proc = win.process = sp.Popen([str(app / "FlyPin.Save.exe")], cwd=app, env=env, stdin=sp.DEVNULL,
                                  stdout=sp.DEVNULL, stderr=sp.DEVNULL)
    proc.folder = app
    try:
        def idle():
            require(stage(None) and u.GetForegroundWindow() == origin and "editor-opened" not in events(),
                    "Cold startup disturbed source or briefly opened an editor")
        wait(lambda: (idle(), "resident" in events())[1], "resident startup", 12)
        if route == "conflict":
            wait(lambda: any(s.startswith("F1 registered=False warning=True retry=True ") for s in events()),
                 "visible F1 conflict notice in resident tray and automatic retry")
            wait(address, "resident tray with registered callbacks")
            note("F01-01 conflicting F1 reported in the tray while external fixture held it")
            idle()
            release_f1()
            def rebound():
                current = [s for s in events() if s.startswith("F1 registered=")]
                if not current or not current[-1].startswith("F1 registered=True warning=False "):
                    return False
                registered, configured = map(int, current[-1].split("all=")[1].split("/"))
                return registered == configured and registered > 0
            wait(rebound, "automatic F1 rebind after releasing the other application", 9)
            note("F01-01 retry acquired all configured keys and removed the warning")
        settle(.35, idle)
        note(f"{route} resident startup kept source active")
        if topmost:
            trace = win.trace(origin, back, before, source_events)
            trace("resident")
            if route == "topmost-handoff":
                handoff(origin, back, before, app, env, source_events)
            else:
                wait(address, "tray callback address", 3)
                tray_actions(origin, back, sw, sh, route, before, source_events)
            trace("settled")
            require(stage(None) and u.GetForegroundWindow() == u.GetActiveWindow() == u.GetFocus() == origin
                    and u.GetClipboardSequenceNumber() == before and "Esc" not in source_events
                    and "editor-opened" not in events() and not any(s.startswith("save ") for s in events()),
                    "Expected unchanged clipboard and keyboard focus on the original topmost source")
            label = "delay" if route == "topmost-handoff" else "picker"
            require(any(s.startswith(f"x72 {label} closing ") for s in events()), "Missing closing observation")
            note(f"PASS X72 {route} one Esc restored foreground and keyboard focus")
            return
        if route in ("maximized", "fullscreen"):
            require(source_events is not None, "Missing source window input observer")
            source_focus(origin, sw, sh, route, before, source_events)
            return
        if route == "handoff":
            handoff(origin, back, before, app, env)
            return
        if tray_only:
            wait(address, "tray callback address", 3)
            tray_actions(origin, back, sw, sh, route, before)
            require("editor-opened" not in events(), "Unexpected editor during tray input")
            return
        for px, py in ((0, 0), (sw-1, 0), (0, sh-1), (sw-1, sh-1), (x, y), (x+width, y+height)):
            expected = origin if 32 <= px < sw-32 and 32 <= py < sh-32 else back
            require(u.WindowFromPoint(w.POINT(px, py)) == expected, "Synthetic source obscured before F1")
        start = len(events())
        press(origin, 0x70)
        host = selector(start)
        if route == "conflict":
            wait(lambda: state(text="False"), "fresh profile after rebind")
            cancel(host, origin, before)
            lines = events()[start:]
            require(sum(line.startswith("ready ") for line in lines) == 1 and
                    not any(line.startswith("layer=") and not line.startswith("layer=0 ") for line in lines),
                    "One key must produce exactly one picker and no nested capture")
            note("PASS F01-01 after conflict, one real F1 opened one selection and Esc returned to source")
        elif route == "nested":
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
        if source_events is not None and not topmost:
            note(f"{route} source input={source_events}")
        for line in events():
            if not line.startswith(("tray ", "hover ", "x72 ")):
                note(f"{route} observer {line}")
        raise
    finally:
        if topmost:
            for line in events():
                if line.startswith("x72 "):
                    note(line)
            note(f"{route} source input={source_events}")
        if proc.poll() is None:
            proc.terminate()
        proc.wait(timeout=5)
        win.process = None


def main():
    require(publish.resolve(strict=True) == publish and not (publish / "env").exists() and
            all((publish / f).is_file() for f in ("FlyPin.Save.exe", "FlyPin.Save.dll", "coreclr.dll", "hostfxr.dll")),
            "Fresh self-contained tray observer build required")
    routes = sys.argv[2:] if normal_backdrop else sys.argv[1:] or ["nested", "fresh", "legacy"]
    require(not normal_backdrop or routes and set(routes) <= {"topmost-handoff", "topmost-tray"},
            "Expected a borderless popup comparison")
    require(set(routes) <= {"nested", "fresh", "legacy", "conflict", "tray-fresh", "tray-legacy", "handoff",
                            "maximized", "fullscreen", "topmost-handoff", "topmost-tray"} and
            len(routes) == len(set(routes)), "Unknown route")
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
            observed = route in ("maximized", "fullscreen", "topmost-handoff", "topmost-tray")
            win.windows(sw, sh, route, source_case=scenario if observed else None,
                        normal_backdrop=normal_backdrop, normal_source=normal_source)
        except Exception as error:
            failed.append(route)
            note(f"FAIL {route} {error}")
        finally:
            watchdog.cancel()
    require(not failed, "Unverified " + ", ".join(failed))
    note("PASS")


if __name__ == "__main__":
    main()

"""F10-21. Real Windows Explorer verb and native Ctrl+O on a disposable runner."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import subprocess as sp
import sys


if not (sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit() and len(sys.argv) == 1
        and sys.getwindowsversion().build == 26100 and sys.getwindowsversion().product_type == 3):
    raise RuntimeError("Only a disposable hosted Windows Server 2025 job is allowed")

import winreg
import comtypes.client
from comtypes import COMError
from PIL import Image
sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_classic_input as win
from windows_classic_input import u, ptr, pid, require, note, wait, settle, events

app = win.base / "flypin-explorer-publish"
exe = app / "FlyPin.Save.exe"
folder = win.base / ("FlyPin 真实单图 " + os.environ["GITHUB_RUN_ID"])
picture = folder / "四色样本 中文 01.png"
verb = r"SystemFileAssociations\image\shell\FlyPin.OpenImage"
label = "用 FlyPin 置顶图片"
shell = c.WinDLL("shell32")
ole = c.WinDLL("ole32")
u.GetAncestor.restype = u.GetWindow.restype = ptr
phase = "preflight"
last_selection = last_menu = None


def step(name):
    global phase
    phase = name
    note("F10-21 " + name)


def present(key):
    try:
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, key):
            return True
    except FileNotFoundError:
        return False


def verify_registration():
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Software\\Classes\\" + verb) as root:
        require(winreg.QueryInfoKey(root)[:2] == (1, 4), "Additional entries in FlyPin verb")
        for name, value in (("", label), ("Owner", str(exe)), ("Icon", f'"{exe}",0'),
                            ("MultiSelectModel", "Single")):
            require(winreg.QueryValueEx(root, name) == (value, winreg.REG_SZ), "Unexpected registration owner or verb")
        with winreg.OpenKey(root, "command") as cmd:
            require(winreg.QueryInfoKey(cmd)[:2] == (0, 1)
                    and winreg.QueryValueEx(cmd, "") == (f'"{exe}" --pin-file "%1"', winreg.REG_SZ),
                    "Wrong single-file command")
    require(present(verb), "Explorer cannot see the registration")


def registration(enable):
    switch = "--check-explorer-enable" if enable else "--check-explorer-disable"
    result = sp.run([str(exe), switch], cwd=app, stdin=sp.DEVNULL, stdout=sp.DEVNULL,
                    stderr=sp.DEVNULL, timeout=20)
    require(result.returncode == 0, f"Product registration enabled={enable} returned {result.returncode}")
    require(present(verb) == enable, "Merged shell registration state did not change")
    if enable:
        verify_registration()
    note(f"F10-21 product registry and shell view enabled={enable}")


def kind(hwnd):
    name = c.create_unicode_buffer(100)
    u.GetClassNameW(ptr(hwnd), name, len(name))
    return name.value


def explorer(hwnd):
    if not hwnd or pid(hwnd) != pid(u.GetShellWindow()) or kind(hwnd) != "CabinetWClass":
        return False
    name = c.create_unicode_buffer(256)
    u.GetWindowTextW(ptr(hwnd), name, len(name))
    return folder.name in name.value


def find(root, prop, value):
    result = root.FindAll(4, ui.CreatePropertyCondition(prop, value))  # descendants
    return [result.GetElement(i) for i in range(result.Length)]


def selected(hwnd, select_focus=None, inspect_verbs=False):
    global last_selection
    if not explorer(hwnd) or u.GetForegroundWindow() != hwnd:
        return False
    # Win11's UIA bridge need not expose the selected shell item as a
    # keyboard-focused ListItem. Ask the actual foreground Explorer view
    # for the full paths of the folder, selection and focused item.
    status = "awaiting Explorer view"
    try:
        windows = automation.Windows()
        for index in range(windows.Count):
            browser = windows.Item(index)
            if not browser or int(browser.HWND) != hwnd:
                continue
            view = browser.Document
            status = "Explorer HWND matched, waiting for fixture folder"
            if Path(view.Folder.Self.Path) != folder:
                continue
            selected_items = view.SelectedItems()
            count = selected_items.Count
            focused = view.FocusedItem
            exact = count == 1 and Path(selected_items.Item(0).Path) == picture
            active = focused is not None and Path(focused.Path) == picture
            status = f"folder confirmed selected={count} exact={exact} focused={active}"
            if exact and active and explorer(hwnd) and u.GetForegroundWindow() == hwnd:
                if inspect_verbs:
                    try:
                        verbs = focused.Verbs()
                        names = [verb_name(verbs.Item(i).Name) for i in range(verbs.Count)]
                        note(f"F10-21 Shell folder verbs={len(names)} FlyPin={names.count(label)}")
                    except (COMError, AttributeError, TypeError, OSError):
                        note("F10-21 optional Shell verb inventory unavailable")
                return True
            if count == 0 and active and select_focus is not None:
                select_focus(view, focused)
    except (COMError, AttributeError, TypeError, OSError) as error:
        status += f" {type(error).__name__} code={getattr(error, 'hresult', None)}"
    if last_selection != status:
        note("F10-21 " + status)
        last_selection = status
    return False


def show_picture():
    require(picture.resolve(strict=True) == picture and list(folder.iterdir()) == [picture],
            "Unverified single-file folder")
    item = ptr()
    require(shell.SHParseDisplayName(str(picture), None, c.byref(item), 0, None) == 0 and item,
            "Cannot resolve exact Explorer item")
    try:
        require(shell.SHOpenFolderAndSelectItems(item, 0, None, 0) == 0, "Cannot open single-file Explorer window")
    finally:
        ole.CoTaskMemFree(item)
    host = wait(lambda: (h if explorer(h := u.GetForegroundWindow()) else None),
                "Explorer foreground for our unique Chinese fixture folder", 12)
    attempted = False

    def select_focus(view, item):
        # Server 2025 sometimes focuses the requested PIDL with an empty
        # selection. Select just that verified file, then query the shell
        # afresh. Neither the call nor focus alone qualifies as selection.
        nonlocal attempted
        if attempted:
            return
        win.desktop()
        require(explorer(host) and u.GetForegroundWindow() == host and Path(item.Path) == picture
                and Path(view.Folder.Self.Path) == folder and view.SelectedItems().Count == 0,
                "Explorer selection changed during setup")
        attempted = True
        note("F10-21 selecting the verified focused item in the empty Explorer selection")
        view.SelectItem(item, 1 | 4 | 8 | 16)  # SELECT | DESELECTOTHERS | ENSUREVISIBLE | FOCUSED

    wait(lambda: selected(host, select_focus), "one focused selected Chinese PNG in Explorer", 10)
    note("F10-21 Explorer opened exact PIDL, single selected focused item with Chinese name and spaces")
    return host


class MenuInfo(c.Structure):
    _fields_ = [("size", w.DWORD), ("box", w.RECT), ("menu", ptr), ("window", ptr), ("focus", w.DWORD)]


def verb_name(text):
    return (text or "").split("\t")[0].replace("&", "").replace("\u200e", "").strip()


def describe_menu(state):
    global last_menu
    if state != last_menu:
        note("F10-21 menu " + state)
        last_menu = state


def file_point(owner):
    # Prefer a physical Shift+right click on the selected file. No
    # coordinates are inferred if the list provider lacks a clickable row.
    try:
        items = [item for item in find(ui.ElementFromHandle(owner), 30003, 50007)
                 if item.CurrentProcessId == pid(owner) and item.CurrentName in (picture.name, picture.stem)
                 and item.CurrentIsEnabled and not item.CurrentIsOffscreen]
        if len(items) == 1:
            box = items[0].CurrentBoundingRectangle
            point = (box.left+box.right)//2, (box.top+box.bottom)//2
            hit = u.WindowFromPoint(w.POINT(*point))
            if (pid(hit) == pid(owner) and u.GetAncestor(ptr(hit), 2) == owner
                    and box.right > box.left and box.bottom > box.top):
                return point
    except COMError:
        pass


def menu_windows(owner):
    handles = []

    @win.enumerator
    def collect(hwnd, _):
        if (pid(hwnd) == pid(owner) and u.IsWindowVisible(ptr(hwnd)) and kind(hwnd) in
                ("#32768", "Microsoft.UI.Content.PopupWindowSiteBridge", "Xaml_WindowedPopupClass")):
            handles.append(hwnd)
        return True

    require(u.EnumWindows(collect, 0), "Cannot query Explorer menu hosts")
    return handles


def native_menu(hwnd):
    info = MenuInfo(c.sizeof(MenuInfo))
    if not u.GetMenuBarInfo(ptr(hwnd), -4, 0, c.byref(info)) or not info.menu:
        return
    menu = ptr(info.menu)
    count = u.GetMenuItemCount(menu)
    if count < 3:
        return
    require(count < 128, "Unexpected Explorer context menu size")
    points, properties = [], False
    for index in range(count):
        text = c.create_unicode_buffer(160)
        if not u.GetMenuStringW(menu, index, text, len(text), 0x400):
            continue
        entry = verb_name(text.value)
        properties |= entry in ("Properties", "属性", "属性(R)")
        if entry == label:
            box = w.RECT()
            require(not u.GetMenuState(menu, index, 0x400) & 3
                    and u.GetMenuItemRect(None, menu, index, c.byref(box))
                    and box.left < box.right and box.top < box.bottom, "FlyPin command unavailable")
            points.append(((box.left+box.right)//2, (box.top+box.bottom)//2))
    require(len(points) <= 1, "Ambiguous FlyPin action")
    describe_menu(f"native entries={count} Properties={properties} matches={len(points)}")
    if properties:
        return hwnd, count, points


def popup(owner, expandable=None):
    handles = menu_windows(owner)
    native = [h for h in handles if kind(h) == "#32768"]
    require(len(native) <= 1, "Ambiguous native Explorer menus")
    if native:
        result = native_menu(native[0])
        if result:
            return result
    for hwnd in handles:
        try:
            rows = [row for row in find(ui.ElementFromHandle(hwnd), 30003, 50011)
                    if row.CurrentProcessId == pid(owner) and not row.CurrentIsOffscreen]
            names = [verb_name(row.CurrentName) for row in rows]
            more = [i for i, name in enumerate(names) if name in ("Show more options", "显示更多选项")]
            props = any(n in ("Properties", "属性", "属性(R)") for n in names)
            describe_menu(f"UIA host={kind(hwnd)} items={len(rows)} properties={props} more={len(more)} "
                          f"matches={names.count(label)}")
            if more:
                if expandable is None or expandable:
                    return
                require(len(more) == 1 and not native and rows[more[0]].CurrentIsEnabled
                        and u.GetForegroundWindow() in (owner, hwnd) and explorer(owner),
                        "Unexpected compact menu")
                expandable.append(hwnd)
                rows[more[0]].GetCurrentPattern(10000).QueryInterface(api.IUIAutomationInvokePattern).Invoke()
                settle(.3)
                return
            if props and len(rows) >= 3:
                points = []
                for index, name in enumerate(names):
                    if name == label:
                        box = rows[index].CurrentBoundingRectangle
                        require(rows[index].CurrentIsEnabled and box.left < box.right and box.top < box.bottom,
                                "Inactive UIA FlyPin item")
                        points.append(((box.left+box.right)//2, (box.top+box.bottom)//2))
                return hwnd, len(rows), points
        except COMError:
            continue
    if not handles:
        describe_menu(f"no Explorer popup foregroundOwner={u.GetForegroundWindow() == owner}")


def send_key(key, up=False):
    u.keybd_event(key, u.MapVirtualKeyW(key, 0), 2 if up else 0, 0)


def explorer_menu(enabled):
    host = show_picture()
    win.desktop()
    require(selected(host, inspect_verbs=True) and not menu_windows(host) and all(not u.GetAsyncKeyState(k) & 0x8000
            for k in (1, 2, 16, 17, 18, 0x79)), "Expected only the selected Explorer image")
    point = file_point(host)
    if point:
        require(u.SetCursorPos(*point), "Cannot approach Explorer file")
        settle(.15)
    note("F10-21 requesting classic menu via " + ("Shift+right click" if point else "Shift+F10"))
    send_key(0xa0)
    try:
        settle(.12)
        require(selected(host) and u.GetAsyncKeyState(16) & 0x8000, "Explorer lost focus")
        if point:
            cursor = w.POINT()
            require(file_point(host) == point and u.GetCursorPos(c.byref(cursor)) and (cursor.x, cursor.y) == point,
                    "Changed file under pointer")
            u.mouse_event(8, 0, 0, 0, 0)
            u.mouse_event(16, 0, 0, 0, 0)
        else:
            send_key(0x79)
            try:
                settle(.1)
            finally:
                send_key(0x79, True)
        settle(.2)
    finally:
        send_key(0xa0, True)
    expanded = []
    info = wait(lambda: popup(host, expanded), "Explorer context menu containing Properties")
    settle(.3)
    menu, count, points = info
    note(f"F10-21 actual Explorer menu entries={count} FlyPin matches={len(points)} expected={int(enabled)}")
    require(explorer(host) and u.GetForegroundWindow() in (host, menu) and popup(host) == info,
            "Explorer context menu or owner changed")
    require(len(points) == int(enabled), "Unexpected presence or absence of FlyPin shell command")
    if not enabled:
        send_key(0x1b)
        send_key(0x1b, True)
        wait(lambda: not popup(host), "dismiss verified Explorer menu after removal")
        return
    verify_registration()
    point = points[0]
    require(u.SetCursorPos(*point), "Cannot position cursor on FlyPin verb")
    settle(.13)
    cursor = w.POINT()
    win.desktop()
    require(u.GetCursorPos(c.byref(cursor)) and (cursor.x, cursor.y) == point
            and u.GetAncestor(ptr(u.WindowFromPoint(cursor)), 2) == menu and u.GetForegroundWindow() in (host, menu)
            and explorer(host) and popup(host) == info, "Refusing click on changed menu")
    u.mouse_event(2, 0, 0, 0, 0)
    u.mouse_event(4, 0, 0, 0, 0)
    wait(lambda: not popup(host), "Explorer menu closed after physical click")


def application_window(title):
    matches = [h for h, value in win.visible() if value == title]
    return matches[0] if len(matches) == 1 else None


def open_inside():
    step("internal Ctrl+O")
    (app / "show-workbench").touch(exist_ok=False)
    host = wait(lambda: application_window("FlyPin · 截图与复拍"), "existing workbench became visible")
    require(pid(host) == win.process.pid and "workbench" in events(), "Unverified workbench")
    if u.GetForegroundWindow() != host:
        u.SetForegroundWindow(ptr(host))
    wait(lambda: u.GetForegroundWindow() == host, "workbench foreground before Ctrl+O")
    win.press(host, 0x4f, ctrl=True)
    title = "打开图片或截图记录"
    dialog = wait(lambda: application_window(title), "native Open image dialog", 10)
    wait(lambda: u.GetForegroundWindow() == dialog, "foreground file picker")
    win.focus(dialog)
    require(kind(dialog) == "#32770" and u.GetWindow(ptr(dialog), 4) == host,
            "Open dialog does not belong to our workbench")
    root = ui.ElementFromHandle(dialog)

    def filename_edit():
        for box in find(root, 30011, "1148"):  # File name combo
            edits = [box] if box.CurrentControlType == 50004 else find(box, 30003, 50004)
            if len(edits) == 1 and edits[0].CurrentProcessId == win.process.pid:
                return edits[0]
    edit = wait(filename_edit, "native file-name edit under control 1148")
    value = edit.GetCurrentPattern(10002).QueryInterface(api.IUIAutomationValuePattern)
    win.focus(dialog)
    value.SetValue(str(picture))
    wait(lambda: value.CurrentValue == str(picture), "exact Chinese filename in own dialog")
    buttons = [b for b in find(root, 30011, "1") if b.CurrentControlType == 50000
               and b.CurrentIsEnabled and b.CurrentProcessId == win.process.pid]
    require(len(buttons) == 1 and value.CurrentValue == str(picture), "Ambiguous native Open button")
    win.focus(dialog)
    buttons[0].GetCurrentPattern(10000).QueryInterface(api.IUIAutomationInvokePattern).Invoke()
    wait(lambda: "opened 316x178-exact pins=1 documents=0" in events(),
         "internal Open loads exact pixels without adding a pin", 12)
    settle(.3)
    require(events().count("pin-opened") == 1 and "editor" not in events()
            and application_window("FlyPin · 截图与复拍") == host and application_window("FlyPin 贴图"),
            "Internal Open changed the pin or opened another editor")
    note("PASS F10-21 native Ctrl+O opened the same PNG in the workbench, 56248 pixels matched, original pin retained")


def run():
    step("launch isolated resident")
    env = os.environ.copy()
    env["FLYPIN_EXPLORER_OBSERVE"] = "1"
    proc = win.process = sp.Popen([str(exe)], cwd=app, env=env, stdin=sp.DEVNULL,
                                  stdout=sp.DEVNULL, stderr=sp.DEVNULL)
    proc.folder = app
    try:
        wait(lambda: "resident ordinaryPin=False" in events(), "fresh resident without automatic pins", 15)
        require(win.stage(None) and "workbench" not in events() and "editor" not in events(),
                "Unexpected editor before Explorer action")
        sequence = u.GetClipboardSequenceNumber()
        step("register product verb")
        try:
            registration(True)
            step("Explorer single image")
            explorer_menu(True)
            step("observe actual pinned image")
            wait(lambda: "pinned 316x178-exact hidden=True empty=True documents=0" in events(),
                 "single exact topmost pin without editor", 14)
            settle(.4)
            pin = application_window("FlyPin 贴图")
            require(pin and len(win.visible()) == 1 and u.GetWindowLongW(ptr(pin), -20) & 8
                    and events().count("pin-opened") == 1 and "workbench" not in events() and "editor" not in events(),
                    "Expected only a single native topmost pin")
            note("PASS F10-21 actual Explorer single-image menu, sole topmost pin, all 56248 pixels matched, zero editors")
            open_inside()
        finally:
            if present(verb):
                verify_registration()
                registration(False)
            require(not present(verb), "Explorer action not removed")
        step("verify product opt-out in Explorer")
        explorer_menu(False)
        require(sequence == u.GetClipboardSequenceNumber(), "Unexpected clipboard change")
        note("PASS F10-21 checked the same Chinese file menu after opt-out, no FlyPin action, clipboard unchanged")
    finally:
        note("F10-21 observed " + "; ".join(events()))
        if proc.poll() is None:
            proc.terminate()
        proc.wait(timeout=5)
        win.process = None


def main():
    global ui, api, automation
    require(exe.resolve(strict=True) == exe and not (app / "env").exists() and not (app / "input-events.txt").exists()
            and all((app / f).is_file() for f in ("FlyPin.Save.dll", "hostfxr.dll", "coreclr.dll")),
            "Fresh self-contained app with the Explorer observer required")
    require(not present(verb) and all(not present("SystemFileAssociations\\." + ext + "\\shell\\FlyPin.PinImage")
            for ext in ("jpg", "jpeg", "bmp", "png", "gif", "tif", "tiff", "ico")),
            "Refusing to touch existing FlyPin registration")
    u.SetProcessDpiAwarenessContext(ptr(-4))
    win.desktop()
    require(u.GetSystemMetrics(80) == 1 and u.GetShellWindow(), "Single Explorer desktop required")
    api = comtypes.client.GetModule("UIAutomationCore.dll")
    ui = comtypes.client.CreateObject(api.CUIAutomation, interface=api.IUIAutomation)
    automation = comtypes.client.CreateObject("Shell.Application", dynamic=True)
    folder.mkdir()
    fixture = Image.new("RGB", (316, 178))
    for i, color in enumerate(win.colors):
        x, y = (i & 1)*158, (i >> 1)*89
        fixture.paste(color, (x, y, x+158, y+89))
    fixture.save(picture)
    run()


if __name__ == "__main__":
    try:
        main()
    except Exception as error:
        detail = str(error) if type(error) is RuntimeError else type(error).__name__
        note(f"FAIL F10-21 phase={phase} detail={detail} code={getattr(error, 'hresult', None)}")
        sys.exit(1)

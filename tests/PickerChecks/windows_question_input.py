"""F08-14/16 on a disposable hosted Windows desktop. Only local fixture data."""
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import threading

sys.path.insert(0, str(Path(__file__).resolve().parent))
import windows_tray_input as tray  # checks hosted VM before any desktop operations
from windows_tray_input import win, u, wait, settle, pid, note, require, events, press
from windows_question_edge import edge_page


def question(**expected):
    for line in reversed(events()):
        if line.startswith("question "):
            fields = dict(item.split("=") for item in line.split()[1:])
            if all(fields.get(key) == str(value) for key, value in expected.items()):
                return fields
            return None


def exercise(page, route, sw, sh):
    screen = route == "fullscreen"
    from_chat = route == "chat"
    browser = page.hwnd
    source_pid = pid(browser)
    before = u.GetClipboardSequenceNumber()
    chat = wait(lambda: next((h for h, title in win.visible() if title == "FlyPin · 截图问答"), None),
                "offline question document", 15)
    wait(lambda: question(valid=True, queued=0, draft="same", selecting=False), "empty offline queue")
    require(source_pid and source_pid != win.process.pid and len(win.visible()) == 1,
            "Expected independent browser and a single chat")

    def verify(target):
        win.desktop()
        require(u.GetForegroundWindow() == target, "Foreground changed away from fixture")
        if target == browser:
            require(pid(browser) == source_pid, "Wrong browser instance")
            page.counts()  # verifies the unique local document
        else:
            require(pid(target) == win.process.pid, "Expected a FlyPin-owned target")

    # Allow only this run's identified Edge window alongside FlyPin for the
    # duration of this test. The shared drag and key helpers call both guards.
    win.focus = tray.focus = verify

    def interact(where, owner, wheel=None):
        verify(owner)
        if where == "web":
            pt = (112, sh//2)
            target_pid = source_pid
        else:
            pt = tray.coords(question(), where)
            target_pid = win.process.pid
        require(0 < pt[0] < sw and 0 < pt[1] < sh, "Target outside display")
        require(u.SetCursorPos(*pt), "Cannot place pointer")
        settle(.14)
        verify(owner)
        target = u.WindowFromPoint(w.POINT(*pt))
        require(pid(target) == target_pid and (where == "web" or target == chat),
                "Pointer is not over the expected document")
        if wheel is not None:
            u.mouse_event(0x0800, 0, 0, wheel, 0)
        else:
            u.mouse_event(2, 0, 0, 0, 0)
            u.mouse_event(4, 0, 0, 0, 0)
        settle(.25)

    if from_chat:
        if u.GetForegroundWindow() != chat:
            interact("box", browser)
        wait(lambda: u.GetForegroundWindow() == chat and question(focused=True), "chat draft keyboard focus")
    elif u.GetForegroundWindow() != browser:
        page.activate()
    origin = chat if from_chat else browser
    verify(origin)
    wait(lambda: question(passive=screen), "question activation mode")
    settle(.4)
    counts = page.counts()
    note(f"{route} initial question and foreground verified, passive={screen}")

    def shot(send, total):
        verify(origin)
        start = len(events())
        press(origin, 0x70)
        def ready():
            current = win.visible()
            handle = next((h for h, title in current if title == win.picker_title), None)
            if (handle and len(current) == 2 and chat in [h for h, _ in current]
                    and u.GetForegroundWindow() == (browser if screen else handle)
                    and question(selecting=True) and tray.state(since=start, passive=str(screen))):
                return handle
        picker = wait(ready, "F1 over local document, one picker and visible chat", 12)
        owner = browser if screen else picker
        tray.drag(picker, sw, sh, (win.x, win.y), (win.x+240, win.y+180), first=True, foreground=owner)
        wait(lambda: tray.state(since=start, rect="144,144,240,180", passive=str(screen)),
             "question selection retained after mouse-up")
        verify(owner)
        press(owner, 0x0d if send else 0x1b)
        def finished():
            windows = win.visible()
            result = question(selecting=False, queued=total, draft="same", valid=True)
            return (len(windows) == 1 and windows[0][0] == chat and result and
                    (send or result["cancelled"] == "True"))
        wait(finished, "one screenshot queued or no queue change on cancellation")
        settle(.35)
        require(finished() and sum(x.startswith("closing ") for x in events()[start:]) == 1 and
                u.GetClipboardSequenceNumber() == before and page.counts() == counts,
                "Duplicate selection, clipboard change or browser command leak")
        if screen or not send or from_chat:
            verify(origin)
        if from_chat:
            require(question(focused=True), "Draft focus missing after capture")
        note(f"{route} {'Enter' if send else 'Esc'} queued={total} 240x180 draft retained, "
             "no clipboard change or key leak")

    if not screen:
        shot(False, 0)
        shot(True, 1)
        note(f"PASS F08-14 {route} cancel and continue, one screenshot queued")
        return

    shot(True, 1)
    def scroll_both():
        old_y = page.position()
        offset = int(wait(lambda: question() if int(question()["offset"]) > 0 else None,
                          "scrollable transcript")["offset"])
        interact("web", browser, -120)
        wait(lambda: page.position() > old_y, "web scroll delivered")
        settle(.5)
        new_y = page.position()
        require(int(question()["offset"]) == offset, "Web scroll moved transcript")
        interact("view", browser, 120)
        wait(lambda: int(question()["offset"]) < offset, "chat scroll delivered")
        verify(browser)
        require(page.position() == new_y, "Transcript scroll reached browser")
        note(f"fullscreen web Y {old_y}->{new_y}, transcript Y {offset}->{question()['offset']}, "
             "keyboard remains with browser")
    scroll_both()
    shot(True, 2)
    scroll_both()
    page.toggle_fullscreen()
    wait(lambda: question(passive=False, queued=2), "chat returns to normal after exiting F11")
    interact("box", browser)
    wait(lambda: question(focused=True) and u.GetForegroundWindow() == chat, "draft reactivated by click")
    press(chat, 0x5a)
    wait(lambda: question(draft="edited", valid=True, queued=2), "real typed character after fullscreen")
    require(u.GetClipboardSequenceNumber() == before, "Clipboard changed unexpectedly")
    note("PASS F08-16 two full screen F1/Enter captures, independent scrolling and restored typing")


def run(route, sw, sh):
    scratch = tray.session / route
    app = shutil.copytree(tray.publish, scratch / "app")
    env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC") if k in os.environ}
    env.update(TEMP=str(scratch), TMP=str(scratch), USERPROFILE=str(scratch), LOCALAPPDATA=str(scratch),
               APPDATA=str(scratch), PATH=str(Path(env["SystemRoot"]) / "System32"), DOTNET_EnableDiagnostics="0",
               FLYPIN_INPUT_OBSERVE="1", FLYPIN_TRAY_OBSERVE="1", FLYPIN_TEST_QUESTION="1",
               FLYPIN_TEST_SOURCE_FOCUS="1")
    with edge_page(scratch / "browser") as page:
        if route == "fullscreen":
            page.toggle_fullscreen()
        note(f"{route} Edge fixture ready Y={page.position()}")
        original = win.focus
        proc = win.process = sp.Popen([str(app / "FlyPin.Save.exe")], cwd=app, env=env, stdin=sp.DEVNULL,
                                      stdout=sp.DEVNULL, stderr=sp.DEVNULL)
        proc.folder = app
        try:
            exercise(page, route, sw, sh)
        except Exception:
            for line in [s for s in events() if not s.startswith(("hover ", "tray "))][-16:]:
                note(f"{route} {line}")
            raise
        finally:
            win.focus = tray.focus = original
            if proc.poll() is None:
                proc.terminate()
            proc.wait(timeout=5)
            win.process = None


if __name__ == "__main__":
    routes = sys.argv[1:]
    require(routes and set(routes) <= {"web", "chat", "fullscreen"} and len(routes) == len(set(routes)),
            "Supply only pending question scenarios")
    require(tray.publish.resolve(strict=True) == tray.publish and not (tray.publish / "env").exists() and
            (tray.publish / "coreclr.dll").is_file(), "Expected new self-contained fixture")
    u.SetProcessDpiAwarenessContext(c.c_void_p(-4))
    win.desktop()
    sw, sh = u.GetSystemMetrics(0), u.GetSystemMetrics(1)
    require(sw >= 1024 and sh >= 720 and u.GetSystemMetrics(80) == 1, "Unexpected hosted display")
    failed = []
    for route in routes:
        watchdog = threading.Timer(90, win.abort, args=(route,))
        watchdog.daemon = True
        watchdog.start()
        try:
            run(route, sw, sh)
        except Exception as error:
            note(f"FAIL {route} {type(error).__name__} {error}")
            failed.append(route)
        finally:
            watchdog.cancel()
    require(not failed, "Unverified: " + ", ".join(failed))

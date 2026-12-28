"""Real Screenshot portal test in an isolated Sway session with native or Xwayland clients.

Run with a self-contained linux-x64 build directory. Requires Xvfb, xdotool,
Sway, PipeWire, portal backends wlr and gtk, grim, slurp and PIL.
FLYPIN_SWAY_MODE selects nested (default, Weston 13), legacy (Sway 1.9,
GTK 3 and Xwayland), or native (direct Wayland on a recent compositor).
"""

import io
import json
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
import traceback
from pathlib import Path
from xml.etree import ElementTree as ET
from zipfile import ZipFile

from PIL import Image, ImageChops, ImageGrab

recording = os.getenv("FLYPIN_SWAY_RECORD") in ("fixture", "portal", "scroll")
installed = os.getenv("FLYPIN_WLR_INSTALLED")
if not __debug__:
    sys.exit("Assertions must be enabled")
if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory(prefix="flypin-sway-") as tmp:
        home = Path(tmp)
        app = home / "portable"
        if installed:
            assert not recording and os.getenv("FLYPIN_SWAY_MODE") == "native"
            assert Path(installed).resolve(strict=True) == Path(sys.argv[1]).resolve() / "FlyPin.Save"
            app.mkdir()
            # Route the private D-Bus session explicitly. Slim images can lack
            # the desktop's system-wide preferred portal configuration.
            config = home / "config/xdg-desktop-portal/portals.conf"
            config.parent.mkdir(parents=True)
            config.write_text("[preferred]\ndefault=gtk\norg.freedesktop.impl.portal.Screenshot=wlr\n")
        else:
            shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("data", "plugin") if recording else shutil.ignore_patterns("env"))
            (app / "env/data").mkdir(parents=True)
        if not recording:
            # A document argument opens the workbench unless the user's file
            # preference requests a pin. Set only the isolated test profile.
            profile = home / "data/FlyPin/data" if installed else app / "env/data"
            profile.mkdir(parents=True, exist_ok=True)
            (profile / "open-as-pins").write_bytes(b"0")
            (profile / "close-to-tray").write_bytes(b"0")
        env = dict(
            os.environ,
            TMPDIR=tmp,
            HOME=tmp,
            XDG_RUNTIME_DIR=tmp,
            XDG_CONFIG_HOME=tmp + "/config",
            XDG_DATA_HOME=tmp + "/data",
            XDG_CACHE_HOME=tmp + "/cache",
            XDG_CURRENT_DESKTOP="sway",
            XDG_SESSION_TYPE="wayland",
            WAYLAND_DISPLAY="wayland-1",
            PYTHONPATH=str(Path(Image.__file__).parents[1]),
            WLR_BACKENDS="x11,headless" if recording else "x11",
            WLR_HEADLESS_OUTPUTS="1",
            WLR_RENDERER="pixman",
            WLR_LIBINPUT_NO_DEVICES="1",
        )
        for key in (
            "DBUS_STARTER_ADDRESS",
            "DISPLAY",
            "WAYLAND_SOCKET",
            "DBUS_SESSION_BUS_ADDRESS",
            "SWAYSOCK",
        ):
            env.pop(key, None)
        child = sp.run(
            [
                "xvfb-run",
                "-a",
                "-s",
                "-screen 0 1440x1000x24 -nolisten tcp",
                "bash",
                "-c",
                'export OUTER_SCREEN="$DISPLAY"; unset DISPLAY; exec dbus-run-session -- "$@"',
                "private",
                sys.executable,
                "-Bu",
                str(Path(__file__).resolve()),
                "--child",
                tmp,
            ],
            env=env,
            cwd=app,
            timeout=110 if installed else 90 if recording else 55,
            check=False,
        )
    sys.exit(child.returncode)
home = Path(sys.argv[2])
assert (
    sys.argv[1] == "--child"
    and home.name.startswith("flypin-sway-")
    and Path.cwd() == home / "portable"
)
outer = dict(os.environ, DISPLAY=os.environ["OUTER_SCREEN"])
outer.pop("WAYLAND_DISPLAY")
profile = home / "data/FlyPin/data" if installed else Path.cwd() / "env/data"
workbench = "截图与复拍"


def portal_state():
    log = home / "bus.log"
    trace = log.read_text(errors="replace") if log.exists() else ""
    return trace.count("member=Screenshot\n"), re.findall(r"member=Response\s+uint32 (\d+)", trace)


def portal_failure(kind, error, tb):
    frame = traceback.extract_tb(tb)[-1]
    summary = f"{kind.__name__}: {error} at {frame.name}:{frame.lineno} {frame.line}"
    print(f"FLYPIN_PORTAL_FAILURE {summary.splitlines()[0][:470]} requests/responses={portal_state()}", flush=True)
    sys.__excepthook__(kind, error, tb)


if installed:
    sys.excepthook = portal_failure


def wait_until(label, check, timeout=10):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        value = check()
        if value:
            return value
        time.sleep(0.12)
    raise TimeoutError(label)


def event(*args):
    sp.run(["xdotool", *map(str, args)], env=outer, check=True, timeout=5)
    time.sleep(0.5)


def screen():
    return ImageGrab.grab(xdisplay=outer["DISPLAY"]).convert("RGB")


def question():
    return wait_until("original teal thumbnail and question draft", draft_pixels, 9)


def draft_pixels():
    im = screen()
    # The 520 x 630 question window can move when Weston maps it again.
    # Its 48 x 34 teal attachment is a stable anchor across themes, including
    # when the editor behind it shows the same image at a much larger size.
    red, green, blue = im.split()
    zero = red.point(lambda value: 255 if value <= 2 else 0)
    teal = lambda value: 255 if abs(value - 128) <= 2 else 0
    mask = ImageChops.multiply(zero, ImageChops.multiply(green.point(teal), blue.point(teal)))
    for run in re.finditer(rb"(?<!\xff)\xff{38,54}(?!\xff)", mask.tobytes()):
        y, x = divmod(run.start(), im.width)
        if y < 425 or x + 460 >= im.width or y + 82 >= im.height:
            continue
        if mask.getpixel((x + 18, y - 1)) or mask.getpixel((x + 18, y + 37)):
            continue
        if mask.crop((x + 4, y + 3, x + 35, y + 31)).getextrema() != (255, 255):
            continue
        # Read text inside the 54px draft row, apart from the blinking caret
        # and corners. The queue is independent of the editable follow-up.
        draft = im.crop((x + 17, y + 52, x + 48, y + 80)).tobytes()
        queue = im.crop((x + 77, y - 420, x + 455, y - 396)).convert("L")
        return draft, queue
    return None


def check_question(expected_draft, empty_queue, queued):
    actual, queue = question()
    assert actual == expected_draft, "The typed follow-up changed"
    diff = ImageChops.difference(empty_queue, queue)
    changed = sum(diff.histogram()[18:])
    assert (changed > 50) == queued, ("Queue controls did not match capture state", queued, changed)


def verify_selection():
    # F1 creates a separate screenshot turn in 1.0.1. Its preview is not a
    # second draft attachment. Verify the selected portal pixels in history.
    archives = sorted((profile / "history").glob("*.flypin"))
    assert len(archives) == 1, ("Expected exactly one non-cancelled capture", len(archives))
    with ZipFile(archives[0]) as bundle:
        anchor = ET.fromstring(bundle.read("review.xml")).find("Anchor")
        assert anchor is not None and anchor.findtext("CaptureSource") == "portal"
        def dimensions(tag):
            return tuple(int(anchor.findtext(tag + "/" + field)) for field in ("Width", "Height"))
        frame = dimensions("Frame")
        selected = dimensions("Selection")
        assert all(20 < size < extent for size, extent in zip(selected, frame)), (selected, frame)
        with Image.open(io.BytesIO(bundle.read("baseline.png"))) as pixels:
            assert pixels.size == selected, (pixels.size, selected)
            colors = pixels.convert("RGB").getcolors(maxcolors=4096)
            assert colors and max(colors)[1] == (222, 75, 37) and max(colors)[0] >= .95 * pixels.width * pixels.height, (
                "Missing solid portal selection", pixels.size, max(colors) if colors else None)
    print("PASS selected portal pixels", selected, "within", frame)


def focused_window():
    tree = json.loads(sp.check_output(["swaymsg", "-t", "get_tree", "-r"], timeout=4))
    remaining = [tree]
    while remaining:
        node = remaining.pop()
        if node.get("focused") and node.get("shell"):
            return node
        remaining.extend(node.get("nodes", []) + node.get("floating_nodes", []))
    return {}


def sway_command(command):
    answers = json.loads(
        sp.check_output(["swaymsg", "-r", command], text=True, timeout=4)
    )
    assert answers and all(a["success"] for a in answers), answers
    time.sleep(0.4)


def wait_window(app, title, timeout=12):
    expected = "xwayland" if mode == "legacy" else "xdg_shell"
    end = time.monotonic() + timeout
    while True:
        if app.poll() is not None:
            raise RuntimeError(f"FlyPin exited {app.returncode} waiting for {title}")
        window = focused_window()
        if (window.get("pid") == app.pid and window.get("shell") == expected
                and title in (window.get("name") or "")):
            return window
        if time.monotonic() >= end:
            actual = {k: window.get(k) for k in ("pid", "name", "shell", "id")}
            raise TimeoutError(f"Expected focused {expected} {app.pid} {title}, saw {actual}")
        time.sleep(.12)


def round_trip(app, title):
    before = wait_window(app, title)
    for number in (2, 1):
        sway_command(f"workspace number {number}")
        spaces = json.loads(
            sp.check_output(
                ["swaymsg", "-r", "-t", "get_workspaces"], text=True, timeout=4
            )
        )
        assert [w["num"] for w in spaces if w["focused"]] == [number]
        if number == 2:
            assert not focused_window()
    assert wait_window(app, title)["id"] == before["id"]
    print("PASS workspace 1-2-1", before["name"], before["id"])


def wait_picker(number):
    if not installed:
        time.sleep(1.8)
        return

    def picking():
        count, codes = portal_state()
        if len(codes) >= number:
            raise RuntimeError(f"Portal #{number} already responded {codes} before selection")
        return count == number and sp.run(["pgrep", "-x", "slurp"], stdout=sp.DEVNULL, timeout=2).returncode == 0

    wait_until(f"wlr selection #{number} with slurp", picking, 12)
    time.sleep(.35)  # Allow the new layer surface to receive keyboard / pointer focus.


def test(app):
    if mode != "nested":
        window = wait_window(app, workbench, 25)
        print("PASS FlyPin window", window["shell"], app.pid)

    # Wait for the source to finish loading, not just a mapped, empty window.
    def loaded():
        image = screen()
        return any(image.getpixel((x, y)) == (0, 128, 128)
                   for y in range(140, image.height - 80, 10)
                   for x in range(150, image.width - 150, 10))

    wait_until("teal source in editor", loaded, 12)
    event("key", "ctrl+shift+q")
    if mode != "nested":
        wait_window(app, "截图问答")
    empty, empty_queue = question()
    event("type", "FlyPin-test")
    draft, _ = question()
    assert draft != empty, "The initial question draft did not accept input"
    if mode != "nested":
        round_trip(app, "截图问答")
        check_question(draft, empty_queue, False)
    event("key", "F1")
    wait_picker(1)
    event("key", "Escape")
    wait_until("portal cancellation", lambda: len(portal_state()[1]) >= 1)
    if mode != "nested":
        wait_window(app, "截图问答")
    check_question(draft, empty_queue, False)
    assert not list((profile / "history").glob("*.flypin"))
    print("PASS cancelled system selection, draft and single attachment retained")
    event("key", "F1")
    wait_picker(2)
    event(
        "mousemove",
        300,
        200,
        "mousedown",
        1,
        "sleep",
        0.2,
        "mousemove",
        940,
        680,
        "sleep",
        0.3,
        "mouseup",
        1,
    )
    wait_until("portal screenshot response", lambda: len(portal_state()[1]) >= 2)
    count, codes = portal_state()
    print("Portal responses", codes)
    assert len(codes) == 2 and codes[0] != "0" and codes[1] == "0", codes
    assert count == 2, count
    if mode != "nested":
        round_trip(app, "选择截图区域")
    else:
        time.sleep(.8)
    # Slurp authorised the source. Now draw a smaller region in FlyPin.
    # Releasing must keep the selection and toolbar until explicit Enter.
    event("mousemove", 475, 330, "mousedown", 1, "sleep", .2,
          "mousemove", 920, 640, "sleep", .2, "mouseup", 1)
    if mode != "nested":
        wait_window(app, "选择截图区域", 3)
    def staged():
        view = screen()
        return (view.getpixel((690, 490)) == (222, 75, 37) and
                view.getpixel((420, 490)) != (222, 75, 37))

    wait_until("unshaded selection over a dimmed portal image", staged, 5)
    assert not list((profile / "history").glob("*.flypin")), "Release committed before Enter"
    event("key", "Return")
    if mode != "nested":
        wait_window(app, "截图问答")
    check_question(draft, empty_queue, True)
    verify_selection()
    event("key", "Home", "X")
    edited, _ = question()
    assert edited != draft, "The restored draft was not editable"
    event("key", "BackSpace", "End")
    check_question(draft, empty_queue, True)
    if mode != "nested":
        round_trip(app, "截图问答")
        check_question(draft, empty_queue, True)
        chat = focused_window()
        sway_command(f"[con_id={chat['id']}] kill")
        editor = wait_window(app, workbench)
        assert editor.get("pid") == app.pid and editor["id"] != chat["id"], editor.get(
            "name"
        )
        assert workbench in editor["name"] and "保存图片" not in editor["name"]
        wait_until("original teal document in restored workbench", loaded, 6)
        print("PASS closed chat via compositor", editor["name"])
        sway_command(f"[con_id={editor['id']}] kill")
        assert app.wait(timeout=6) == 0
        print("PASS closed editor via compositor")
    print(
        "PASS real wlr screenshot queued, original attachment and editable draft preserved"
    )


def check_legacy_startup():
    display = (home / "display").read_text().strip()
    print("Xwayland DISPLAY", display)
    assert display and display != outer["DISPLAY"]
    with sp.Popen(
        ["./FlyPin.Save", home / "sample.png"], stderr=sp.PIPE, text=True
    ) as direct:
        try:
            for _ in range(60):
                tree = sp.check_output(["swaymsg", "-t", "get_tree", "-r"], text=True)
                if "FlyPin 启动失败" in tree:
                    break
                assert direct.poll() is None
                time.sleep(0.1)
            else:
                raise AssertionError("Startup hint not shown")
            event("key", "Escape")
            error = direct.communicate(timeout=5)[1]
            print(error[:440])
            assert (
                direct.returncode == 1
                and "xdg_wm_base" in error
                and "Xwayland" in error
            )
            print("PASS unsupported Wayland startup dialog and controlled exit")
        finally:
            direct.terminate()
    # GTK cannot open the X11 backend when the process has no DISPLAY.
    terminal = sp.run(
        ["./FlyPin.Save", home / "sample.png"],
        check=False,
        env=dict(os.environ, GDK_BACKEND="x11"),
        capture_output=True,
        text=True,
        timeout=6,
    )
    assert (
        terminal.returncode == 1
        and "Xwayland" in terminal.stderr
        and "xdg_wm_base" in terminal.stderr
    )
    print("PASS terminal recovery hint without a usable GTK display")
    return display


def run_client(env):
    if installed:
        sp.run(["gdbus", "call", "--session", "--dest", "org.freedesktop.portal.Desktop",
                "--object-path", "/org/freedesktop/portal/desktop", "--method",
                "org.freedesktop.DBus.Properties.Get", "org.freedesktop.portal.Screenshot",
                "version"], timeout=18, check=True)
    with sp.Popen(
        [installed or "./FlyPin.Save", home / "sample.png"],
        env=env,
    ) as app:
        try:
            with (
                (home / "bus.log").open("w") as log,
                sp.Popen(
                    [
                        "stdbuf",
                        "-oL",
                        "dbus-monitor",
                        "--session",
                        "interface='org.freedesktop.portal.Screenshot',member='Screenshot'",
                        "interface='org.freedesktop.portal.Request',member='Response'",
                    ],
                    stdout=log,
                ) as monitor,
            ):
                try:
                    test(app)
                finally:
                    monitor.terminate()
        finally:
            app.terminate()


def nested_client():
    (home / "weston.ini").write_text(
        "[shell]\nbackground-color=0xffde4b25\npanel-position=none\nlocking=false\n"
    )
    with sp.Popen(
        [
            "weston",
            "--backend=wayland-backend.so",
            "--renderer=pixman",
            "--width=1360",
            "--height=900",
            "--socket=inner",
            "--config=" + str(home / "weston.ini"),
        ]
    ) as weston:
        try:
            time.sleep(1)
            assert (home / "inner").is_socket()
            run_client(dict(os.environ, WAYLAND_DISPLAY="inner"))
        finally:
            time.sleep(0.3)
            weston.terminate()


mode = os.environ.get("FLYPIN_SWAY_MODE", "nested")
assert mode in ("nested", "legacy", "native")
assert not recording or mode == "native"
x11 = (
    "xwayland force\nexec printenv DISPLAY > $HOME/display"
    if mode == "legacy"
    else "xwayland disable"
)
(home / "config.sway").write_text(
    x11
    + "\noutput * mode 1440x1000 bg #de4b25 solid_color\nfor_window [all] floating enable, border none, move position center\n"
)
Image.new("RGB", (123, 87), "teal").save(home / "sample.png")
with (
    sp.Popen(["pipewire"]) as audio,
    sp.Popen(["sway", "-c", home / "config.sway"], env=outer) as sway,
):
    try:
        wait_until("private Sway display", lambda:
                   (home / "wayland-1").is_socket() and next(home.glob("sway-ipc*.sock"), None))

        event("mousemove", 720, 500)
        xid = (
            sp.check_output(
                ["xdotool", "getmouselocation", "--shell"], env=outer, text=True
            )
            .split("WINDOW=")[1]
            .strip()
        )
        event("windowfocus", xid)
        os.environ["SWAYSOCK"] = str(next(home.glob("sway-ipc*.sock")))
        if mode == "legacy":
            run_client(dict(os.environ, DISPLAY=check_legacy_startup()))
        elif mode == "native":
            if os.getenv("FLYPIN_SWAY_RECORD") == "scroll":
                from verify_wlr_record import run_scroll
                sway_command("output HEADLESS-1 pos -1440 0")
                sway_command("output X11-1 pos 0 0")
                sway_command("focus output X11-1")
                run_scroll(home, event, focused_window)
            elif recording:
                from verify_wlr_record import run_recording
                run_recording(home, event, focused_window, sway_command)
            else:
                run_client(os.environ)
        else:
            nested_client()
    finally:
        sway.terminate()
        audio.terminate()

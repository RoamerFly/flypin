"""Real Screenshot portal test in an isolated Sway session with native or Xwayland clients.

Run with a self-contained linux-x64 build directory. Requires Xvfb, xdotool,
Sway, PipeWire, portal backends wlr and gtk, grim, slurp and PIL.
FLYPIN_SWAY_MODE selects nested (default, Weston 13), legacy (Sway 1.9,
GTK 3 and Xwayland), or native (direct Wayland on a recent compositor).
"""

import json
import os
import re
import shutil
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path

from PIL import Image, ImageGrab

recording = os.getenv("FLYPIN_SWAY_RECORD") in ("fixture", "portal", "scroll")
if not __debug__:
    sys.exit("Assertions must be enabled")
if len(sys.argv) == 2:
    with tempfile.TemporaryDirectory(prefix="flypin-sway-") as tmp:
        home = Path(tmp)
        app = home / "portable"
        shutil.copytree(sys.argv[1], app, ignore=shutil.ignore_patterns("data", "plugin") if recording else shutil.ignore_patterns("env"))
        (app / "env/data").mkdir(parents=True)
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
        sp.run(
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
            timeout=90 if recording else 55,
            check=True,
        )
    sys.exit()
home = Path(sys.argv[2])
assert (
    sys.argv[1] == "--child"
    and home.name.startswith("flypin-sway-")
    and Path.cwd() == home / "portable"
)
outer = dict(os.environ, DISPLAY=os.environ["OUTER_SCREEN"])
outer.pop("WAYLAND_DISPLAY")


def event(*args):
    sp.run(["xdotool", *map(str, args)], env=outer, check=True, timeout=5)
    time.sleep(0.5)


def screen():
    return ImageGrab.grab(xdisplay=outer["DISPLAY"]).convert("RGB")


def question(attached):
    im = screen()
    # Weston repositions the window on Show(). Locate the focused draft border.
    for y in range(120, im.height - 96):
        if not any(im.getpixel((i, y)) == (0, 120, 215) for i in (400, 800, 1200)):
            continue
        line = [x for x in range(im.width) if im.getpixel((x, y)) == (0, 120, 215)]
        if len(line) != 592:
            continue
        x = line[0] - 9
        if im.getpixel((x + 35, y - 70)) != (0, 128, 128):
            continue
        assert (im.getpixel((x + 135, y - 70)) == (222, 75, 37)) == attached
        return im.crop((x + 10, y + 8, x + 75, y + 33)).tobytes()
    raise AssertionError("Missing focused draft or original attachment")


def focused_window():
    tree = json.loads(sp.check_output(["swaymsg", "-t", "get_tree", "-r"]))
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


def round_trip(app, title):
    before = focused_window()
    assert before.get("pid") == app.pid and title in before["name"]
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
    assert focused_window().get("id") == before["id"]
    print("PASS workspace 1-2-1", before["name"], before["id"])


def test(app):
    time.sleep(2)
    if mode != "nested":
        window = focused_window()
        expected = "xwayland" if mode == "legacy" else "xdg_shell"
        assert window.get("pid") == app.pid and window.get("shell") == expected, (
            app.pid,
            window.get("pid"),
            window.get("shell"),
        )
        print("PASS FlyPin window", expected, app.pid)
    im = screen()
    button = next(
        (x, y)
        for y in range(0, 980, 5)
        for x in range(0, 1160, 5)
        if im.getpixel((x, y)) == (0, 117, 99)
        and im.getpixel((x + 270, y)) == (0, 117, 99)
    )
    # Find the two light buttons immediately before the blue Capture button.
    # Text metrics differ across distributions, so their x offsets can change.
    x, y = button
    for row in range(y - 585, y - 565):
        toolbar = "".join(
            "g"
            if im.getpixel((i, row)) == (237, 243, 242)
            else "b"
            if im.getpixel((i, row)) == (0, 120, 215)
            else "."
            for i in range(x - 180, x + 330)
        )
        match = re.search(r"(g{32,})[.]{4,24}g{32,}[.]{4,24}b{32,}", toolbar)
        if match:
            center = x - 180 + (match.start(1) + match.end(1)) // 2
            event("mousemove", center, row + 12, "sleep", 0.15, "click", 1)
            print("Clicked question button", center, row + 12)
            break
    else:
        raise AssertionError("Missing question toolbar button")
    time.sleep(0.8)
    empty = question(False)
    event("type", "FlyPin-test")
    draft = question(False)
    assert draft != empty
    if mode != "nested":
        round_trip(app, "截图问答")
        assert question(False) == draft
    event("key", "F1")
    time.sleep(1.8)
    event("key", "Escape")
    time.sleep(1)
    assert question(False) == draft
    print("PASS cancelled system selection, draft and single attachment retained")
    event("key", "F1")
    time.sleep(1.8)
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
    time.sleep(1)
    trace = (home / "bus.log").read_text()
    codes = re.findall(r"member=Response\s+uint32 (\d+)", trace)
    print("Portal responses", codes)
    assert len(codes) == 2 and codes[0] != "0" and codes[1] == "0"
    assert trace.count("member=Screenshot\n") == 2
    if mode != "nested":
        round_trip(app, "选择截图区域")
    event("key", "Return")
    time.sleep(1)
    assert question(True) == draft
    event("key", "Home", "X")
    assert question(True) != draft
    event("key", "BackSpace", "End")
    assert question(True) == draft
    if mode != "nested":
        round_trip(app, "截图问答")
        assert question(True) == draft
        chat = focused_window()
        sway_command(f"[con_id={chat['id']}] kill")
        editor = focused_window()
        assert editor.get("pid") == app.pid and editor["id"] != chat["id"], editor.get(
            "name"
        )
        assert "保存图片" in editor["name"]
        print("PASS closed chat via compositor", editor["name"])
        sway_command(f"[con_id={editor['id']}] kill")
        assert app.wait(timeout=6) == 0
        print("PASS closed editor via compositor")
    print(
        "PASS real wlr screenshot attached, original attachment and editable draft preserved"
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
    with sp.Popen(
        ["./FlyPin.Save", home / "sample.png"],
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
        time.sleep(1)
        assert (home / "wayland-1").is_socket()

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

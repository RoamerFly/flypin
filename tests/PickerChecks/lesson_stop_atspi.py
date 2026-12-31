"""Only the native sharing button of the tagged, isolated Chromium window."""
import os
from pathlib import Path
import re
import sys
import time

import gi
gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def verify():
    env = os.environ
    require(env.get("RUNNER_ENVIRONMENT") == "github-hosted" and env.get("GITHUB_ACTIONS") == "true"
            and env.get("FLYPIN_BUILD_ONLY") == "1" and os.geteuid() and env.get("DBUS_SESSION_BUS_ADDRESS")
            and env.get("AT_SPI_BUS_ADDRESS", "").startswith("unix:")
            and re.fullmatch("FlyPinFixture-[0-9a-f]{32}", tag), "expected a private desktop bus and fixture")
    if env.get("XDG_SESSION_TYPE") == "wayland":
        require(not env.get("DISPLAY") and env.get("WAYLAND_DISPLAY") == "flypin-lesson"
                and (Path(env["XDG_RUNTIME_DIR"])/"flypin-lesson").is_socket(), "expected private Weston")
    else:
        require(env.get("XDG_SESSION_TYPE") == "x11" and env.get("DISPLAY", "").startswith(":")
                and "xvfb-run." in env.get("XAUTHORITY", ""), "expected Xvfb")
    process = Path("/proc")/str(pid)
    args = (process/"cmdline").read_bytes().split(b"\x00")
    require(pid > 1 and process.stat().st_uid == os.geteuid() and
            (process/"exe").resolve(strict=True).name in {"chrome", "chromium", "chrome-for-testing"}
            and ("--auto-select-tab-capture-source-by-title="+tag).encode() in args
            and ("--ozone-platform="+env["XDG_SESSION_TYPE"]).encode() in args
            and any(a.startswith(b"--user-data-dir=") for a in args), "wrong browser PID or profile")


def children(node):
    count = node.get_child_count()
    require(0 <= count <= 800, "unexpected browser UI size")
    for i in range(count):
        child = node.get_child_at_index(i)
        if child is not None:
            yield child


def enabled(button):
    states = button.get_state_set()
    return (button.get_process_id() == pid and button.get_role() == Atspi.Role.PUSH_BUTTON
            and (button.get_name() or "").strip().casefold() == "stop sharing"
            and all(states.contains(s) for s in (Atspi.StateType.SHOWING, Atspi.StateType.VISIBLE,
                                                 Atspi.StateType.ENABLED, Atspi.StateType.SENSITIVE)))


def scan():
    apps = [a for a in children(Atspi.get_desktop(0)) if a.get_process_id() == pid]
    windows = [w for app in apps for w in children(app)
               if w.get_role() in (Atspi.Role.FRAME, Atspi.Role.WINDOW) and tag in (w.get_name() or "")]
    detail = f"apps={len(apps)} tagged={len(windows)}"
    if len(windows) != 1:
        return None, detail
    todo = [(windows[0],0)]
    hits, roles = [], {}
    visited = buttons = 0
    while todo:
        node,depth = todo.pop()
        visited += 1
        require(visited < 1200 and depth < 40, "incomplete browser UI walk")
        role = node.get_role()
        if role in (Atspi.Role.DOCUMENT_WEB, Atspi.Role.DOCUMENT_FRAME) or node.get_process_id() != pid:
            continue
        if role == Atspi.Role.PUSH_BUTTON:
            buttons += 1
            name = (node.get_name() or "").strip().casefold()
            if "shar" in name:
                roles[name[:48]] = [s.value_nick for s in node.get_state_set().get_states()]
            if enabled(node):
                hits.append(node)
        todo.extend((child,depth+1) for child in children(node))
    detail += f" nodes={visited} buttons={buttons} matches={len(hits)} sharing={roles}"
    return (windows[0],hits[0]) if len(hits)==1 else None, detail


if __name__ == "__main__":
    pid,tag = int(sys.argv[1]),sys.argv[2]
    verify()
    Atspi.init()
    stop = time.monotonic()+6
    while True:
        while GLib.MainContext.default().iteration(False):
            pass
        found,info = scan()
        if found or time.monotonic() >= stop:
            print("AT-SPI",info,flush=True)
            break
        time.sleep(.24)
    require(found, "missing unique browser Stop sharing")
    window,button = found
    verify()
    window.clear_cache()
    button.clear_cache()
    require(window.get_process_id()==pid and tag in window.get_name() and enabled(button),
            "tagged browser or control changed")
    action = button.get_action_iface()
    require(action is not None, "no Stop sharing action")
    names = [action.get_action_name(i) for i in range(action.get_n_actions())]
    print("Native Stop sharing actions",names,flush=True)
    indexes = [i for i,n in enumerate(names) if n.casefold() in ("click","press","activate")]
    require(len(indexes)==1 and action.do_action(indexes[0]), "AT-SPI action failed")
    print("AT-SPI invoked tagged browser Stop sharing",flush=True)

"""Run the question probes on a private headless Weston and check window teardown."""

import os
import re
import subprocess
import sys
import tempfile
import time
from pathlib import Path


def views():
    graph = subprocess.check_output(
        ["weston-debug", "scene-graph"], text=True, timeout=2
    )
    if "Weston scene graph" not in graph or "headless" not in graph:
        raise RuntimeError("Missing headless scene graph")
    return sorted(
        line.strip() for line in graph.splitlines() if line.strip().startswith("View ")
    )


def wait_for_desktop(baseline=None):
    start = time.monotonic()
    initial = None
    while True:
        current = views()
        if initial is None:
            initial = current
        if baseline is None:
            # Wait for the shell to finish its own startup fade.
            if any("background for output" in v for v in current) and all(
                "panel for output" in v or "background for output" in v for v in current
            ):
                return current
        elif current == baseline:
            elapsed = int((time.monotonic() - start) * 1000)
            print(
                f"PASS Weston desktop restored in {elapsed} ms, initial extra views={len(initial) - len(baseline)}"
            )
            return current
        if time.monotonic() - start > 5:
            raise RuntimeError(
                f"Desktop did not settle: baseline={baseline} current={current}"
            )
        time.sleep(0.05)


def run_probe(command, baseline):
    seen = set()
    with subprocess.Popen(["dbus-run-session", "--", *command]) as probe:
        try:
            while probe.poll() is None:
                for view in views():
                    match = re.search(r"role xdg_toplevel, PID ([1-9][0-9]*),", view)
                    if match:
                        seen.add(int(match[1]))
                time.sleep(0.15)
            if probe.returncode:
                raise subprocess.CalledProcessError(probe.returncode, command)
        finally:
            if probe.poll() is None:
                probe.terminate()
    if not seen:
        raise RuntimeError("No live Wayland toplevel observed during probe")
    wait_for_desktop(baseline)
    if any(Path(f"/proc/{pid}").exists() for pid in seen):
        raise RuntimeError(f"Window owner survived probe: {seen}")
    print(f"PASS {len(seen)} Wayland window owner(s) exited")


def main(app):
    here = Path(__file__).resolve().parent
    # Never expose the debugging interface on the user's compositor.
    with tempfile.TemporaryDirectory(prefix="flypin-questions-") as home:
        os.environ.update(
            HOME=home,
            XDG_RUNTIME_DIR=home,
            WAYLAND_DISPLAY="flypin-chat",
            XDG_SESSION_TYPE="wayland",
        )
        for key in ("DISPLAY", "DBUS_SESSION_BUS_ADDRESS", "WAYLAND_SOCKET"):
            os.environ.pop(key, None)
        log = Path(home) / "weston.log"
        with subprocess.Popen(
            [
                "weston",
                "--debug",
                "--backend=headless-backend.so",
                "--socket=flypin-chat",
                "--idle-time=0",
                "--width=1440",
                "--height=1000",
                f"--log={log}",
            ]
        ) as server:
            try:
                for _ in range(50):
                    if (Path(home) / "flypin-chat").is_socket():
                        break
                    if server.poll() is not None:
                        raise RuntimeError("Weston exited before creating its socket")
                    time.sleep(0.1)
                baseline = wait_for_desktop()
                if os.environ.get("FLYPIN_TEST_WAYLAND_EDITOR") == "1":
                    run_probe(
                        [
                            "timeout",
                            "90",
                            "env",
                            "FLYPIN_TEST_QUESTIONS=1",
                            sys.executable,
                            "-Bu",
                            here / "verify.py",
                            app,
                        ],
                        baseline,
                    )
                run_probe(
                    [
                        "timeout",
                        "80",
                        "env",
                        "FLYPIN_TEST_QUESTION_PORTAL=1",
                        sys.executable,
                        "-Bu",
                        here / "portal_fixture.py",
                        "--window",
                        app,
                    ],
                    baseline,
                )
            finally:
                server.terminate()
                try:
                    server.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    server.kill()
                    server.wait()
                    raise
                finally:
                    if log.exists():
                        print(log.read_text(), end="")
        if server.returncode or "BUG:" in log.read_text():
            raise RuntimeError(f"Weston shutdown failed ({server.returncode})")
        print("PASS Weston shutdown")


if __name__ == "__main__":
    main(Path(sys.argv[1]).resolve(strict=True))

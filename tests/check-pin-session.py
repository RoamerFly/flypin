"""Start one isolated desktop instance and exercise only the pin session workflow."""
import argparse
import os
from pathlib import Path
import subprocess
import sys
import uuid


def run_windows(args, env, root):
    import pywintypes  # Load the matching pywin32 runtime first.
    import win32con
    import win32event
    import win32process
    import win32service

    info = win32process.STARTUPINFO()
    info.lpDesktop = "FlyPin-session-" + uuid.uuid4().hex
    desk = win32service.CreateDesktop(info.lpDesktop, 0, win32con.MAXIMUM_ALLOWED, None)
    try:
        proc, thread, _, _ = win32process.CreateProcess(
            str(args[0]), subprocess.list2cmdline(args), None, None, False, 0, env, str(root), info
        )
        thread.Close()
        try:
            if win32event.WaitForSingleObject(proc, 35000):
                win32process.TerminateProcess(proc, 1)
                raise TimeoutError("Session check timeout")
            return win32process.GetExitCodeProcess(proc)
        finally:
            proc.Close()
    finally:
        desk.CloseDesktop()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("program", type=Path)
    parser.add_argument("output", type=Path, help="new isolated folder")
    args = parser.parse_args()
    output = args.output.resolve()
    if output.exists():
        raise FileExistsError(output)
    root = output.parent
    root.mkdir(parents=True, exist_ok=True)
    env = os.environ.copy()
    for key in ("FLYPIN_PORTABLE_READY", "FLYPIN_BUNDLE_ROOT"):
        env.pop(key, None)
    command = [args.program.resolve(strict=True), "--pin-session-smoke", "unused", output]
    if sys.platform == "win32":
        env.update(APPDATA=str(root), LOCALAPPDATA=str(root))
        code = run_windows(command, env, root)
    else:
        code = subprocess.run(command, env=env, cwd=root, timeout=35).returncode
    report = output / "session-report.txt"
    if report.is_file():
        print(report.read_text(encoding="utf-8"))
    if code or not report.is_file():
        for file in output.glob("*failure*.txt"):
            print(file.read_text(encoding="utf-8")[:1500])
        raise SystemExit(f"Pin session exit {code}, see {output}")


if __name__ == "__main__":
    main()

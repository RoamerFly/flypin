"""P06: exercise only the macOS folder sheet on the unmodified installed editor."""
import base64
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import struct
import subprocess as sp
import sys
import tempfile
import time
import traceback
import zlib


ROOT = Path(__file__).resolve().parents[2]
PRODUCT = ROOT / "artifacts/ci-desktop/osx-x64/FlyPin-0.0.15-osx-x64.zip"
OUT = ROOT / "artifacts/acceptance/osx-x64"


class Blocked(RuntimeError):
    pass


def fixture():
    def chunk(name, body):
        return struct.pack(">I", len(body)) + name + body + struct.pack(">I", zlib.crc32(name + body))
    header = struct.pack(">2I5B", 117, 79, 8, 2, 0, 0, 0)
    pixels = (b"\0" + bytes([220, 55, 30]) * 117) * 79
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(pixels)) + chunk(b"IEND", b"")


def test(work, report):
    with PRODUCT.open("rb") as src:
        report["package_sha256"] = hashlib.file_digest(src, "sha256").hexdigest()
    sp.run(["/usr/bin/ditto", "-x", "-k", PRODUCT, work / "Applications"], check=True, timeout=120)
    bundle = work / "Applications/FlyPin.app"
    info = plistlib.loads((bundle / "Contents/Info.plist").read_bytes())
    assert info["CFBundleShortVersionString"] == "0.0.15", info["CFBundleShortVersionString"]
    exe = bundle / "Contents/MacOS/FlyPin.Save"
    # Compile the existing PID-scoped UI driver with a read-only permission
    # preflight in the same process that posts events. No permission requests.
    source = ROOT / "tests/platform/PortableClick.swift"
    guard = """
import AppKit
import ApplicationServices
guard AXIsProcessTrusted(), CGPreflightPostEventAccess() else {
    print("Unavailable Accessibility or input event authorization")
    exit(77)
}
if CommandLine.arguments.last == "preflight" { exit(0) }
"""
    main = work / "main.swift"
    main.write_text(guard + source.read_text(encoding="utf-8"))
    helper = work / "FolderUI"
    sp.run(["xcrun", "swiftc", main, "-o", helper], check=True, timeout=120)
    home = work / "profile"
    data = home / "Library/Application Support/FlyPin/data"
    initial = data / "初始 目录 #1"
    alternate = work / "另选 图片"
    initial.mkdir(parents=True)
    alternate.mkdir()
    config = data / "image-save.xml"
    # A trailing space survives Cancel. Confirming the current directory must
    # replace the field with the actual path without this sentinel.
    original = (f"<ImageSaveHistory><LastFolder>env/data/{initial.name} </LastFolder>"
                "<LastFormat>.png</LastFormat></ImageSaveHistory>").encode()
    config.write_bytes(original)
    sample = work / "样本.png"
    sample.write_bytes(fixture())
    env = dict(os.environ, HOME=str(home), FLYPIN_TEST_FOLDER=str(alternate))
    for key in ("FLYPIN_PORTABLE_READY", "FLYPIN_BUNDLE_HOST", "FLYPIN_PORTABLE_RESULT"):
        env.pop(key, None)

    def action(name, app=None):
        if app is not None and app.poll() is not None:
            raise AssertionError(f"Editor exited before {name} ({app.returncode})")
        step = sp.run([helper, str(app.pid if app else 0), name], env=env, cwd=work,
                      stdout=sp.PIPE, stderr=sp.STDOUT, text=True, timeout=45)
        if step.returncode == 77:
            raise Blocked(step.stdout.strip())
        if step.returncode:
            raise AssertionError(f"{name} driver exit {step.returncode}: {step.stdout[-450:]}")
        if name == "read-folder":
            line, = [s for s in step.stdout.splitlines() if s.startswith("folder64=")]
            return base64.b64decode(line.partition("=")[2], validate=True).decode()

    action("preflight")
    with sp.Popen([exe, sample], cwd=work, env=env) as app:
        try:
            def unchanged():
                assert config.read_bytes() == original, "History changed before any save"
                assert sample.read_bytes() == fixture(), "Source was modified"
                assert not list(initial.iterdir()) and not list(alternate.iterdir()), "Unexpected export"

            field = action("read-folder", app)
            assert field.endswith(" ") and Path(field.rstrip()).samefile(initial), f"Unexpected initial field {field!r}"
            action("change", app)
            action("cancel", app)
            cancelled = action("read-folder", app)
            assert cancelled == field, f"After cancel {cancelled!r}, expected {field!r}"
            unchanged()
            report["steps"].append("cancel kept field and history")
            action("change", app)
            action("confirm-current", app)
            selected = action("read-folder", app)
            assert selected == selected.strip() and Path(selected).samefile(initial), f"Wrong initial folder {selected!r}"
            unchanged()
            report["steps"].append("confirmed initial folder without navigation")
            action("change", app)
            action("choose", app)
            selected = action("read-folder", app)
            assert Path(selected).samefile(alternate), f"Wrong changed folder {selected!r}"
            unchanged()
            report["steps"].append("changed folder and returned to editor without saving")
        finally:
            if app.poll() is None:
                app.terminate()
                try:
                    app.wait(timeout=8)
                except sp.TimeoutExpired:
                    app.kill()


def main():
    if (not __debug__ or sys.platform != "darwin" or platform.machine() != "x86_64"
            or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"
            or os.geteuid() == 0):
        raise SystemExit("Requires a fresh GitHub-hosted Intel Mac and enabled assertions")
    OUT.mkdir(parents=True, exist_ok=True)
    report = {"case": "P06-mac-folder", "os": platform.mac_ver()[0], "steps": []}
    start = time.monotonic()
    try:
        with tempfile.TemporaryDirectory(prefix="flypin-folder-", dir=os.environ["RUNNER_TEMP"]) as tmp:
            test(Path(tmp).resolve(strict=True), report)
        status, message = "PASS", ", ".join(report["steps"])
    except Exception as exc:
        status = "BLOCKED" if isinstance(exc, Blocked) else "FAIL"
        message = f"{type(exc).__name__}: {exc}"
        report["traceback"] = traceback.format_exc()
        print(report["traceback"])
    report.update(status=status, message=message, seconds=round(time.monotonic() - start, 3))
    (OUT / "mac-folder.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    level = "notice" if status == "PASS" else "error"
    safe = message.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{level} title=FlyPin P06-mac-folder::{status} {report['seconds']}s {safe}")
    if status != "PASS":
        raise SystemExit(2 if status == "BLOCKED" else 1)


if __name__ == "__main__":
    main()

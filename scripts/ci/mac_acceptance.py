"""Additional package-level tests on a fresh GitHub macOS runner.

The DMG install and managed host are from a previous run. Do not build or
exercise the ZIP save smoke, media helper usage or standalone DMG validation.
"""
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import resource
import shutil
import signal
import stat
import struct
import subprocess as sp
import sys
import time
import traceback
import uuid

ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / "prototypes/Save"
FIXTURES = ROOT / "tests/fixtures"


def run(*args, timeout=120, code=0, **kwargs):
    with sp.Popen(args, start_new_session=True, **kwargs) as child:
        try:
            stdout, stderr = child.communicate(timeout=timeout)
        except BaseException:
            try:
                os.killpg(child.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass
            child.wait()
            raise
        if child.returncode != code:
            details = (stderr or b"").decode("utf-8", "replace").strip()
            # The verifier may already have removed its TemporaryDirectory.
            # Retain the traceback and report the assertion or managed exception,
            # not just the interpreter exit code or the final .NET stack frame.
            lines = details.splitlines()
            reason = next((line for line in reversed(lines) if re.match(
                r"^[\w.]+(?:Error|Exception)\b", line)), lines[-1] if lines else "")
            if reason == "AssertionError" and len(lines) >= 2:
                reason += " " + lines[-2].strip()
            label = Path(args[2] if args[0] == sys.executable else args[1]).name
            error = RuntimeError(f"{label} exit {child.returncode}, expected {code}, {reason}")
            if details:
                error.add_note(details[-6000:])
            raise error
        return stdout, stderr


def check_script(name, *args, timeout=120):
    run(sys.executable, "-Bu", TESTS / f"verify_{name}.py", *args, timeout=timeout, stderr=sp.PIPE)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").digest()


def fingerprint(root):
    """Same record representation as the production host, including Unix modes."""
    result = hashlib.sha256()
    stack = [root]
    while stack:
        for entry in sorted(stack.pop().iterdir(), key=lambda p: p.name.encode("utf-16be")):
            assert not entry.is_symlink()
            directory = entry.is_dir()
            result.update(b"D" if directory else b"F")
            result.update(str(entry.relative_to(root)).encode() + b"\0")
            result.update(struct.pack("<i", stat.S_IMODE(entry.stat().st_mode)))
            if directory:
                stack.append(entry)
            else:
                result.update(digest(entry))
    return result.hexdigest().upper()


def host_checks(archive, home):
    # First verify that the unconfigured managed host refuses both update directions.
    run("/usr/bin/ditto", "-x", "-k", archive, home / "managed")
    base = home / "managed/FlyPin-managed"
    host = base / "host/FlyPin.Host"
    live = base / "FlyPin.app"
    root = home / "Library/Application Support/FlyPin"
    data = root / "data"
    data.mkdir(parents=True)
    (data / "history.txt").write_bytes(b"saved")
    before = fingerprint(live)
    for args in [("--apply",), ("--rollback", "1" * 32)]:
        _, error = run(host, *args, timeout=20, code=1, stderr=sp.PIPE)
        assert "更新宿主未配置可信的 Apple 开发团队" in error.decode(), error
    assert fingerprint(live) == before and (data / "history.txt").read_bytes() == b"saved"
    assert (root / ".bundle-active").exists(), "Host did not use the disposable HOME"
    print("PASS unsigned host refused apply and rollback without replacing data")
    # Simulate interruption between staging a trial and accepting its start.
    # No fake certificate, no application code executed from the failed tree.
    token = uuid.uuid4().hex
    journal = root / ".bundle-pending"
    location = hashlib.sha256(str(live).encode()).hexdigest().upper()
    saved = base / f".FlyPin-{token}.old"
    live.rename(saved)
    shutil.copytree(saved, live)
    (live / "trial.marker").write_text(token)
    trial = fingerprint(live)
    data.rename(root / f".{token}.old")
    data.mkdir()
    (data / "history.txt").write_bytes(b"trial")
    marker = data / f".trial-{token}"
    marker.write_text("0" * 32)
    journal.write_text(":".join([token, location, before, trial, "1"]))
    _, error = run(host, "--recover", timeout=50, code=1, stderr=sp.PIPE)
    assert "用户目录发生变化" in error.decode(), error
    assert journal.is_file() and (data / "history.txt").read_bytes() == b"trial"
    marker.write_text(token)
    output, _ = run(host, "--recover", timeout=50, stdout=sp.PIPE)
    assert "已恢复上一版应用和用户资料" in output.decode()
    assert not journal.exists() and (root / f".{token}.reverted").is_file()
    assert (data / "history.txt").read_bytes() == b"saved"
    assert (root / f".{token}.failed/history.txt").read_bytes() == b"trial"
    assert fingerprint(live) == before and fingerprint(base / f".FlyPin-{token}.failed") == trial
    print("PASS rejected changed trial data; recovered original app and data and preserved trial")


def install(dmg, home, launch=True):
    mount = home / "volume"
    mount.mkdir()
    bundle = home / "Applications/FlyPin.app"
    bundle.parent.mkdir()
    run("/usr/bin/hdiutil", "attach", "-readonly", "-nobrowse", "-mountpoint", mount, dmg)
    try:
        run("/usr/bin/ditto", mount / "FlyPin.app", bundle)
    finally:
        run("/usr/bin/hdiutil", "detach", mount, timeout=50)
    if not launch:
        return
    info = plistlib.loads((bundle / "Contents/Info.plist").read_bytes())
    assert info["CFBundleExecutable"] == "FlyPin.Save"
    types = {kind for item in info["CFBundleDocumentTypes"] if item["LSHandlerRank"] == "Alternate"
             for kind in item["LSItemContentTypes"]}
    assert {"public.png", "public.mpeg-4", info["UTExportedTypeDeclarations"][0]["UTTypeIdentifier"],
            info["UTImportedTypeDeclarations"][0]["UTTypeIdentifier"]} <= types
    app = bundle / "Contents/MacOS/FlyPin.Save"
    assert os.access(app, os.X_OK)
    # Launch the installed executable with a generated image and an external profile.
    from PIL import Image
    source = home / "独立 应用.png"
    Image.new("RGB", (32, 25), "#136855").save(source)
    profile = home / "Library/Application Support/FlyPin/data"
    run(app, "--profile-smoke", source, home / "profile", timeout=40,
        env=dict(os.environ, FLYPIN_TEST_PROFILE=str(profile), FLYPIN_TEST_PROFILE_WRITE="1"))
    assert (profile / "pause-fullscreen").read_text() == "1"
    assert not (app.parent / "env/data").exists()
    print("PASS isolated Applications start from detached DMG, external user profile, alternate document types")


def ocr(app, home, image):
    out = home / "ocr"
    sample = FIXTURES / f"ocr/{image}.png"
    env = dict(os.environ, FLYPIN_TEST_OCR_CLIPBOARD="1", FLYPIN_TEST_OCR_RECEIVER="1")
    run("/usr/bin/pbcopy", "-pboard", "general", stdin=sp.DEVNULL, timeout=5)
    with sp.Popen([app, "--ocr-smoke", sample, out], env=env) as child:
        try:
            deadline = time.monotonic() + 70
            while not (out / "ready").is_file():
                if child.poll() is not None or time.monotonic() > deadline:
                    raise RuntimeError("Editor did not hand off OCR text")
                time.sleep(.08)
            text, _ = run("/usr/bin/pbpaste", "-Prefer", "txt", stdout=sp.PIPE, timeout=5)
            assert text.decode() == "已校对 FlyPin 6172"
            (out / "received").touch()
            assert child.wait(timeout=120) == 0
        finally:
            if child.poll() is None:
                child.kill()
    assert "PASS" in (out / "ocr.txt").read_text()
    print("PASS offline OCR, separate NSPasteboard reader, editor and pin", image)


def accessibility(app):
    import ctypes
    ax = ctypes.CDLL("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")
    ax.AXIsProcessTrusted.restype = ctypes.c_bool
    trusted = ax.AXIsProcessTrusted()
    check_script("snap_mac", app, *([] if trusted else ["--denied"]))
    return "AX authorized AppKit button and stale geometry" if trusted else "AX denied cleanly, no controls"


def codes(app, home):
    out = home / "codes"
    run(app, "--code-smoke", FIXTURES / "codes", out)
    rows = (out / "codes.txt").read_text().splitlines()
    assert len([r for r in rows if r.startswith("PASS")]) == 9, rows
    print(*rows, sep="\n")


def tables(app, home):
    out = home / "tables"
    run(app, "--table-smoke", FIXTURES / "ocr", out, timeout=150)
    check_script("ocr_table", out)


def session(app, home):
    out = home / "pins"
    run(app, "--pin-session-smoke", "test", out)
    lines = (out / "session-report.txt").read_text().splitlines()
    assert lines and all(line.startswith("PASS ") for line in lines), lines
    print(*lines, sep="\n")


def annotate(name, status, message):
    safe = str(message).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    level = {"PASS": "notice", "FAIL": "error", "BLOCKED": "warning"}[status]
    print(f"::{level} title=FlyPin {name}::{status} {safe[:420]}")


def main(rid, work):
    if (not __debug__ or sys.platform != "darwin" or os.getenv("GITHUB_ACTIONS") != "true" or
            os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or os.geteuid() == 0 or
            rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}[platform.machine()]):
        raise SystemExit("Disposable hosted Mac and enabled assertions required")
    products = ROOT / "artifacts/ci-desktop" / rid
    evidence = ROOT / "artifacts/acceptance" / rid
    evidence.mkdir(parents=True, exist_ok=True)
    dmg, = products.glob(f"FlyPin-*-{rid}.dmg")
    managed, = products.glob(f"FlyPin-Desktop-*-{rid}-managed.zip")
    report = {"rid": rid, "os": platform.mac_ver()[0], "sha256": {}, "cases": {}}
    app = work / "F11-install/Applications/FlyPin.app/Contents/MacOS/FlyPin.Save"
    cases = {
        "F11-install": lambda home: install(dmg, home),
        "F01-accessibility": lambda home: accessibility(app),
        "F02-editing": lambda home: check_script("editing", app),
        "F03-formats": lambda home: check_script("formats", app, timeout=200),
        "F03-conflicts": lambda home: check_script("conflict", app),
        "F03-preview": lambda home: check_script("preview", app),
        "F03-migration": lambda home: check_script("place_undo", app),
        "F04-pins": lambda home: session(app, home),
        "F04-layers": lambda home: check_script("pin_exchange", app, home / "layers"),
        "F05-history": lambda home: check_script("reviews", app, home / "review"),
        "F06-scroll": lambda home: check_script("scroll", app),
        "F07-english": lambda home: ocr(app, home, "baseline"),
        "F07-chinese": lambda home: ocr(app, home, "24"),
        "F07-tables": lambda home: tables(app, home),
        "F07-codes": lambda home: codes(app, home),
        "F08-queue": lambda home: check_script("image_queue", app, timeout=200),
        "F09-restore": lambda home: check_script("recovery", app.parent, app.parent / "env/bin/ffmpeg", timeout=240),
        "F10-profile": lambda home: check_script("profile", app, timeout=150),
        "F12-host": lambda home: host_checks(managed, home),
    }
    selected = set(filter(None, os.getenv("FLYPIN_MAC_CASES", "").split(","))) or set(cases)
    if not selected <= cases.keys():
        raise ValueError("Unknown cases: " + str(selected - cases.keys()))
    need_app = bool(selected - {"F12-host"})
    if need_app:
        report["sha256"][dmg.name] = digest(dmg).hex()
    if "F12-host" in selected:
        report["sha256"][managed.name] = digest(managed).hex()
    for name, check in cases.items():
        setup_only = name == "F11-install" and need_app and name not in selected
        if name not in selected and not setup_only:
            continue
        entry = report["cases"][name] = {}
        start = time.monotonic()
        home = work / name
        home.mkdir(mode=0o700)
        os.environ["HOME"] = str(home)
        print("RUN", name, flush=True)
        try:
            if setup_only:
                install(dmg, home, launch=False)
                entry.update(status="SETUP")
            elif name not in ("F11-install", "F12-host") and not app.is_file():
                entry.update(status="BLOCKED", message="DMG install unavailable")
            else:
                detail = check(home)
                entry.update(status="PASS", message=detail or rid)
        except Exception as exc:
            trace = traceback.format_exc()
            failure = next(home.rglob("failure.txt"), None)
            details = ""
            if failure:
                details = failure.read_text(encoding="utf-8", errors="replace")[:3000].strip()
                trace += "\n" + details
            (evidence / f"{name}.log").write_text(trace.replace(str(work), "<temporary>"))
            print(trace)
            reason = f"{type(exc).__name__}: {exc}"
            if details:
                reason += " " + details.splitlines()[0]
            entry.update(status="FAIL", message=reason.replace(str(work), "<temporary>")[:400])
        entry["seconds"] = round(time.monotonic() - start, 3)
        entry["children_peak_bytes_to_date"] = resource.getrusage(resource.RUSAGE_CHILDREN).ru_maxrss
        if entry["status"] in {"FAIL", "BLOCKED"} or name == "F01-accessibility":
            annotate(name, entry["status"], entry["message"])
        (evidence / "checks.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n")
    # GitHub limits notices per step. Keep all timings visible in one annotation.
    summary = " ".join(f"{case}={item['status']}@{item['seconds']:.3f}s"
                       for case, item in report["cases"].items() if item["status"] != "SETUP")
    print("::notice title=FlyPin mac-summary::" + summary)
    if any(case["status"] not in {"PASS", "SETUP"} for case in report["cases"].values()):
        raise SystemExit(1)


if __name__ == "__main__":
    main(sys.argv[1], Path(sys.argv[2]).resolve(strict=True))

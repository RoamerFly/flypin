"""Run image and migration checks on an installed Mac app or a private Linux desktop."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import subprocess
import sys
import tempfile


def fingerprint(root):
    sha = hashlib.sha256()
    for path in sorted(root.rglob("*")):
        if path.is_symlink():
            raise ValueError(f"Unexpected link in application: {path}")
        if path.is_file():
            sha.update(path.relative_to(root).as_posix().encode() + b"\0")
            sha.update(bytes([bool(path.stat().st_mode & 0o111)]))
            with path.open("rb") as stream:
                sha.update(hashlib.file_digest(stream, "sha256").digest())
    return sha.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("application", type=Path, help="FlyPin.app or clean Linux program directory")
    parser.add_argument("report", type=Path, help="New directory outside the app")
    args = parser.parse_args()
    root = args.application.resolve(strict=True)
    output = args.report.resolve()
    if output.is_relative_to(root):
        parser.error("Report must be outside the application")
    if sys.platform == "darwin":
        if root.suffix != ".app" or platform.machine() not in ("arm64", "x86_64"):
            parser.error("Expected a native Mac .app")
        if subprocess.run(["sysctl", "-in", "sysctl.proc_translated"],
                          capture_output=True, text=True, check=True).stdout.strip() == "1":
            parser.error("Use native Python to test this architecture")
        binary = root / "Contents/MacOS"
        rid = "osx-arm64" if platform.machine() == "arm64" else "osx-x64"
    elif sys.platform == "linux" and "xvfb-run." in os.environ.get("XAUTHORITY", ""):
        binary, rid = root, "linux-x64"
    else:
        parser.error("Requires a Mac desktop or private Linux Xvfb")
    exe = binary / "FlyPin.Save"
    deps = json.loads((binary / "FlyPin.Save.deps.json").read_bytes())
    target = deps["runtimeTarget"]["name"]
    version, = [item.split("/")[1] for item in deps["targets"][target] if item.startswith("FlyPin.Save/")]
    if not target.endswith("/" + rid) or not os.access(exe, os.X_OK):
        parser.error("Mismatched desktop target or missing executable")
    if sys.platform == "darwin":
        info = plistlib.loads((root / "Contents/Info.plist").read_bytes())
        if (info["CFBundleIdentifier"], info["CFBundleShortVersionString"], info["CFBundleExecutable"]) != (
                "app.flypin.desktop", version, exe.name):
            parser.error("Unexpected FlyPin bundle metadata")
    output.mkdir(parents=True, exist_ok=False)
    before = fingerprint(root)
    evidence = dict(platform=platform.platform(), rid=rid, version=version, before=before, passed=[])
    with tempfile.TemporaryDirectory(prefix="FlyPin QA ") as temp:
        env = {key: value for key, value in os.environ.items() if not key.startswith("FLYPIN_")}
        env.pop("WAYLAND_DISPLAY", None)
        # Leave the Python user site available for Pillow. Only the app needs a private HOME.
        env.update(FLYPIN_EDITOR_TEST_HOME=temp, TMPDIR=temp, XDG_DATA_HOME=temp,
                   XDG_CONFIG_HOME=temp, XDG_CACHE_HOME=temp)
        try:
            for case in ("verify_formats", "verify_editing", "verify_place_undo"):
                script = Path(__file__).resolve().with_name(case + ".py")
                with (output / (case + ".log")).open("xb") as log:
                    subprocess.run([sys.executable, "-E", "-X", "utf8", "-B", "-u", script, exe],
                                   cwd=temp, env=env, check=True, stdout=log, stderr=subprocess.STDOUT)
                evidence["passed"].append(case)
                print("PASS", rid, version, case, flush=True)
        finally:
            evidence["after"] = fingerprint(root)
            (output / "result.json").write_text(json.dumps(evidence, indent=2), encoding="utf-8")
        if evidence["after"] != before:
            raise RuntimeError("Installed application changed during smoke tests")
        print("PASS application files and executable flags unchanged", before)


if __name__ == "__main__":
    main()

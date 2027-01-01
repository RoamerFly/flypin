"""Exercise AppKit's installed receiver without registering an app or changing Services preferences."""
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "prototypes/Save"))
from build_macos import metadata


def main():
    if (sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true" or
            os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted"):
        raise SystemExit("Requires a hosted macOS runner")
    source = Path(sys.argv[1]).resolve(strict=True)
    if source.name != "release" or source.parent.name != "FlyPin.Save" or "Contents" in source.parts:
        raise SystemExit("Expected a fresh Release build directory")
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="flypin-finder-", dir=temp) as directory:
        home = Path(directory)
        contents = home / "FlyPin.app/Contents"
        binary = contents / "MacOS"
        shutil.copytree(source, binary, ignore=shutil.ignore_patterns("env"))
        info = metadata("0.0.71")
        service, = info["NSServices"]
        if (service["NSRequiredContext"] != {"NSApplicationIdentifier": "com.apple.finder"} or
                service["NSMessage"] != "flypinPinImage" or service["NSPortName"] != info["CFBundleName"] or
                service["NSMenuItem"]["default"] != "用 FlyPin 置顶图片" or
                service["NSSendFileTypes"] != info["CFBundleDocumentTypes"][0]["LSItemContentTypes"] or
                "NSReturnTypes" in service):
            raise SystemExit("Invalid service declaration")
        (contents / "Info.plist").write_bytes(plistlib.dumps(info))
        before = {p.relative_to(contents): (p.stat().st_size, p.stat().st_mtime_ns)
                  for p in contents.rglob("*") if p.is_file()}
        env = dict(os.environ, HOME=directory, CFFIXED_USER_HOME=directory, RUNNER_TEMP=str(temp))
        try:
            result = subprocess.run([binary / info["CFBundleExecutable"]], cwd=home, env=env, text=True,
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=55)
        except subprocess.TimeoutExpired as e:
            print(e.stdout)
            raise
        print(platform.machine(), result.stdout)
        if result.returncode or "FINDER_RECEIVER_PASS " not in result.stdout:
            raise SystemExit("Native Finder receiver failed")
        if before != {p.relative_to(contents): (p.stat().st_size, p.stat().st_mtime_ns)
                      for p in contents.rglob("*") if p.is_file()}:
            raise SystemExit("Test bundle changed at runtime")
        if (home / "Library/Application Support/FlyPin/data/finder-pin-service").read_bytes() != b"0":
            raise SystemExit("Opt-out not persisted in isolated profile")


if __name__ == "__main__":
    main()

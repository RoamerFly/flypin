"""Run F03-20 with a real notification click and Finder selection on hosted Macs."""
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "prototypes/Save"))


def annotation(kind, value):
    text = str(value).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{kind} title=F03-20 Mac {platform.machine()}::{text}", flush=True)


def main():
    if (sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true" or
            os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted"):
        raise SystemExit("Requires a hosted macOS runner")
    from build_macos import metadata
    output = ROOT / "artifacts/mac-quick"
    tests = Path(__file__).resolve().parent
    build = subprocess.run(["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "-c", "Release",
                            "--artifacts-path", output, "-p:NuGetAudit=false",
                            f"-p:CustomAfterMicrosoftCommonTargets={tests / 'MacQuick.targets'}"],
                           cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=300)
    print(build.stdout)
    if build.returncode:
        raise RuntimeError(f"build {build.returncode} {build.stdout[-1500:]}")
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="flypin-quick-", dir=temp) as directory:
        home = Path(directory)
        contents = home / "FlyPin.app/Contents"
        binary = contents / "MacOS"
        shutil.copytree(output / "bin/FlyPin.Save/release", binary, ignore=shutil.ignore_patterns("env"))
        (contents / "Info.plist").write_bytes(plistlib.dumps(metadata("0.0.71")))
        client = home / "quick-client"
        native = subprocess.run(["xcrun", "clang", "-fobjc-arc", "-framework", "AppKit",
                                 "-framework", "ApplicationServices", tests / "MacQuickClient.m", "-o", client],
                                text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=50)
        if native.returncode:
            raise RuntimeError(f"client compile {native.stdout[-1500:]}")
        env = dict(os.environ, HOME=directory, CFFIXED_USER_HOME=directory, RUNNER_TEMP=str(temp))
        log = home / "app.log"
        with log.open("w") as stream:
            app = subprocess.Popen([binary / "FlyPin.Save"], cwd=home, env=env, stdout=stream, stderr=subprocess.STDOUT)
            try:
                deadline = time.monotonic() + 19
                while not (home / "retry.done").exists():
                    if app.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError("retry failed or timed out")
                    time.sleep(.05)
                annotation("notice", "retry saved original size after document change, notification off, host hidden")
                result = subprocess.run([client, str(app.pid)], cwd=home, env=env, text=True,
                                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=24)
                annotation("notice", f"Finder client {result.returncode} {result.stdout[-1100:]}")
                if result.returncode or app.wait(timeout=6):
                    raise RuntimeError("real selection or save assertions failed")
                if not (home / "done").is_file() or "MAC_QUICK_PASS " not in log.read_text():
                    raise RuntimeError("missing completion marker")
                if (home / "ready").read_text() != str(home / "Pictures/中文, 目标.png"):
                    raise RuntimeError("wrong saved item")
                annotation("notice", next(line for line in log.read_text().splitlines() if line.startswith("MAC_QUICK_PASS ")))
            except Exception:
                annotation("error", f"desktop={app.poll()} {log.read_text(errors='replace')[-1200:]}")
                raise
            finally:
                if app.poll() is None:
                    app.terminate()
                    try:
                        app.wait(timeout=3)
                    except subprocess.TimeoutExpired:
                        app.kill()
                        app.wait(timeout=4)


if __name__ == "__main__":
    try:
        main()
    except (Exception, SystemExit) as e:
        annotation("error", f"{type(e).__name__} {e}")
        raise

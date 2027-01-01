"""Run F10-22 with an independent, preauthorized ScreenCaptureKit reader on hosted Macs."""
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
    print(f"::{kind} title=F10-22 Mac {platform.machine()}::{text}", flush=True)


def main():
    if (sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true" or
            os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted"):
        raise SystemExit("Requires a hosted macOS runner")
    from build_macos import metadata
    output = ROOT / "artifacts/mac-privacy"
    tests = Path(__file__).resolve().parent
    build = subprocess.run(["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "-c", "Release",
                            "--artifacts-path", output, "-p:NuGetAudit=false",
                            f"-p:CustomAfterMicrosoftCommonTargets={tests / 'MacPrivacy.targets'}"],
                           cwd=ROOT, text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=300)
    print(build.stdout)
    if build.returncode:
        raise RuntimeError(f"build {build.returncode} {build.stdout[-1500:]}")
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="flypin-privacy-", dir=temp) as directory:
        home = Path(directory)
        contents = home / "FlyPin.app/Contents"
        binary = contents / "MacOS"
        shutil.copytree(output / "bin/FlyPin.Save/release", binary, ignore=shutil.ignore_patterns("env"))
        (contents / "Info.plist").write_bytes(plistlib.dumps(metadata("0.0.71")))

        client = home / "privacy-peer"
        subprocess.run(["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0", "-framework", "AppKit",
                        "-framework", "CoreGraphics", "-framework", "ScreenCaptureKit",
                        tests / "MacPrivacyPeer.m", "-o", client], check=True, timeout=60)
        env = dict(os.environ, HOME=directory, CFFIXED_USER_HOME=directory, RUNNER_TEMP=str(temp),
                   DOTNET_ROOT=str(Path(shutil.which("dotnet")).resolve().parent))
        data = home / "Library/Application Support/FlyPin/data"
        data.mkdir(parents=True)
        evidence = ROOT / "artifacts/parity/mac-privacy"
        evidence.mkdir(parents=True)
        sample = b"<Preferences><HideFromCapture>true</HideFromCapture></Preferences>"
        xml = data / "settings.xml"
        for phase in ("empty", "legacy"):
            assert not xml.exists()
            if phase == "legacy":
                xml.write_bytes(sample)
            log = evidence / (phase + ".log")
            with log.open("w") as stream:
                app = subprocess.Popen([binary / "FlyPin.Save", phase], cwd=home, env=env,
                                       stdout=stream, stderr=subprocess.STDOUT)
                windows = set()
                try:
                    for label in ("main", "settings"):
                        stem = phase + "-" + label
                        ready = home / (stem + ".ready")
                        deadline = time.monotonic() + 13
                        while not ready.exists():
                            if app.poll() is not None or time.monotonic() > deadline:
                                raise RuntimeError("missing " + stem)
                            time.sleep(.08)
                        pid, number = map(int, ready.read_text().split())
                        assert app.poll() is None and pid == app.pid and number > 0 and number not in windows
                        windows.add(number)
                        frame = home / "frame.png"
                        assert not frame.exists()
                        result = subprocess.run([client, str(pid), str(number)], cwd=home, env=env,
                                                text=True, capture_output=True, timeout=14)
                        if result.returncode == 20:
                            annotation("warning", stem + " no ScreenCaptureKit permission, UI only")
                        elif result.returncode:
                            raise RuntimeError(f"{stem} peer={result.returncode} {result.stdout} {result.stderr[-500:]}")
                        else:
                            assert frame.stat().st_size > 2048
                            shutil.move(frame, evidence / (stem + ".png"))
                            annotation("notice", stem + " captured by ScreenCaptureKit " + result.stdout)
                        (home / (stem + ".done")).touch()
                    if app.wait(timeout=14) or "MAC_PRIVACY_UI_OK " + phase not in log.read_text():
                        raise RuntimeError("settings checks failed")
                    assert not (data / "capture-privacy").exists()
                    assert (xml.read_bytes() == sample if phase == "legacy" else not xml.exists())
                    assert not (binary / "env/data").exists()
                    annotation("notice", phase + " fallback only: disabled + explanation + accessible hint, "
                               "main/settings both refuse changes, cancel/apply preserve preference")
                except Exception:
                    annotation("error", f"app={app.poll()} {log.read_text(errors='replace')[-1000:]}")
                    raise
                finally:
                    if app.poll() is None:
                        app.terminate()
                        try:
                            app.wait(timeout=5)
                        except subprocess.TimeoutExpired:
                            app.kill()
                            app.wait(timeout=4)


if __name__ == "__main__":
    try:
        main()
    except (Exception, SystemExit) as error:
        annotation("error", f"{type(error).__name__} {error}")
        raise

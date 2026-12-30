"""Use a second disposable desktop build without the microphone component."""
import os
from pathlib import Path
import platform
import shutil
import subprocess
import sys
import tempfile

rid = os.getenv("RID")
root = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
app = root / "artifacts/checks/bin/FlyPin.Save/release"
proof = root / "artifacts/parity" / str(rid) / "capture-mac-missing-mic"
if (sys.platform != "darwin" or os.geteuid() == 0 or os.getenv("GITHUB_ACTIONS") != "true" or
        os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or os.getenv("FLYPIN_MAC_MISSING_MIC") != "isolated" or
        rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine()) or
        sys.argv[1:] != ["dotnet", str(app / "FlyPin.Save.dll"), str(proof)] or proof.exists() or
        proof.resolve() != proof or app.resolve(strict=True) != app):
    raise SystemExit("Expected an isolated native runner")

with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"], prefix="flypin-no-mic-") as location:
    clone = Path(location).resolve(strict=True) / "app"
    shutil.copytree(app, clone, ignore=shutil.ignore_patterns("FlyPin.Microphone", "FlyPin.Camera"))
    # Stage the existing camera fixture so microphone is the sole missing
    # optional component. This test never requests the camera device list.
    subprocess.run(["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=13.0", "-DFLYPIN_CAMERA_FIXTURE",
                    "-framework", "Foundation", "-framework", "AVFoundation", "-framework", "CoreMedia",
                    "-framework", "CoreVideo", "-framework", "CoreImage", "-framework", "CoreGraphics",
                    root / "prototypes/Recording/mac_camera.m", "-o", clone / "env/recorder/FlyPin.Camera"],
                   check=True, timeout=14)
    env = dict(os.environ, FLYPIN_NO_MIC_APP=str(clone))
    raise SystemExit(subprocess.run(["dotnet", str(clone / "FlyPin.Save.dll"), str(proof)],
                                   env=env, timeout=32, stdin=subprocess.DEVNULL).returncode)

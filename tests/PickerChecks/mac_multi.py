"""Hosted portrait display held by MacNarrowDisplay.m. No synthetic capture source."""
import os
from pathlib import Path
import platform
import subprocess as sp
import sys
import tempfile


def emit(kind, text):
    text = text.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{kind} title=Mac multi {platform.machine()}::{text}", flush=True)


def main(rid, route="pin"):
    root = Path(__file__).resolve().parents[2]
    if (sys.platform != "darwin" or os.geteuid() == 0 or os.getenv("GITHUB_ACTIONS") != "true"
            or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or os.getenv("FLYPIN_NATIVE_PORTRAIT") != "1"
            or rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine())
            or route not in ("pin","seam","livemulti","livefocus","live","retake","nudge2x","scroll","edgekey","retakecombined","retakechange","pinchange","retakereturn","pinreturn") or root != Path(os.environ["GITHUB_WORKSPACE"]).resolve()):
        raise SystemExit("Requires a native hosted Mac with an isolated portrait display")
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="flypin-multi-", dir=temp) as tmp:
        home = Path(tmp)
        target = Path(__file__).resolve().with_name("MacMulti.targets")
        build = sp.run(["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "--artifacts-path", home,
                        "-c", "Release", "-p:NuGetAudit=false", "-p:UseAppHost=true",
                        f"-p:CustomAfterMicrosoftCommonTargets={target}"], cwd=root, timeout=480,
                       stdout=sp.PIPE, stderr=sp.STDOUT, text=True)
        if build.returncode:
            raise RuntimeError(f"build {build.returncode} {build.stdout[-1600:]}")
        app = home / "bin/FlyPin.Save/release/FlyPin.Save"
        if route in ("livemulti","livefocus","live","retake","retakecombined","retakechange","retakereturn"):
            peer = sp.run(["xcrun", "clang", "-fobjc-arc", "-framework", "AppKit", "-framework", "CoreGraphics",
                           target.with_name("MacMultiPeer.m"), "-o", home / "mac-peer"],
                          cwd=home, timeout=60, stdout=sp.PIPE, stderr=sp.STDOUT, text=True)
            if peer.returncode:
                raise RuntimeError(f"peer {peer.returncode} {peer.stdout[-1300:]}")
        result = sp.run([app], cwd=home, timeout=60, stdout=sp.PIPE, stderr=sp.STDOUT, text=True,
                        env=dict(os.environ, HOME=tmp, CFFIXED_USER_HOME=tmp, RUNNER_TEMP=str(temp),
                                 FLYPIN_MAC_MULTI_ROUTE=route))
        print(result.stdout)
        marker = {"retakecombined":"MULTI F05-18 COMBINED PASS","seam":"MULTI F01-03 cross-display drag=","livemulti":"MULTI F04-34 MULTI","livefocus":"MULTI F04-34 FOCUS PASS","live":"MULTI F04-34 PASS","retakereturn":"MULTI F05-18 CHANGE PASS","pinreturn":"MULTI F04-07 PASS","retakechange":"MULTI F05-18 CHANGE PASS","pinchange":"MULTI F04-07 PASS","edgekey":"MULTI F06-04 KEY PASS","scroll":"MULTI F06-04 PASS","pin":"MULTI F04-01 PASS","retake":"MULTI F05-18 PASS","nudge2x":"MULTI F01-14 PASS"}[route]
        if route=="seam" and os.getenv("FLYPIN_SEAM_RECORD") in ("primary","side"):
            marker="MULTI F09-09 options PASS"
        if route=="seam" and os.getenv("FLYPIN_SEAM_PIN_GRIP")=="1":
            marker="MULTI F04-07 grip PASS"
        if result.returncode or marker not in result.stdout:
            raise RuntimeError(f"exit={result.returncode} {result.stdout[-1600:]}")
        emit("notice", " / ".join(line for line in result.stdout.splitlines() if line.startswith("MULTI F")))


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except (Exception, SystemExit) as e:
        emit("error", str(e))
        raise

"""F10-02: isolated native apphost, ordinary argv and real secondary launches."""
import os
from pathlib import Path
import platform
import subprocess as sp
import sys
import tempfile


def main(rid, route="all"):
    if (sys.platform != "darwin" or os.geteuid() == 0 or route not in ("all", "pin", "delay")
            or os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted"
            or rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine())
            or sp.run(["sysctl", "-in", "sysctl.proc_translated"], stdout=sp.PIPE).stdout.strip() == b"1"):
        raise SystemExit("Native hosted GitHub Mac and a known isolated route required")
    project = Path(__file__).resolve().parents[2]
    tools = project / "tests/PickerChecks"
    if project != Path(os.environ["GITHUB_WORKSPACE"]).resolve():
        raise SystemExit("Unexpected workspace")
    proof = project / "artifacts/parity" / rid / ("mac-resident-" + route)
    proof.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as tmp:
        work = Path(tmp)
        app = work / "bin/FlyPin.Save/release"
        sp.run(["dotnet", "build", project / "prototypes/Save/FlyPin.Save.csproj",
                "--artifacts-path", work, "-c", "Release", "-p:NuGetAudit=false", "-p:UseAppHost=true",
                f"-p:CustomAfterMicrosoftCommonTargets={tools}/MacResidentInput.targets"], check=True, timeout=480)
        clang = ["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0", "-framework", "AppKit",
                 "-framework", "ApplicationServices"]
        sp.run([*clang, "-dynamiclib", tools / "mac_resident_status.m", "-o", app / "libMacStatusInput.dylib"],
               check=True, timeout=90)
        if route != "pin":
            sp.run([*clang, "-framework", "Carbon", tools / "mac_fullscreen_peer.m", "-o", app / "peer"],
                   check=True, timeout=90)
        result = sp.run([app / "FlyPin.Save"], cwd=app, timeout=65,
                        env=dict(os.environ, FLYPIN_MAC_RESIDENT=route, RID=rid))
        report = proof / "checks.txt"
        if result.returncode or not report.is_file() or report.read_text().splitlines()[-1:] != ["PASS"]:
            detail = proof / "error.txt"
            first = detail.read_text().splitlines()[0] if detail.exists() else f"exit={result.returncode}"
            print(f"::error title={rid} F10-02 {route}::{first[:560].replace('%', '%25')}")
            raise SystemExit(1)


if __name__ == "__main__":
    main(*sys.argv[1:])

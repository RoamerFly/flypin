"""Build and regression-test both offline Mac kits using local inputs only."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import re
import subprocess
import sys

from build_macos import ENCODERS, ROOT
from stage_ocr import digest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("version")
    parser.add_argument("output", type=Path)
    parser.add_argument("--gpl", type=Path, required=True)
    parser.add_argument("--archives", type=Path, default=ROOT / "artifacts/ocr-lab")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--team")
    args = parser.parse_args()
    if not re.fullmatch(r"\d+\.\d+\.\d+", args.version, re.ASCII):
        parser.error("Expected a three-part numeric version")
    if args.team is not None and not re.fullmatch("[A-Z0-9]{10}", args.team):
        parser.error("Expected a ten-character Apple team ID")
    cache = Path(os.environ["NUGET_PACKAGES"]).resolve(strict=True)
    archives = args.archives.resolve(strict=True)
    gpl = args.gpl.resolve(strict=True)
    out = args.output.absolute()
    out.mkdir(parents=True, exist_ok=False)
    kits = out / "offline"

    def run(*command):
        print("RUN", *command, flush=True)
        subprocess.run(command, cwd=ROOT, check=True)

    def script(name, *params):
        run(sys.executable, "-B", "-u", "prototypes/Save/" + name + ".py", *params)

    inputs = []
    for rid in ENCODERS:
        folders = {}
        for project in ("Save", "Recording", "Host"):
            folder = out / (project + "-" + rid)
            folders[project] = folder
            extra = ["-p:FlyPinTeam=" + args.team] if args.team and project == "Host" else []
            run(args.dotnet, "publish", "prototypes/" + project, "-r", rid, "-c", "Release",
                "--self-contained", "true", "--source", cache, "-p:NuGetAudit=false",
                "-p:Version=" + args.version, "-o", folder, *extra)
        script("stage_ocr", folders["Save"], rid, archives)
        suffix = "12_0_arm64" if rid == "osx-arm64" else "10_13_x86_64"
        wheel = archives / ("imageio_ffmpeg-0.8.2-py3-none-macosx_" + suffix + ".whl")
        stage = out / rid
        script("build_macos", "prepare", rid, folders["Save"], folders["Recording"], cache,
               wheel, gpl, stage, "--version", args.version, "--host", folders["Host"])
        script("check_mac_signing", stage)
        script("mac_distribution", "kit", stage, digest(stage / "stage.json"), kits)
        archive = kits / f"FlyPin-build-inputs-{args.version}-{rid}.zip"
        sha = digest(archive)
        inputs.append((archive, sha, rid))
    with ThreadPoolExecutor(max_workers=2) as pool:
        checks = [pool.submit(script, "check_mac_kit", *item) for item in inputs]
        script("verify_mac_stage", out)
        for check in checks:
            check.result()
    checksums = []
    for archive, sha, rid in inputs:
        if digest(archive) != sha:
            raise RuntimeError(f"{rid} archive changed during verification")
        checksums.append(f"{sha}  {archive.name}\n")
    with (kits / "SHA256SUMS.txt").open("x", encoding="ascii", newline="\n") as output:
        output.writelines(checksums)
    print("PASS both offline kits", kits)


if __name__ == "__main__":
    main()

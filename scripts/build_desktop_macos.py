"""Prepare one offline FlyPin Mac kit, or assemble it on a matching Mac.

Use the same checkout on both machines. Transfer the kit and supply its
independently recorded SHA-256 to assemble. Local packages are unsigned by
default. Only explicit --sign-identity and --team on assemble invoke codesign
and contact Apple's timestamp service. Uploading to Apple's notary service also
requires both --submit-to-apple and --notary-profile.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import shlex
import shutil
import stat
import subprocess
import sys
import tempfile
import unicodedata
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[1]
SAVE = ROOT / "prototypes/Save"
ARCH = {"osx-arm64": ("arm64", "12_0_arm64"), "osx-x64": ("x86_64", "10_13_x86_64")}


def arguments():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("mode", nargs="?", default="prepare", choices=("prepare", "assemble"))
    parser.add_argument("--rid", choices=ARCH, required=True)
    parser.add_argument("--version", default="0.0.8")
    parser.add_argument("--output", type=Path, help="New output directory")
    parser.add_argument("--cache", type=Path,
                        default=Path(os.environ.get("NUGET_PACKAGES") or Path.home() / ".nuget/packages"))
    parser.add_argument("--assets", type=Path, default=ROOT / "artifacts/ocr-lab",
                        help="Local Node archive, imageio-ffmpeg wheel and FFmpeg-GPL-3.txt")
    parser.add_argument("--ocr", type=Path, default=ROOT / "env/ocr", help="OCR core, LICENSE and models/")
    parser.add_argument("--wheel", type=Path, help="Override the local FFmpeg wheel path")
    parser.add_argument("--gpl", type=Path, help="Override the local GPL text path")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--team", help="Prepare: bind the kit and FlyPin.Host to this Apple team ID. "
                        "Assemble: require the same team when signing")
    parser.add_argument("--sign-identity", help="Assemble only. Developer ID Application certificate "
                        "fingerprint (40 hex digits). With --team, codesign contacts Apple's timestamp service")
    parser.add_argument("--submit-to-apple", action="store_true",
                        help="Signed assembly only. Explicitly upload signed products to Apple for notarization")
    parser.add_argument("--notary-profile", metavar="NAME",
                        help="Existing Keychain profile name for --submit-to-apple. Do not supply credentials")
    parser.add_argument("--kit", type=Path, help="Assemble only. Trusted offline input ZIP")
    parser.add_argument("--sha256", help="Assemble only. Expected digest of the entire ZIP")
    parser.add_argument("--dry-run", "--plan", action="store_true",
                        help="Print the plan without touching build inputs, signing or uploading")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version):
        parser.error("Expected --version X.Y.Z")
    if args.team is not None and not re.fullmatch("[A-Z0-9]{10}", args.team):
        parser.error("--team takes a ten-character Apple team ID")
    if args.mode == "prepare" and args.sign_identity is not None:
        parser.error("--sign-identity is for assemble only")
    if args.mode == "assemble" and (args.sign_identity is None) != (args.team is None):
        parser.error("Signed assembly requires both --sign-identity and --team")
    if args.sign_identity is not None and not re.fullmatch("[0-9a-fA-F]{40}", args.sign_identity):
        parser.error("--sign-identity must be a 40-digit hexadecimal certificate fingerprint")
    if args.submit_to_apple != (args.notary_profile is not None):
        parser.error("Notarization requires --submit-to-apple and --notary-profile together")
    if args.submit_to_apple:
        if args.mode != "assemble" or not args.team or not args.sign_identity:
            parser.error("Apple submission requires assemble with --team and --sign-identity")
        if (not args.notary_profile.strip() or not args.notary_profile.isprintable()
                or args.notary_profile.startswith("-")):
            parser.error("Expected a Keychain profile name")
    if args.mode == "prepare" and (args.kit is not None or args.sha256 is not None):
        parser.error("--kit and --sha256 are for assemble only")
    if args.mode == "assemble" and not args.dry_run and (not args.kit or not args.sha256):
        parser.error("assemble requires --kit and --sha256")
    if args.sha256 is not None and not re.fullmatch("[0-9a-fA-F]{64}", args.sha256):
        parser.error("--sha256 must be the 64 hexadecimal digits of the trusted kit digest")
    args.output = (args.output or ROOT / "artifacts/desktop" / args.version / args.rid / args.mode).absolute()
    args.cache = args.cache.absolute()
    args.assets = args.assets.absolute()
    args.ocr = args.ocr.absolute()
    args.gpl = (args.gpl or args.assets / "FFmpeg-GPL-3.txt").absolute()
    suffix = ARCH[args.rid][1]
    args.wheel = (args.wheel or args.assets / f"imageio_ffmpeg-0.8.2-py3-none-macosx_{suffix}.whl").absolute()
    args.archive = f"FlyPin-build-inputs-{args.version}-{args.rid}.zip"
    return args


def run(args, *command):
    command = [str(item) for item in command]
    visible = command.copy()
    if "--notary-profile" in visible:
        visible[visible.index("--notary-profile") + 1] = "REDACTED"
    print("PLAN" if args.dry_run else "RUN",
          (subprocess.list2cmdline if os.name == "nt" else shlex.join)(visible), flush=True)
    if args.dry_run:
        return
    env = dict(os.environ, NUGET_PACKAGES=str(args.cache), NUGET_CERT_REVOCATION_MODE="offline",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_SKIP_FIRST_TIME_EXPERIENCE="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
    try:
        subprocess.run(command, check=True, env=env)
    except subprocess.CalledProcessError as error:
        error.cmd = visible
        raise


def script(args, name, *params):
    run(args, sys.executable, "-Bu", "-X", "utf8", SAVE / (name + ".py"), *params)


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def prepare(args, work):
    print("Local kit preparation only. No signing or timestamp service access.", flush=True)
    if not args.dry_run:
        if not args.cache.is_dir() or not args.ocr.is_dir():
            raise ValueError("Prepare requires local NuGet cache and OCR directories")
        node = args.assets / ("node-v22.22.2-darwin-" + args.rid[4:] + ".tar.gz")
        for path in (node, args.wheel, args.gpl):
            if not path.is_file():
                raise FileNotFoundError(path)
    # Isolate obj/ and bin/ from concurrent desktop builds in the same checkout.
    for project in ("Save", "Recording", "Host"):
        team = ["-p:FlyPinTeam=" + args.team] if args.team and project == "Host" else []
        run(args, args.dotnet, "publish", ROOT / "prototypes" / project, "-c", "Release", "-r", args.rid,
            "--self-contained", "true", "--artifacts-path", work / "artifacts", "--source", args.cache,
            "-p:NuGetAudit=false", "-p:EnableSourceControlManagerQueries=false", "-p:EnableSourceLink=false",
            "-p:DebugType=None", "-p:DebugSymbols=false",
            "-p:Version=" + args.version, "-o", work / project, *team)
    script(args, "stage_ocr", work / "Save", args.rid, args.assets, "--assets", args.ocr)
    stage = work / "stage"
    script(args, "build_macos", "prepare", args.rid, work / "Save", work / "Recording", args.cache,
           args.wheel, args.gpl, stage, "--version", args.version, "--host", work / "Host")
    listing = stage / "stage.json"
    if args.team:
        # The trusted ZIP digest covers this team pin and the hashes of the
        # host assemblies compiled with FlyPinTeam. The signed host also
        # checks its own embedded metadata during native package verification.
        if not args.dry_run:
            manifest = json.loads(listing.read_bytes())
            manifest["team"] = args.team
            listing.write_bytes(json.dumps(manifest, ensure_ascii=False, sort_keys=True).encode())
    stage_sha = "<stage.json SHA-256>" if args.dry_run else digest(listing)
    if args.team:
        print("KIT TEAM", args.team, "FlyPin.Host and final stage.json SHA256", stage_sha, flush=True)
    result = work / "result"
    script(args, "mac_distribution", "kit", stage, stage_sha, result)
    if not args.dry_run:
        sha = digest(result / args.archive)
        (result / "SHA256SUMS.txt").write_bytes(f"{sha}  {args.archive}\n".encode("ascii"))
    print("KIT", args.output / args.archive, "and SHA256SUMS.txt")


def extract_stage(args, stage):
    """Use only staged data from the kit. Run scripts and native sources from this checkout."""
    if args.kit.is_symlink() or not args.kit.is_file():
        raise ValueError("Choose a regular local kit ZIP")
    with args.kit.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != args.sha256.lower():
            raise ValueError("Offline kit SHA-256 mismatch")
        source.seek(0)
        with ZipFile(source) as archive:
            names = set()
            for item in archive.infolist():
                if not item.filename.startswith("stage/"):
                    continue
                parts = item.filename.rstrip("/").split("/")[1:]
                key = unicodedata.normalize("NFD", item.filename.rstrip("/")).casefold()
                if (not parts or key in names or any(part in ("", ".", "..") for part in parts)
                        or "\\" in item.filename or ":" in item.filename or stat.S_ISLNK(item.external_attr >> 16)):
                    raise ValueError("Invalid kit stage path: " + item.filename)
                names.add(key)
                target = stage.joinpath(*parts)
                if item.is_dir():
                    target.mkdir(parents=True, exist_ok=True)
                else:
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with archive.open(item) as src, target.open("xb") as dst:
                        shutil.copyfileobj(src, dst)
    manifest = json.loads((stage / "stage.json").read_bytes())
    info = plistlib.loads((stage / "Contents/Info.plist").read_bytes())
    if (manifest["rid"] != args.rid or not manifest.get("host")
            or info["CFBundleShortVersionString"] != args.version):
        raise ValueError("Expected a matching version, architecture and managed host")
    if args.sign_identity and manifest.get("team") != args.team:
        raise ValueError("Signing requires an offline kit prepared with the same --team")
    return digest(stage / "stage.json")


def assemble(args, work):
    machine = ARCH[args.rid][0]
    stage = work / "stage"
    print("VERIFY", args.kit or args.archive, args.sha256 or "<trusted ZIP SHA-256>",
          "extract stage only, require", args.version, machine, "Mac", flush=True)
    if not args.dry_run and (sys.platform != "darwin" or platform.machine() != machine):
        raise ValueError("Run assemble on the target " + machine + " Mac")
    stage_sha = "<stage.json SHA-256>" if args.dry_run else extract_stage(args, stage)
    # mac_distribution checks staged files and native input hashes, compiles
    # the three helpers, then reopens both final archives on this Mac.
    signing = []
    if args.sign_identity:
        signing = ["--sign-identity", args.sign_identity, "--team", args.team]
        print("Developer ID signing selected. codesign requests an Apple timestamp during assembly.", flush=True)
        if args.submit_to_apple:
            signing += ["--submit-to-apple", "--notary-profile", args.notary_profile]
            print("Apple notarization selected. Assembly will upload signed products to Apple and "
                  "save separate local evidence in notarization.json.", flush=True)
        else:
            print("No notarization or package upload.", flush=True)
    else:
        print("Unsigned assembly. No codesign timestamp service access.", flush=True)
    result = work / "result"
    script(args, "mac_distribution", "build", stage, stage_sha, result, *signing)
    if args.submit_to_apple and not args.dry_run:
        evidence = (result / "notarization.json").lstat()
        if not stat.S_ISREG(evidence.st_mode) or not evidence.st_size:
            raise ValueError("Expected a nonempty regular notarization.json before completing assembly")
    status = "Developer ID" if signing else "unsigned"
    notary = "Apple notarization" if args.submit_to_apple else "no notarization"
    print("PLAN ONLY, no upload" if args.dry_run else "LOCAL", args.output, f"FlyPin-{args.version}-{args.rid}.{{zip,dmg}}",
          f"FlyPin-Desktop-{args.version}-{args.rid}-managed.zip FlyPin-managed/",
          f"managed-files.sha256 SHA256SUMS.txt ({status}, {notary})")


def main():
    args = arguments()
    action = prepare if args.mode == "prepare" else assemble
    if args.dry_run:
        action(args, args.output.parent / "<work>")
        return
    if not __debug__ or sys.version_info < (3, 11):
        raise RuntimeError("Use Python 3.11+ with assertions enabled")
    if os.path.lexists(args.output):
        raise FileExistsError(f"Choose a new output directory: {args.output}")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="flypin-mac-", dir=args.output.parent) as tmp:
        work = Path(tmp)
        action(args, work)
        if os.path.lexists(args.output):
            raise FileExistsError(args.output)
        (work / "result").rename(args.output)


if __name__ == "__main__":
    main()

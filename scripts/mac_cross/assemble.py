"""Assemble isolated engineering archives without publishing a candidate record."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import tempfile
from types import SimpleNamespace

import archive
import disk_image
from helpers import ARCHES, HERE, PROGRAMS, compile_helpers, inspect

sys.path.insert(0, str(HERE.parent))
from build_desktop_macos import extract_stage
sys.path.pop(0)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def assemble(args, work, prepared=None):
    """prepared may point to helper outputs built earlier in the same local job."""
    if os.geteuid() == 0 or not __debug__ or not sys.platform.startswith("linux"):
        raise RuntimeError("Use a normal Linux user with Python assertions enabled")
    info = json.loads((args.input / "input.json").read_bytes())
    rid, version = info["rid"], info["version"]
    if (rid not in ARCHES or not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version)
            or info.get("team") is not None or info["commit"] != args.commit
            or not re.fullmatch("[a-f0-9]{40}", args.commit)):
        raise ValueError("Expected an unsigned kit and the corresponding source commit")
    kit = args.input / f"FlyPin-build-inputs-{version}-{rid}.zip"
    if info["artifacts"] != [{"path": kit.name, "bytes": kit.stat().st_size, "sha256": args.sha256}]:
        raise ValueError("Unexpected kit metadata")
    stage = work / "stage"
    digest = extract_stage(SimpleNamespace(kit=kit, sha256=args.sha256, rid=rid, version=version,
                                           sign_identity=None), stage)
    if json.loads((stage / "stage.json").read_bytes()).get("team") is not None:
        raise ValueError("Team-bound kits require the native build")
    if archive.distribution.preflight(stage, digest) != (rid, version):
        raise ValueError("Mismatched kit")
    app = work / "FlyPin.app"
    shutil.copytree(stage / "Contents", app / "Contents")
    native = app / "Contents/MacOS/env/recorder"
    if prepared is None:
        compile_helpers(rid, native, args.toolchain.resolve(strict=True))
    else:
        for name in PROGRAMS:
            path = prepared / ("FlyPin." + name)
            if path.is_symlink() or (native / path.name).exists():
                raise ValueError("Unexpected helper path")
            inspect(path, ARCHES[rid], name)
            shutil.copyfile(path, native / path.name)
    out = work / "products"
    out.mkdir()
    archive.package(app, stage, out, rid, version)
    report = dict(sourceCommit=args.commit, rid=rid, version=version, inputSHA256=args.sha256,
                  stageSHA256=digest, developerID=False, notarized=False, launchedOnMac=False,
                  classification="cross-built engineering only", managedActivation="requires team-bound signed build",
                  recipes={file.name: sha(file) for file in sorted(HERE.iterdir()) if file.is_file()},
                  helpers={name: sha(native / ("FlyPin." + name)) for name in PROGRAMS})
    (work / "build.json").write_text(json.dumps(report, indent=2))
    print("ZIPs assembled", rid, flush=True)


def finish(work, dmg_tools):
    report = json.loads((work / "build.json").read_bytes())
    rid, version = report["rid"], report["version"]
    out = work / "products"
    disk_image.build(work / "FlyPin.app", out / f"FlyPin-{version}-{rid}.dmg", dmg_tools)
    report["artifacts"] = [dict(path=p.name, bytes=p.stat().st_size, sha256=sha(p))
                           for p in sorted(out.iterdir())]
    (out / "engineering.json").write_text(json.dumps(report, indent=2) + "\n")
    (out / "SHA256SUMS.txt").write_text("".join(
        f"{p['sha256']}  {p['path']}\n" for p in report["artifacts"]))
    print("Engineering files only, not a native acceptance result.", rid, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("input", "toolchain", "dmg-tools", "output"):
        parser.add_argument("--" + key, type=Path, required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--sha256", required=True)
    args = parser.parse_args()
    if os.path.lexists(args.output):
        raise FileExistsError(args.output)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="flypin-cross-") as tmp:
        work = Path(tmp)
        assemble(args, work)
        finish(work, args.dmg_tools)
        with tempfile.TemporaryDirectory(dir=args.output.parent) as local:
            folder = Path(local) / "products"
            shutil.copytree(work / "products", folder)
            if os.path.lexists(args.output):
                raise FileExistsError(args.output)
            folder.rename(args.output)


if __name__ == "__main__":
    main()

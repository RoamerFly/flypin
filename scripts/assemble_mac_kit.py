"""Finish an unsigned test kit on a matching Mac without a Git checkout or SDK.

Copy this file next to input.json and the original ZIP. Pass the SHA-256 and
commit from the build station independently, since the ZIP contains executable
build scripts. Use build_candidate.py in a trusted checkout for signed builds.
"""
import argparse
import hashlib
import json
from pathlib import Path
import platform
import plistlib
import re
import stat
import subprocess
import sys
import tempfile
import unicodedata
from zipfile import ZipFile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def fingerprint(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sha256", required=True, help="Trusted SHA-256 of the complete input ZIP")
    parser.add_argument("--commit", required=True, help="Full commit recorded by the build station")
    parser.add_argument("--output", type=Path, help="Parent for a fresh osx-arm64 or osx-x64 directory")
    parser.add_argument("--plan", action="store_true", help="Print the transfer plan without running the kit")
    args = parser.parse_args()
    require(__debug__ and sys.version_info >= (3, 11), "Use Python 3.11+ without -O")
    root = Path(__file__).resolve().parent
    record = json.loads((root / "input.json").read_bytes())
    rid, version = record["rid"], record["version"]
    require(record["schema"] == 1 and record["commit"] == args.commit and
            re.fullmatch("[0-9a-f]{40}", args.commit) and
            re.fullmatch("[0-9A-Fa-f]{64}", args.sha256), "Invalid or mismatched transfer identifiers")
    require(record.get("team") is None, "Use the matching checkout and build_candidate.py for team-bound kits")
    require(rid in ("osx-arm64", "osx-x64") and re.fullmatch(r"[0-9]{1,5}([.][0-9]{1,5}){2}", version),
            "Invalid architecture or version")
    item, = record["artifacts"]
    name = f"FlyPin-build-inputs-{version}-{rid}.zip"
    archive = root / name
    require(item["path"] == name and not archive.is_symlink() and archive.is_file() and
            archive.stat().st_size == item["bytes"] and item["sha256"] == args.sha256.lower(),
            "Wrong kit or missing file")
    dest = (args.output or root.parent).resolve() / rid
    print("Unsigned local assembly", name, "->", dest, flush=True)
    if args.plan:
        return
    require(sys.platform == "darwin" and platform.machine() == ("arm64" if rid == "osx-arm64" else "x86_64"),
            "Use a matching Mac with Xcode command line tools")
    require(not dest.exists() and not dest.is_symlink(), "Destination already exists")
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=dest.parent, prefix="flypin-local-") as tmp:
        work = Path(tmp)
        output = work / "output"
        with archive.open("rb") as stream:
            require(hashlib.file_digest(stream, "sha256").hexdigest() == args.sha256.lower(), "Kit digest mismatch")
            stream.seek(0)
            with ZipFile(stream) as source:
                seen = set()
                for entry in source.infolist():
                    path = entry.filename.removesuffix("/")
                    key = unicodedata.normalize("NFD", path).casefold()
                    require(key not in seen and not any(p in ("", ".", "..") for p in path.split("/"))
                            and not any(c in path for c in "\\:") and not stat.S_ISLNK(entry.external_attr >> 16)
                            and path != "output" and not path.startswith("output/"), "Invalid kit entry")
                    seen.add(key)
                    source.extract(entry, work)
        stage = work / "stage/stage.json"
        spec = json.loads(stage.read_bytes())
        info = plistlib.loads((work / "stage/Contents/Info.plist").read_bytes())
        require(spec["rid"] == rid and spec.get("host") and not spec.get("team") and
                info["CFBundleShortVersionString"] == version, "Staged files and transfer information differ")
        subprocess.run([sys.executable, "-E", "-s", "-B", "prototypes/Save/mac_distribution.py", "build",
                        "stage", fingerprint(stage), "output"], cwd=work, check=True)
        products = []
        for name in (f"FlyPin-{version}-{rid}.zip", f"FlyPin-{version}-{rid}.dmg",
                     f"FlyPin-Desktop-{version}-{rid}-managed.zip", "managed-files.sha256"):
            file = output / name
            require(file.is_file() and not file.is_symlink() and file.stat().st_size, "Missing " + name)
            products.append(dict(path=name, bytes=file.stat().st_size, sha256=fingerprint(file)))
        result = dict(schema=1, commit=args.commit, version=version, rid=rid, artifacts=products)
        with (output / "candidate.json").open("x", encoding="utf-8") as report:
            json.dump(result, report, indent=2)
            report.write("\n")
        require(not dest.exists() and not dest.is_symlink(), "Destination is now occupied")
        output.rename(dest)
        print("Unsigned local packages ready. Signing, notarization and device tests pending.", dest)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError, TypeError, subprocess.CalledProcessError) as exc:
        sys.exit(f"Assembly stopped: {exc}")

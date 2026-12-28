"""Bind a targeted acceptance run to its immutable native build and individual package hashes."""
import hashlib
import json
import os
from pathlib import Path
import sys

rid, = sys.argv[1:]
if rid not in {"osx-arm64", "osx-x64", "linux-x64"}:
    raise ValueError("Unknown target")
source = Path("artifacts/ci-desktop") / rid
manifest = json.loads((source / "candidate.json").read_bytes())
if (manifest["commit"], manifest["version"], manifest["rid"]) != (
        os.environ["SOURCE_COMMIT"], os.environ["FLYPIN_VERSION"], rid):
    raise ValueError("The downloaded bundle does not match the requested source build")
for item in manifest["artifacts"]:
    name = item["path"]
    path = source / name
    if not name or path.name != name or path.is_symlink() or path.stat().st_size != item["bytes"]:
        raise ValueError(f"Invalid package entry {name!r}")
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != item["sha256"]:
            raise ValueError(f"Digest differs for {name}")
    print(f"::notice title=Package {rid}::{name} {item['sha256']}")
out = Path("artifacts/acceptance")
out.mkdir(parents=True, exist_ok=True)
(out / f"{rid}-inputs.json").write_text(json.dumps({
    "source_run": os.environ["SOURCE_RUN"], "candidate": manifest, "test_commit": os.environ["GITHUB_SHA"],
    "test_run": os.environ["GITHUB_RUN_ID"]
}, indent=2), encoding="utf-8")

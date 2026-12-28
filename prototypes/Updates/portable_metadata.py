"""Compute unsigned schema 2 fields for a locally built portable archive, without extracting it."""
import argparse
import hashlib
import json
import tarfile
import zipfile
from pathlib import Path


def metadata(path):
    hashes = {}
    total = 0

    def add(name, source):
        nonlocal total
        if not name or name in hashes or "\n" in name or "\r" in name:
            raise ValueError(f"Invalid or duplicate path: {name!r}")
        digest = hashlib.sha256()
        with source:
            while chunk := source.read(1024 * 1024):
                total += len(chunk)
                digest.update(chunk)
        hashes[name] = digest.hexdigest()

    if path.name.endswith("-Windows-x64-portable.zip"):
        rid, fmt = "win-x64", "zip"
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                if not entry.is_dir():
                    add(entry.filename, archive.open(entry))
    elif path.name.endswith("-linux-x64.tar.gz"):
        rid, fmt = "linux-x64", "tar.gz"
        with tarfile.open(path, "r|gz") as archive:
            for entry in archive:
                if entry.isdir():
                    continue
                if not entry.isfile() or not entry.name.startswith("flypin/"):
                    raise ValueError(f"Unexpected tar entry: {entry.name}")
                add(entry.name[7:], archive.extractfile(entry))
    else:
        raise ValueError("Expected a FlyPin Windows x64 portable zip or Linux x64 tar.gz")

    # .NET StringComparer.Ordinal compares UTF-16 code units.
    tree = hashlib.sha256()
    for name in sorted(hashes, key=lambda p: p.encode("utf-16-be")):
        tree.update(f"{hashes[name]}  {name}\n".encode("utf-8"))
    with path.open("rb") as source:
        digest = hashlib.file_digest(source, "sha256").hexdigest()
    return dict(rid=rid, format=fmt, asset=path.name, length=path.stat().st_size,
                sha256=digest, expandedBytes=total, treeSha256=tree.hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archives", type=Path, nargs="+")
    print(json.dumps([metadata(p) for p in parser.parse_args().archives], indent=2))

"""Match local packages and optional matrix records. Exit 0 for coverage, 1 for gaps, 2 for invalid input."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat


def packages(version):
    # Final package names match the desktop entries in PackageCatalog.cs.
    return {
        "win-x64": {
            "nsis": f"FlyPin-Desktop-{version}-Windows-x64-installer.exe",
            "zip": f"FlyPin-Desktop-{version}-Windows-x64-portable.zip",
        },
        **{rid: {fmt: f"FlyPin-{version}-{rid}.{fmt}" for fmt in ("dmg", "zip")}
           for rid in ("osx-arm64", "osx-x64")},
        "linux-x64": {
            "AppImage": f"FlyPin-{version}-linux-x64.AppImage",
            "deb": f"flypin_{version}-1_amd64.deb",
            "rpm": f"flypin-{version}-1.x86_64.rpm",
            "tar.gz": f"FlyPin-{version}-linux-x64.tar.gz",
        },
    }


def auxiliary(rid, version):
    if rid == "win-x64":
        return {f"FlyPin-Desktop-{version}-{rid}-managed.zip"}
    if rid == "linux-x64":
        return {f"FlyPin-Desktop-{version}-{rid}-managed.tar.gz",
                f"FlyPin-{version}-{rid}-components.zip"}
    return {f"FlyPin-Desktop-{version}-{rid}-managed.zip", "managed-files.sha256"}


def checked(path):
    info = path.lstat()
    if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError(f"Links and reparse points are not allowed: {path}")
    return info


def directory(path):
    for parent in (*reversed(path.parents), path):
        if not stat.S_ISDIR(checked(parent).st_mode):
            raise ValueError(f"Expected a directory: {parent}")


def read_file(path, manifest=False):
    info = checked(path)
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise ValueError(f"Expected a regular file without hard links: {path}")
    with open(path, "rb", opener=no_follow) as stream:
        if not os.path.samestat(info, os.fstat(stream.fileno())):
            raise ValueError(f"File replaced during inspection: {path}")
        if manifest:
            return json.load(stream, object_pairs_hook=unique_fields)
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
        after = os.fstat(stream.fileno())
        if (after.st_size, after.st_mtime_ns) != (info.st_size, info.st_mtime_ns):
            raise ValueError(f"File changed during inspection: {path}")
        return info.st_size, digest


def no_follow(name, flags):
    return os.open(name, flags | getattr(os, "O_NOFOLLOW", 0))


def unique_fields(pairs):
    result = dict(pairs)
    if len(result) != len(pairs):
        raise ValueError("Duplicate JSON field in candidate manifest")
    return result


def inspect_manifest(folder, version, commit, targets):
    path = folder / "candidate.json"
    data = read_file(path, manifest=True)
    base = {"schema", "commit", "version", "rid", "artifacts"}
    if (not isinstance(data, dict) or data.keys() not in (base, base | {"signingRequest"})
            or type(data["schema"]) is not int or data["schema"] != 1 or not isinstance(data["artifacts"], list)):
        raise ValueError(f"Invalid candidate schema: {path}")
    if data["version"] != version or data["commit"] != commit:
        raise ValueError(f"Candidate version or commit mismatch: {path}")
    rid = data["rid"]
    if not isinstance(rid, str) or rid not in targets or targets[rid]["directory"] is not None:
        raise ValueError(f"Unknown or duplicate target {rid!r}: {path}")

    target = targets[rid]
    target["directory"] = folder.name
    # This records the local build invocation. The independent review of the
    # delivered bytes and the certificate chain is explicitly still outstanding.
    if "signingRequest" in data:
        request = data["signingRequest"]
        if (not isinstance(request, dict) or request.keys() != {"kind", "fingerprint", "team"}
                or not isinstance(request["fingerprint"], str)
                or not re.fullmatch("[0-9A-Fa-f]{40}", request["fingerprint"])
                or (rid == "win-x64" and (request["kind"] != "authenticode" or request["team"] is not None))
                or (rid.startswith("osx-") and (request["kind"] != "developer-id" or not isinstance(request["team"], str)
                                                or not re.fullmatch("[A-Z0-9]{10}", request["team"])))
                or rid == "linux-x64"):
            raise ValueError(f"Invalid build signing parameters: {path}")
        target["signingRequest"] = request
    formats = {name: fmt for fmt, name in packages(version)[rid].items()}
    extras = auxiliary(rid, version)
    seen = set()
    for item in data["artifacts"]:
        if (not isinstance(item, dict) or item.keys() != {"path", "bytes", "sha256"}
                or not isinstance(item["path"], str) or type(item["bytes"]) is not int or item["bytes"] <= 0
                or not isinstance(item["sha256"], str) or not re.fullmatch("[0-9a-fA-F]{64}", item["sha256"])):
            raise ValueError(f"Invalid artifact metadata: {path}")
        parts = item["path"].split("/")
        if any(not p or p.endswith((".", " ")) or re.search(r'[\\:*?"<>|\x00-\x1f]', p) for p in parts):
            raise ValueError(f"Expected a relative POSIX path: {item['path']!r}")
        name = parts[-1]
        if name in seen or (name not in formats and name not in extras):
            raise ValueError(f"Unexpected or duplicate package for {rid} {version}: {name}")
        seen.add(name)
        artifact = folder.joinpath(*parts)
        directory(artifact.parent)
        size, digest = read_file(artifact)
        if size != item["bytes"] or digest != item["sha256"].lower():
            raise ValueError(f"Size or SHA-256 mismatch: {artifact}")
        target["artifacts"].append({"path": item["path"], "bytes": size, "sha256": digest,
                                    "format": formats.get(name)})
    target["missingFormats"] = [fmt for name, fmt in formats.items() if name not in seen]


def inventory(root, version, commit):
    directory(root)
    targets = {rid: {"directory": None, "artifacts": [], "missingFormats": list(formats)}
               for rid, formats in packages(version).items()}
    materials = []
    for folder in sorted(root.iterdir()):
        if not stat.S_ISDIR(checked(folder).st_mode):
            continue
        names = os.listdir(folder)
        if "candidate.json" not in names and "input.json" in names:
            checked(folder / "input.json")
            materials.append(folder.name)
            continue
        inspect_manifest(folder, version, commit, targets)

    return {"schema": 1, "version": version, "commit": commit, "scope": "local_file_inventory",
            "signatures": "not_checked", "acceptance": "not_checked", "inputDirectories": materials,
            "missingTargets": [rid for rid, t in targets.items() if not any(a["format"] for a in t["artifacts"])],
            "targets": targets}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--matrix", type=Path, help="Also match the desktop acceptance CSV to the same package files")
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", required=True)
    parser.add_argument("--output", type=Path, required=True, help="New inventory JSON file")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", args.version):
        parser.error("Expected a numeric X.Y.Z version")
    if not re.fullmatch("[0-9a-fA-F]{40}", args.commit):
        parser.error("Expected a full 40-character Git commit")
    try:
        directory(args.output.absolute().parent)
        report = inventory(args.root.absolute(), args.version, args.commit)
        if args.matrix:
            from candidate_results import summarize
            report["scope"] = "local_files_and_matrix_records"
            report["matrix"] = summarize(args.matrix, report)
        with args.output.open("x", encoding="utf-8", newline="\n") as stream:
            json.dump(report, stream, ensure_ascii=False, indent=2)
            stream.write("\n")
    except (OSError, ValueError, RecursionError) as exc:
        parser.error(str(exc))
    print("Local files only. Signatures and acceptance have not been checked.")
    for name in report["inputDirectories"]:
        print(f"{name}: build inputs only")
    missing = False
    for rid, target in report["targets"].items():
        if target["missingFormats"]:
            missing = True
            print(f"{rid}: missing {', '.join(target['missingFormats'])}")
    if args.matrix:
        summary = report["matrix"]
        print("Matrix", summary["counts"], "Evidence and signatures need separate review.")
        missing |= not summary["complete"]
    return int(missing)


if __name__ == "__main__":
    raise SystemExit(main())

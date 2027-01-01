"""Inspect native Mac/Linux unsigned candidate archives without extracting or running them."""
import argparse
import hashlib
import json
from pathlib import Path
import plistlib
import re
import stat
import tarfile
import zipfile

from distribution_inputs import APP, MEDIA, require, scan


def sums(path):
    result = {}
    for row in path.read_text(encoding="utf-8").splitlines():
        digest, name = row.split("  ", 1)
        require(re.fullmatch("[a-f0-9]{64}", digest) and name not in result, f"Bad checksum line in {path.name}")
        result[name] = digest
    return result


def inventory(folder, rid, version, commit):
    base = f"FlyPin-{version}-{rid}"
    pair = [base, f"FlyPin-Desktop-{version}-{rid}-managed"]
    if rid == "linux-x64":
        pair = [name + ".tar.gz" for name in pair]
        extras = [base+".AppImage", base+"-components.zip", f"flypin_{version}-1_amd64.deb",
                  f"flypin-{version}-1.x86_64.rpm"]
    else:
        pair = [name + ".zip" for name in pair]
        extras = [base+".dmg", "managed-files.sha256"]
    doc = json.loads((folder/"candidate.json").read_bytes())
    require((doc["schema"], doc["rid"], doc["version"], doc["commit"]) == (1, rid, version, commit)
            and "signingRequest" not in doc, "Expected an unsigned build from this checkout")
    hashes = sums(folder/"SHA256SUMS.txt")
    expected = set(pair + extras)
    require(set(hashes) == expected and len(doc["artifacts"]) == len(expected)
            and {item["path"] for item in doc["artifacts"]} == expected, "Candidate product list mismatch")
    for item in doc["artifacts"]:
        path = folder/item["path"]
        require(not path.is_symlink() and path.is_file() and path.stat().st_size == item["bytes"] > 0,
                f"Missing or wrong length: {path.name}")
        with path.open("rb") as stream:
            require(hashes[path.name] == item["sha256"] == hashlib.file_digest(stream, "sha256").hexdigest(),
                    f"Candidate digest mismatch: {path.name}")
    return pair, hashes


def members(path):
    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as archive:
            for entry in archive.infolist():
                mode = entry.external_attr >> 16
                if entry.is_dir():
                    continue
                require(stat.S_IFMT(mode) in (0, stat.S_IFREG), f"Unexpected ZIP link: {entry.filename}")
                with archive.open(entry) as stream:
                    yield entry.filename, mode, stream
    else:
        with tarfile.open(path, "r|gz") as archive:
            for entry in archive:
                if entry.isdir():
                    continue
                require(entry.isfile(), f"Unexpected tar link: {entry.name}")
                with archive.extractfile(entry) as stream:
                    yield entry.name, entry.mode, stream


def version_resource(data):
    # The CLI PE's VS_VERSION_INFO contains an aligned UTF-16 FileVersion string.
    marker = "FileVersion\0".encode("utf-16-le")
    start = data.rfind(marker)
    require(data[:2] == b"MZ" and start >= 0, "Missing CLI file version resource")
    offset = (start + len(marker) + 3) & ~3
    return data[offset:offset+64].decode("utf-16-le", errors="replace").split("\0", 1)[0]


def inspect(path, rid, version, managed):
    mac = rid.startswith("osx-")
    top = ("FlyPin-managed/" if mac else "FlyPin-portable/") if managed else ""
    prefix = top + ("FlyPin.app/" if mac else "FlyPin/" if managed else "flypin/")
    app = prefix + ("Contents/MacOS/" if mac else "")
    modules = {"FlyPin.Save": app, "FlyPin.Core": app, "FlyPin.Recording": app+"env/recorder/"}
    if managed:
        modules["FlyPin.Host"] = top+"host/"
    files, docs, versions, headers = {}, {}, {}, {}
    dlls = {root+name+".dll": name for name, root in modules.items()}
    configs = {root+name+".deps.json" for name, root in modules.items() if name != "FlyPin.Core"}
    configs.add(app+"env/runtime-manifest.json")
    plist = prefix+"Contents/Info.plist"
    if mac:
        configs.add(plist)
    launchers = {root+name for name, root in modules.items() if name != "FlyPin.Core"}
    for name, mode, stream in members(path):
        require(name not in files and not any(p in ("", ".", "..") for p in name.split("/"))
                and "\\" not in name, f"Invalid archive member {name}")
        require(name.startswith(prefix) or managed and (name.startswith(top+"host/") or
                not mac and name == top+"Start-FlyPin.sh"), f"Unexpected archive location {name}")
        if name in dlls or name in configs:
            data = stream.read()
            if name in configs:
                docs[name] = data
            else:
                module = dlls[name]
                versions[module] = version_resource(data)
                require(versions[module] == version+".0", f"{name} file version {versions[module]} != {version}.0")
                if module+".dll" in (APP, MEDIA):
                    scan(module+".dll", data)
                for flag in ("test-end-encoder", "catalog.fixture.invalid"):
                    require(flag.encode() not in data and flag.encode("utf-16-le") not in data,
                            f"Test-only value {flag} found in {name}")
            digest = hashlib.sha256(data).hexdigest()
            length = len(data)
        else:
            sha = hashlib.sha256()
            length = 0
            while block := stream.read(1024*1024):
                if length == 0 and name in launchers:
                    headers[name] = block[:20]
                sha.update(block)
                length += len(block)
            digest = sha.hexdigest()
        files[name] = (digest, length, bool(mode & stat.S_IXUSR))
    require(versions.keys() == modules.keys() and configs == docs.keys(), f"Incomplete modules in {path.name}")
    for name, header in headers.items():
        cpu = 0x0100000c if rid == "osx-arm64" else 0x01000007
        valid = (header[:4] == b"\xcf\xfa\xed\xfe" and int.from_bytes(header[4:8], "little") == cpu
                 if mac else header[:6] == b"\x7fELF\x02\x01" and header[18:20] == b"\x3e\x00")
        require(valid and files[name][2], f"Wrong architecture or non-executable launcher: {name}")
    require(launchers == headers.keys(), f"Missing native launcher in {path.name}")
    for module, root in modules.items():
        if module == "FlyPin.Core":
            continue
        deps = json.loads(docs[root+module+".deps.json"])
        target = deps["runtimeTarget"]["name"]
        require(target.endswith("/"+rid) and module+"/"+version in deps["targets"][target],
                f"Wrong dependency graph for {module}")
    if mac:
        info = plistlib.loads(docs[plist])
        require(info["CFBundleVersion"] == info["CFBundleShortVersionString"] == version and
                info["CFBundleExecutable"] == "FlyPin.Save", "Incorrect app metadata")
        if managed:
            require(sums(path.parent/"managed-files.sha256") == {k: v[0] for k, v in files.items()},
                    "Managed file checksums do not match the final ZIP")
    elif managed:
        require(files[top+"Start-FlyPin.sh"][2], "Managed Linux launcher not executable")
    manifest = json.loads(docs[app+"env/runtime-manifest.json"])
    components = {name[len(app):]: item[:2] for name, item in files.items()
                  if name.startswith(tuple(app+"env/"+d+"/" for d in ("bin", "ocr", "recorder")))}
    listed = {item["path"]: (item["sha256"], item["bytes"]) for item in manifest["files"]}
    require(manifest["rid"] == rid and manifest["version"] == 1 and len(listed) == len(manifest["files"])
            and components == listed, f"Runtime inventory mismatch in {path.name}")
    for tool in ("env/bin/node", "env/bin/ffmpeg", "env/recorder/FlyPin.Recording"):
        require(files[app+tool][2], f"Not executable: {tool}")
    tree = {k[len(prefix):]: v for k, v in files.items() if k.startswith(prefix)}
    return tree, dict(archive=path.name, files=len(files), components=len(listed), versions=versions,
                      modules={module: files[k][0] for k, module in dlls.items()})


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("folder", type=Path)
    parser.add_argument("version")
    parser.add_argument("rid", choices=["osx-arm64", "osx-x64", "linux-x64"])
    parser.add_argument("commit")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    require(re.fullmatch("[0-9a-f]{40}", args.commit) and re.fullmatch(r"\d+\.\d+\.\d+", args.version),
            "Expected the full commit and numeric desktop version")
    pair, hashes = inventory(args.folder, args.rid, args.version, args.commit)
    plain, first = inspect(args.folder/pair[0], args.rid, args.version, False)
    managed, second = inspect(args.folder/pair[1], args.rid, args.version, True)
    changes = sorted(k for k in plain.keys() | managed.keys() if plain.get(k) != managed.get(k))
    require(not changes, f"Application tree mismatch (SHA-256, size, owner execute bit): {changes[:8]}")
    tree = hashlib.sha256(json.dumps(plain, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    report = dict(rid=args.rid, version=args.version, commit=args.commit, sha256=hashes,
                  packages=[first, second], identicalFiles=len(plain), treeSha256=tree)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("x", encoding="utf-8") as out:
        json.dump(report, out, indent=2)
    print(f"::notice title=Candidate modules::{args.rid} {args.version} {args.commit} "
          f"products={len(hashes)} identical={len(plain)} components={first['components']} "
          f"versions={second['versions']} tree={tree}")


if __name__ == "__main__":
    main()

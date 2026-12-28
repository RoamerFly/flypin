"""Wrap local desktop package output with the sibling update host. No publishing or signing."""
import argparse
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import sys
import tarfile
import tempfile
from zipfile import ZipFile, ZIP_DEFLATED

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Save"))
from package_notices import collect, require
from check_publish import check_native


def payload(source, app, windows):
    seen = set()

    def write(name, stream, mode):
        path = PurePosixPath(name)
        parts = name.split("/")
        require(not path.is_absolute() and not any(p in ("", ".", "..") or p.endswith((".", " ")) or
                "\\" in p or ":" in p for p in parts), name)
        key = name.casefold()
        require(key not in seen and len(seen) < 8192 and
                parts[0].lower() not in ("uninstall.exe", ".flypin-desktop-install", ".flypin-install",
                                         ".flypin-install.lock") and
                not key.startswith(("env/data/", "env/temp/")), name)
        seen.add(key)
        file = app / path
        file.parent.mkdir(parents=True, exist_ok=True)
        with stream, file.open("xb") as dest:
            shutil.copyfileobj(stream, dest)
        if not windows:
            file.chmod(0o755 if mode & 0o111 else 0o644)

    if windows:
        with ZipFile(source) as archive:
            for entry in archive.infolist():
                if entry.is_dir():
                    continue
                require(entry.external_attr >> 28 in (0, 8) and not entry.external_attr & 0x400, entry.filename)
                write(entry.filename, archive.open(entry), 0)
    else:
        with tarfile.open(source, "r|gz") as archive:
            for entry in archive:
                if entry.isdir():
                    continue
                require(entry.isfile() and entry.name.startswith("flypin/"), entry.name)
                write(entry.name[7:], archive.extractfile(entry), entry.mode)


def build(source, host, cache, output):
    win = source.name.endswith("-portable.zip")
    pattern = (r"FlyPin-Desktop-(\d+\.\d+\.\d+)-Windows-x64-portable\.zip" if win
               else r"FlyPin-(\d+\.\d+\.\d+)-linux-x64\.tar\.gz")
    match = re.fullmatch(pattern, source.name)
    require(match and (win or sys.platform.startswith("linux")), "Use a clean Windows ZIP or build tar on Linux")
    version = match.group(1)
    rid = "win-x64" if win else "linux-x64"
    output.mkdir(exist_ok=True, parents=True)
    final = output / (f"FlyPin-Desktop-{version}-{rid}-managed" + (".zip" if win else ".tar.gz"))
    require(not final.exists() and not host.is_symlink() and not any(p.is_symlink() for p in host.rglob("*")),
            "Use a clean host publish and a fresh output")
    with tempfile.TemporaryDirectory(prefix="managed-", dir=output) as tmp:
        root = Path(tmp) / "FlyPin-portable"
        app, helper = root / "FlyPin", root / "host"
        (root / "incoming").mkdir(parents=True)
        shutil.copytree(host, helper, ignore=shutil.ignore_patterns("*.pdb"))
        notices = Path(tmp) / "notices"
        notices.mkdir()
        actual, _, _ = collect(helper, cache, notices, "FlyPin.Host")
        require(actual == rid, "Update host architecture mismatch")
        notices.rename(helper / "notices")
        payload(source, app, win)
        for folder, name, exe in ((helper, "FlyPin.Host", "FlyPin.Host.exe" if win else "FlyPin.Host"),
                                  (app, "FlyPin.Save", "FlyPin.exe" if win else "FlyPin.Save")):
            check_native(folder / exe, rid)
            deps = json.loads((folder / (name + ".deps.json")).read_bytes())
            target = deps["runtimeTarget"]["name"]
            require(target.endswith("/" + rid) and name + "/" + version in deps["targets"][target],
                    "Version mismatch for " + name)
            if not win:
                (folder / exe).chmod(0o755)
        manifest = json.loads((app / "env/runtime-manifest.json").read_bytes())
        require(manifest["rid"] == rid and manifest["files"], "Missing desktop runtime inventory")
        package = Path(tmp) / final.name
        if win:
            # Do not interpolate dropped paths in cmd.exe. Drop files directly
            # on host/FlyPin.Host.exe, whose argv never passes through a shell.
            (root / "Start-FlyPin.cmd").write_bytes(
                b'@"%~dp0host\\FlyPin.Host.exe" --launch\r\n@if errorlevel 1 pause\r\n')
            with ZipFile(package, "x", ZIP_DEFLATED, compresslevel=2) as archive:
                for file in sorted(root.rglob("*")):
                    if file.is_file() or file.name == "incoming":
                        archive.write(file, file.relative_to(root).as_posix())
        else:
            launcher = root / "Start-FlyPin.sh"
            launcher.write_text('#!/bin/sh\nset -eu\nexec "$(dirname -- "$0")/host/FlyPin.Host" --launch "$@"\n')
            launcher.chmod(0o755)
            with tarfile.open(package, "x:gz", compresslevel=2) as archive:
                archive.add(root, arcname=root.name)
        os.link(package, final)
    print("PASS managed package", final)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("source", "host", "cache", "output"):
        parser.add_argument(key, type=Path)
    build(**vars(parser.parse_args()))

"""Create an internal, unsigned HFS+ UDIF on Linux without mounting a disk.

Use the unprivileged tools built by build_dmg_tools.sh. The app must be an
ordinary, link-free directory on a filesystem with the intended Unix modes.
This checks on-disk contents only. Finder, signing and startup need a Mac.
"""
import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess as sp
import tempfile
import unicodedata


def name(value):
    # HFS+ decomposes Unicode 3.2, except for three excluded code ranges.
    value = "".join(c if (0x2000 <= ord(c) <= 0x2fff or 0xf900 <= ord(c) <= 0xfaff or
                          0x2f800 <= ord(c) <= 0x2faff)
                    else unicodedata.ucd_3_2_0.normalize("NFD", c) for c in value)
    if ":" in value or any(ord(c) < 32 for c in value) or len(value.encode("utf-16-le")) > 510:
        raise ValueError(f"Unsupported HFS+ component {value!r}")
    return value


def inventory(app):
    # An individual 'add' has no tar header's 100-byte name limitation.
    entries, folders, seen = {}, {"/": {}}, set()
    for path in [app, *sorted(app.rglob("*"))]:
        info = path.lstat()
        if not (stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode)) or info.st_mode & 0o7000:
            raise ValueError(f"Unexpected file type or special permissions on {path}")
        parts = [name(p) for p in path.relative_to(app.parent).parts]
        dest = "/" + "/".join(parts)
        if dest.casefold() in seen:
            raise ValueError(f"Duplicate name on the case-insensitive volume: {dest}")
        seen.add(dest.casefold())
        parent = "/" + "/".join(parts[:-1])
        folder = stat.S_ISDIR(info.st_mode)
        if folder:
            folders[dest] = {}
        mode = stat.S_IMODE(info.st_mode)
        folders[parent][parts[-1]] = (stat.S_IFMT(info.st_mode) | mode, None if folder else info.st_size)
        entries[dest] = (path, folder, mode, info.st_size)
    return entries, folders


def digest(path):
    with path.open("rb") as file:
        return hashlib.file_digest(file, "sha256").digest()


def run(*args):
    result = sp.run(args, stdout=sp.PIPE, stderr=sp.PIPE)
    if result.returncode:
        reason = (result.stdout[-1500:] + result.stderr[-1500:]).decode("utf8", errors="replace")
        raise RuntimeError(f"{args[0]} failed ({result.returncode}) {reason}")
    return result.stdout


def inspect_image(tools, raw, folders, entries):
    with raw.open("rb") as stream:
        stream.seek(1024)
        if stream.read(4) != b"H+\0\x04":
            raise ValueError("Expected an HFS+ volume")
    print(run(tools / "fsck.hfsplus", "-fn", raw).decode().strip())
    hfs = tools / "hfsplus"
    pattern = re.compile(r"^([0-7]{6})\s+\d+\s+\d+\s+(\d+)\s+\d+/\s*\d+/\d+ \d+:\d+ (.+)$")
    for folder, expected in folders.items():
        listing = run(hfs, raw, "ls", folder).decode("utf-8")
        remaining = expected.copy()
        for line in listing.split("\n"):
            match = pattern.fullmatch(line)
            if not match:
                continue
            mode, number, component = match.groups()
            if folder == "/" and component not in expected:
                continue  # mkfs creates private metadata at the volume root.
            wanted = remaining.pop(component, None)
            current = int(mode, 8)
            if wanted != (current, None if stat.S_ISDIR(current) else int(number)):
                raise ValueError(f"Wrong size, name or permissions in {folder} for {line!r}, expected {wanted}")
        if remaining:
            raise ValueError(f"Missing entries in {folder}: {list(remaining)[:5]!r}, listing {listing[:360]!r}")
    for dest, (source, folder, _, _) in entries.items():
        if folder:
            continue
        with sp.Popen([hfs, raw, "cat", dest], stdout=sp.PIPE) as proc:
            actual = hashlib.file_digest(proc.stdout, "sha256").digest()
        if proc.returncode or actual != digest(source):
            raise ValueError(f"File content mismatch: {dest}")


def build(app, output, tools):
    if os.geteuid() == 0:
        raise ValueError("Run as a regular user")
    if app.is_symlink() or not app.is_dir() or app.name != "FlyPin.app":
        raise ValueError("Supply the staged FlyPin.app directory")
    app = app.resolve()
    output = output.parent.resolve() / output.name
    if output.suffix != ".dmg" or output.is_relative_to(app) or os.path.lexists(output):
        raise ValueError("Supply a fresh .dmg path outside the app")
    tools = tools.resolve(strict=True)
    for tool in ("mkfs.hfsplus", "hfsplus", "dmg", "fsck.hfsplus"):
        if not (tools / tool).is_file() or not os.access(tools / tool, os.X_OK):
            raise ValueError(f"Missing tool {tool}")
    entries, folders = inventory(app)
    files = [(mode, size) for _, folder, mode, size in entries.values() if not folder]
    if not files:
        raise ValueError("Empty application")
    used = sum((size + 4095) // 4096 * 4096 for _, size in files)
    mib = 1 << 20
    # Allow for HFS+ catalog keys, metadata files, allocation blocks and growth.
    volume = max(64, (used + used // 8 + len(entries) * 4096 + mib - 1) // mib + 24) * mib
    if volume >= 1 << 32:
        raise ValueError("Volume exceeds the 32-bit byte count of the pinned DMG builder")
    output.parent.mkdir(parents=True, exist_ok=True)
    print("HFS+ bytes", volume, "source bytes", sum(size for _, size in files),
          "files", len(files), "directories", len(folders) - 1,
          "executable files", sum(bool(mode & 0o111) for mode, _ in files))
    with tempfile.TemporaryDirectory(prefix="flypin-hfs-") as temp:
        raw, dmg, decoded = (Path(temp) / n for n in ("staged.hfs", "image.dmg", "decoded.hfs"))
        with raw.open("xb") as disk:
            disk.truncate(volume)
        run(tools / "mkfs.hfsplus", "-v", "FlyPin", "-b", "4096", raw)
        hfs = tools / "hfsplus"
        for dest, (source, folder, mode, _) in entries.items():
            if folder:
                run(hfs, raw, "mkdir", dest)
            else:
                run(hfs, raw, "add", source, dest)
            if mode != (0o755 if folder else 0o644):
                run(hfs, raw, "chmod", format(mode, "o"), dest)
        run(tools / "dmg", "build", raw, dmg)
        with dmg.open("rb") as file:
            file.seek(-512, os.SEEK_END)
            if file.read(4) != b"koly":
                raise ValueError("Missing UDIF trailer")
        # Read the final UDIF, not merely the filesystem used to create it.
        run(tools / "dmg", "extract", dmg, decoded)
        if decoded.stat().st_size != volume or digest(decoded) != digest(raw):
            raise ValueError("HFS+ image changed during DMG round-trip")
        inspect_image(tools, decoded, folders, entries)
        with tempfile.TemporaryDirectory(prefix=".flypin-", dir=output.parent) as stage:
            staged = Path(stage) / "verified.dmg"
            shutil.copyfile(dmg, staged)
            os.link(staged, output)
        print("Verified HFS+ contents and modes", output, dmg.stat().st_size, digest(dmg).hex())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("app", "output", "tools"):
        parser.add_argument("--" + arg, type=Path, required=True)
    opts = parser.parse_args()
    build(opts.app, opts.output, opts.tools)

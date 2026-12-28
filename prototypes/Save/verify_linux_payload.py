"""Compare local Linux application trees, including a managed tarball when supplied."""
import argparse
import hashlib
import os
from pathlib import Path, PurePosixPath
import subprocess as sp
import tarfile
import tempfile

from build_appimage import RUNTIME_SHA256
from linux_components import MANIFEST, PROGRAMS, REQUIRED


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def reference(image, runtime):
    if digest(runtime) != RUNTIME_SHA256:
        raise ValueError("Unexpected AppImage runtime")
    offset = runtime.stat().st_size
    with image.open("rb") as stream:
        if stream.read(offset) != runtime.read_bytes():
            raise ValueError("AppImage runtime mismatch")
    with tempfile.TemporaryDirectory() as tmp:
        dest = Path(tmp) / "image"
        sp.run(["unsquashfs", "-no-progress", "-quiet", "-offset", str(offset),
                "-d", dest, image, "usr/bin"], check=True, timeout=120)
        root = dest / "usr/bin"
        files = {}
        for path in root.rglob("*"):
            name = path.relative_to(root).as_posix()
            if path.is_symlink() or not (path.is_file() or path.is_dir()):
                raise ValueError(f"Unexpected entry {name}")
            if path.is_file():
                if name in PROGRAMS and path.stat().st_mode & 0o111 != 0o111:
                    raise ValueError(f"Not executable: {name}")
                files[name] = digest(path)
        if not (PROGRAMS | REQUIRED | {MANIFEST}) <= files.keys() or (root / "env/data").exists():
            raise ValueError("Incomplete payload or local user data")
        return files


def compare(stream, prefix, expected):
    seen = set()
    with tarfile.open(fileobj=stream, mode="r|*") as archive:
        for item in archive:
            path = PurePosixPath(item.name)
            if path.is_absolute() or ".." in path.parts:
                raise ValueError(f"Invalid path {path}")
            if not path.is_relative_to(prefix) or item.isdir():
                continue
            name = path.relative_to(prefix).as_posix()
            if not item.isfile() or name in seen or name not in expected:
                raise ValueError(f"Unexpected file {name}")
            if name in PROGRAMS and item.mode & 0o111 != 0o111:
                raise ValueError(f"Not executable: {name}")
            with archive.extractfile(item) as data:
                if hashlib.file_digest(data, "sha256").hexdigest() != expected[name]:
                    raise ValueError(f"Changed file {name}")
            seen.add(name)
    if seen != expected.keys():
        raise ValueError(f"Missing files {sorted(expected.keys() - seen)[:5]}")


def verify(image, runtime, packages, output):
    if os.geteuid() == 0:
        raise ValueError("Use a regular Linux user")
    expected = reference(image, runtime)
    sums = []
    formats = [("*.deb", ["dpkg-deb", "--fsys-tarfile", "-"], "opt/flypin"),
               ("*.rpm", ["rpm2archive", "-n", "-"], "opt/flypin"),
               ("FlyPin-*-linux-x64.tar.gz", None, "flypin")]
    managed = "FlyPin-Desktop-*-linux-x64-managed.tar.gz"
    if any(packages.glob(managed)):
        formats.append((managed, None, "FlyPin-portable/FlyPin"))
    for pattern, command, prefix in formats:
        package, = packages.glob(pattern)
        with package.open("rb") as source:
            if command:
                with sp.Popen(command, stdin=source, stdout=sp.PIPE) as proc:
                    compare(proc.stdout, prefix, expected)
                    while proc.stdout.read(1024 * 1024):
                        pass
                    if proc.wait(timeout=30):
                        raise ValueError(f"Cannot read {package.name}")
            else:
                compare(source, prefix, expected)
        print("PASS", package.name, len(expected), "files match AppImage")
        sums.append(f"{digest(package)}  {package.name}")
    output.mkdir()
    (output / "SHA256SUMS.txt").write_text("\n".join(sums) + "\n")
    (output / "AppImage.sha256").write_text(f"{digest(image)}  {image.name}\n")
    (output / "payload.sha256").write_text("".join(
        f"{expected[name]}  {name}\n" for name in sorted(expected)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("image", "runtime", "packages", "output"):
        parser.add_argument(name, type=Path)
    verify(**vars(parser.parse_args()))

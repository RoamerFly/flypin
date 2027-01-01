"""Materialize a private Clang/LLD toolchain from verified Ubuntu 24.04 packages."""
import argparse
import hashlib
import os
from pathlib import Path
import platform
import subprocess
import tempfile
from zipfile import ZipFile

# APT SHA-256 for Ubuntu noble-updates 20.1.2-0ubuntu1~24.04.3, amd64.
PACKAGES = {
    "lld-20": "50d8db763d3e3526c050d01c2c8c9c94e3f94cca6f7dbdb8f9a4c65aefefcf83",
    "clang-20": "d3fec854d8b998510a6f525ba397123563be091939d11131ce2dff02ed9368bc",
    "libclang-common-20-dev": "1f50ed5cb36909b83e885e5e507ccb8a54c70816f4f6574d6190cfa5cf95a891",
    "libclang-cpp20": "0dc8f6d4cc8588e963fa86414c93f6065766211064cdc766e588c9b882b0714b"
}
ZIG = "6eb9d4d759b292c83810dbee2e9e8e3fbfbf01d864e6e9811bae711fd74e1c2f"
BASE = "https://archive.ubuntu.com/ubuntu/pool/universe/l/llvm-toolchain-20/"


def verify(path, expected):
    if path.is_symlink() or not path.is_file():
        raise FileNotFoundError(path)
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            raise ValueError(f"Wrong SHA-256 for {path}")


def prepare(args):
    if os.geteuid() == 0 or platform.system() != "Linux" or platform.machine() != "x86_64":
        raise ValueError("Use a regular Linux x86-64 account")
    if os.path.lexists(args.output):
        raise FileExistsError(args.output)
    verify(args.zig, ZIG)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.output.parent) as folder:
        work = Path(folder)
        result = work / "cross"
        with ZipFile(args.zig) as z:
            for entry in z.namelist():
                if entry.startswith(("ziglang/lib/libc/include/any-macos-any/", "ziglang/lib/libc/darwin/")):
                    z.extract(entry, result)
        for package, expected in PACKAGES.items():
            name = package + "_20.1.2-0ubuntu1~24.04.3_amd64.deb"
            path = args.debs / name if args.debs else work / name
            if args.fetch:
                subprocess.run(["curl", "--fail", "--location", "--proto", "=https", "--proto-redir", "=https",
                                "--max-time", "120", "-o", path, BASE + name], check=True)
            verify(path, expected)
            subprocess.run(["dpkg-deb", "-x", path, result / "tools"], check=True)
        if os.path.lexists(args.output):
            raise FileExistsError(args.output)
        result.rename(args.output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zig", type=Path, required=True, help="Cached Linux Zig 0.14.1 wheel")
    parser.add_argument("--output", type=Path, required=True)
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--debs", type=Path, help="Folder containing the four original .deb files")
    group.add_argument("--fetch", action="store_true", help="Download the pinned Ubuntu build tools")
    prepare(parser.parse_args())

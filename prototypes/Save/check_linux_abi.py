"""Check ELF glibc symbol requirements without loading packaged programs."""
import os
from linux_encoder import FILES, verify
from pathlib import Path
import re
import subprocess
import sys


def check(folder):
    ceiling = (2, 28)
    highest = ()
    count = 0
    for path in sorted(folder.rglob("*")):
        if not path.is_file():
            continue
        with path.open("rb") as stream:
            if stream.read(4) != b"\x7fELF":
                continue
        count += 1
        report = subprocess.check_output(["readelf", "-VW", path], timeout=15,
                                         env=dict(os.environ, LC_ALL="C"), text=True)
        needs = report.partition("Version needs section")[2]
        for name in re.findall(r"Name: GLIBC_(\S+)", needs):
            if name == "PRIVATE" and path.relative_to(folder).as_posix() == "env/bin/ffmpeg":
                # This specific encoder uses resolver internals. It still needs
                # per-distribution runtime tests, even below the numeric ceiling.
                verify(path, FILES["env/bin/ffmpeg"])
                print("WARNING pinned FFmpeg imports GLIBC_PRIVATE, verify on each distribution")
                continue
            if not re.fullmatch(r"[0-9]+(?:\.[0-9]+)+", name):
                raise ValueError(f"{path.name}: unsupported GLIBC_{name}")
            version = tuple(map(int, name.split(".")))
            if version > ceiling:
                raise ValueError(f"{path.relative_to(folder)} needs GLIBC_{name} above 2.28. "
                                 "For the capture guard, run linux_encoder.py with --zig.")
            highest = max(highest, version)
    if not count or not highest:
        raise ValueError("No dynamic glibc requirements found")
    print("PASS", count, "ELF files, highest numbered GLIBC requirement", ".".join(map(str, highest)))


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))

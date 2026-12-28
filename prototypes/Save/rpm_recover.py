"""RPM post-install step, embedded with this build's file list by build_linux.py."""
import os
from pathlib import Path
import re
import stat
import sys


def trusted(path, directory=False):
    meta = path.lstat()
    kind = stat.S_ISDIR(meta.st_mode) if directory else stat.S_ISREG(meta.st_mode) and meta.st_nlink == 1
    return kind and meta.st_uid == 0 and not meta.st_mode & 0o022


def matches(staged, installed):
    if not trusted(staged) or not trusted(installed):
        return None
    size = staged.stat().st_size
    total = installed.stat().st_size
    if not size or size > total:
        return None
    with staged.open("rb") as old, installed.open("rb") as new:
        while chunk := old.read(1048576):
            if chunk != new.read(len(chunk)):
                return None
    return "complete" if size == total else "partial"


def recover(root, inventory):
    directories = {}
    for name in inventory:
        path = root / name
        directories.setdefault(path.parent, set()).add(path.name)
    batches = {}
    for folder, names in directories.items():
        if not all(trusted(part, True) for part in [*reversed(folder.parents), folder]):
            continue
        for path in folder.iterdir():
            base, sep, stamp = path.name.rpartition(";")
            if not sep or base not in names or not re.fullmatch("[0-9a-f]{8}", stamp):
                continue
            try:
                state = matches(path, folder / base)
            except OSError:
                continue
            if state:
                batches.setdefault(stamp, []).append((path, state))
    for stamp, candidates in batches.items():
        # A lone lookalike is never evidence of an interrupted RPM transaction.
        complete = [p for p, state in candidates if state == "complete"]
        if len(complete) < 3 or not any(p.name.endswith(".dll;" + stamp) for p in complete):
            continue
        partial = [p for p, state in candidates if state == "partial"]
        # RPM writes one file at a time. Only remove a partial component when
        # it is the unique in-progress file and its bytes match the new copy.
        if len(partial) == 1 and partial[0].stat().st_size >= 65536:
            complete.extend(partial)
        for path in complete:
            path.unlink()
        print("FlyPin recovered RPM staging files:", stamp, len(complete))


if __name__ == "__main__":
    try:
        recover(Path("/opt/flypin"), INVENTORY)
    except OSError as error:
        print("FlyPin RPM cleanup incomplete:", error, file=sys.stderr)

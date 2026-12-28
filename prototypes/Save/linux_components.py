"""Linux runtime inventory for a checked, private package staging directory."""
import hashlib
import json
from pathlib import Path
import stat
from zipfile import ZIP_DEFLATED, ZipFile

MANIFEST = "env/runtime-manifest.json"
COMPONENT_PROGRAMS = {"env/bin/node", "env/bin/ffmpeg", "env/bin/flypin-capture-guard",
                      "env/bin/wl-copy", "env/recorder/FlyPin.Recording", "env/recorder/createdump"}
PROGRAMS = {"FlyPin.Save", "createdump", *COMPONENT_PROGRAMS}
REQUIRED = {*COMPONENT_PROGRAMS, "env/bin/libflypin-portal.so", "env/recorder/FlyPin.Recording.dll",
            "env/ocr/ocr.cjs", "env/ocr/tesseract-core-lstm.js", "env/ocr/tesseract-core-lstm.wasm",
            "env/ocr/models/chi_sim.traineddata", "env/ocr/models/eng.traineddata"}


def write_manifest(app: Path) -> list[str]:
    # Only the component subtrees accepted by FlyPin.Core.RuntimeRepair.
    # Keep the launcher, notices, desktop rules and profile outside the ZIP.
    entries = []
    names = set()
    total = 0
    for folder in ("bin", "ocr", "recorder"):
        root = app / "env" / folder
        if root.is_symlink() or not root.is_dir():
            raise ValueError(f"Missing component directory: {root}")
        for path in sorted(root.rglob("*")):
            meta = path.lstat()
            if stat.S_ISDIR(meta.st_mode):
                continue
            name = path.relative_to(app).as_posix()
            total += meta.st_size
            if (not stat.S_ISREG(meta.st_mode) or name.casefold() in names or
                    not 0 < meta.st_size <= 2**31 or total > 8 * 2**30 or
                    len(name) > 512 or len(path.relative_to(app).parts) > 32 or
                    any(ord(c) < 32 or c in '\\:"*?|<>' for c in name)):
                raise ValueError(f"Unsupported repair entry: {name}")
            if name in COMPONENT_PROGRAMS and not meta.st_mode & stat.S_IXUSR:
                raise ValueError(f"Missing executable permission: {name}")
            names.add(name.casefold())
            with path.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            entries.append(dict(path=name, bytes=meta.st_size, sha256=digest))
    if not 0 < len(entries) <= 8192:
        raise ValueError("Unexpected repair component count")
    missing = REQUIRED.difference(entry["path"] for entry in entries)
    if missing:
        raise ValueError(f"Missing Linux desktop components: {sorted(missing)}")
    data = dict(version=1, rid="linux-x64", files=entries)
    with (app / MANIFEST).open("x", encoding="utf-8", newline="\n") as out:
        json.dump(data, out, ensure_ascii=False, indent=2)
        out.write("\n")
    (app / MANIFEST).chmod(0o644)
    return [entry["path"] for entry in entries]


def write_components(app: Path, files: list[str], target: Path):
    # ZipFile.write copies the staged Unix file type and permissions. Reading
    # the same tree as the tarball guarantees a byte-identical repair manifest.
    with ZipFile(target, "x", ZIP_DEFLATED, compresslevel=3) as archive:
        for name in [MANIFEST, *files]:
            archive.write(app / name, name)

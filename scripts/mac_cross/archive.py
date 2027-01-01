"""Package internal, unsigned macOS engineering builds on a Unix filesystem."""
from pathlib import Path
import stat
import sys
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile

from PIL import Image

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "prototypes/Save"))
try:
    import build_macos as mac
    import mac_distribution as distribution
finally:
    sys.path.pop(0)


def _distribution_modes(root: Path, programs: set[str]) -> None:
    """Apply public read permissions only to the disposable product tree."""
    for path in (root, *root.rglob("*")):
        info = path.lstat()
        if stat.S_ISDIR(info.st_mode):
            mode = 0o755
        elif stat.S_ISREG(info.st_mode) and info.st_nlink == 1:
            mode = 0o755 if path.relative_to(root).as_posix() in programs else 0o644
        else:
            raise ValueError(f"Unexpected link or special file in product: {path}")
        if stat.S_IMODE(info.st_mode) != mode:
            path.chmod(mode)


def package(app: Path, stage: Path, out: Path, rid: str, version: str) -> None:
    """Finish a disposable FlyPin.app and emit only the two ZIPs and managed file hashes."""
    if app.name != "FlyPin.app" or out.is_symlink() or not out.is_dir() or any(out.iterdir()):
        raise ValueError("Expected FlyPin.app and an empty output directory")

    contents = app / "Contents"
    mac.restore_executables(contents / "MacOS", mac.APP_TOOLS)
    resources = contents / "Resources"
    resources.mkdir(exist_ok=True)
    with Image.open(mac.ROOT / "assets/flypin.png") as source:
        with (resources / "FlyPin.icns").open("xb") as icon:
            source.convert("RGBA").save(icon, format="ICNS")
    mac.write_component_manifest(app, rid)
    _distribution_modes(app, {"Contents/MacOS/" + tool for tool in mac.APP_TOOLS})

    # The standard managed layout keeps the original host and its team checks.
    # Only the archives leave this temporary directory, never a loose installation.
    with TemporaryDirectory(dir=out, prefix=".pack-") as temp:
        work = Path(temp)
        managed = work / "FlyPin-managed"
        distribution.managed_layout(stage, app, managed, rid, version)
        _distribution_modes(managed / "host", set(mac.HOST_TOOLS))
        bundle, sums = distribution.package_managed(managed, rid, version)

        # ZipFile.write preserves the Unix modes set above. inspect_zip checks
        # the names and executable bits as seen by the managed updater.
        files = sorted(path.relative_to(app).as_posix() for path in app.rglob("*") if path.is_file())
        standalone = work / f"FlyPin-{version}-{rid}.zip"
        with ZipFile(standalone, "x", ZIP_DEFLATED, compresslevel=4) as archive:
            for name in files:
                archive.write(app / name, f"FlyPin.app/{name}")
        distribution.inspect_zip(standalone, files)

        for path in (standalone, bundle):
            with ZipFile(path) as archive:
                damaged = archive.testzip()
                if damaged is not None:
                    raise ValueError(f"Corrupt ZIP entry in {path.name}: {damaged}")
        for product in (standalone, bundle, sums):
            product.rename(out / product.name)

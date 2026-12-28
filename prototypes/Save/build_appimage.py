"""Local M1 desktop prototype. Supply a verified Type 2 x86_64 runtime, no downloads."""
import argparse
import hashlib
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from check_publish import check_native, inspect
from check_linux_abi import check as check_abi
from linux_components import PROGRAMS, write_manifest
from linux_desktop import write_desktop

RUNTIME_SHA256 = "617aa77314d57c8b8e4fae9c3f0b35af7b30d5529cb69e98f64f92510ed98a46"


def build(source, runtime, target, cache=None):
    if not __debug__ or os.geteuid() == 0:
        raise RuntimeError("Use a regular Linux user with assertions enabled")
    prefix = runtime.read_bytes()
    if hashlib.sha256(prefix).hexdigest() != RUNTIME_SHA256:
        raise ValueError("Unexpected Type 2 runtime digest")
    if target.exists() or target.is_relative_to(source):
        raise ValueError("Use a new output outside the source directory")
    if (source / "env/data").exists() or any(p.is_symlink() for p in source.rglob("*")):
        raise ValueError("Expected a clean self-contained build without local data or links")
    inspect(source, "linux-x64")
    with tempfile.TemporaryDirectory(prefix="flypin-appdir-") as tmp:
        root = Path(tmp) / "AppDir"
        binary = root / "usr/bin"
        shutil.copytree(source, binary)
        check_abi(binary)
        (binary / "FlyPin.Save").chmod(0o755)
        if cache is not None or any((binary / name).exists() for name in
                                    ("env/recorder", "env/bin/ffmpeg", "env/notices/recorder")):
            if cache is None:
                raise ValueError("Pass --recording-cache to verify the recording bundle")
            subprocess.run([sys.executable, "-B", Path(__file__).with_name("package_notices.py"),
                            binary, cache, "--linux-recording", "--verify"], check=True)
            # Match the installed and portable packages even when publish
            # artifacts passed through a filesystem that lost execute bits.
            for name in PROGRAMS:
                check_native(binary / name, "linux-x64")
                (binary / name).chmod(0o755)
            encoder = binary / "env/bin/ffmpeg"
            guard = binary / "env/bin/flypin-capture-guard"
            check_guard = Path(__file__).resolve().parents[1] / "Recording/verify_guard.py"
            subprocess.run([sys.executable, "-B", check_guard, guard], check=True, timeout=20)
            for flag, required in (("-devices", ("x11grab", "v4l2")),
                                   ("-encoders", ("libx264", "aac", "libwebp_anim"))):
                report = subprocess.check_output([encoder, "-hide_banner", flag], timeout=15)
                if any(name.encode() not in report.replace(b",", b" ").split() for name in required):
                    raise ValueError(f"Missing FFmpeg support: {required}")
            write_manifest(binary)
        (root / "AppRun").symlink_to("usr/bin/FlyPin.Save")
        shutil.copyfile(Path(__file__).resolve().parents[2] / "assets/flypin.png", root / "flypin.png")
        (root / ".DirIcon").symlink_to("flypin.png")
        write_desktop(root, appimage=True)
        payload = Path(tmp) / "app.squashfs"
        subprocess.run(["mksquashfs", root, payload, "-noappend", "-all-root",
                        "-processors", "2", "-comp", "zstd", "-quiet", "-no-progress"],
                       timeout=180, check=True)
        with target.open("xb") as out, payload.open("rb") as data:
            out.write(prefix)
            shutil.copyfileobj(data, out)
        target.chmod(0o755)
        with target.open("rb") as stream:
            print("AppImage", target.stat().st_size, hashlib.file_digest(stream, "sha256").hexdigest())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "runtime", "target"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--recording-cache", type=Path, help="local NuGet cache for the recording build")
    args = parser.parse_args()
    build(args.source.resolve(strict=True), args.runtime, args.target.resolve(), args.recording_cache)

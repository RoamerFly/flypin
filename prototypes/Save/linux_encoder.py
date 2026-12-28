"""Stage a pinned Linux test encoder from a local wheel, without installing Python packages."""
import argparse
import hashlib
import os
import shutil
import subprocess
import tempfile
from pathlib import Path
from zipfile import ZipFile

WHEEL = "4749aa8d7c46c0c194373e97d0dba0b8cee66cd1c4fcea84a91ac37d46f79dc1"
FILES = {
    "env/bin/ffmpeg": "0d709a0bed1a43f24cd2c420878c63afea4580671b6949ad19ed124572f3bc3d",
    "env/licenses/imageio-ffmpeg.txt": "eca73421d0c905a92e952a553d4d58919c5a507c2c2c76e3c0cf9ba408c299e4",
    "env/licenses/FFmpeg-GPL-3.txt": "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986",
}


def verify(path, expected):
    with path.open("rb") as stream:
        if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
            raise ValueError(f"Unexpected digest for {path.name}")


def inventory(folder):
    files = []
    for name, digest in FILES.items():
        path = folder / name
        verify(path, digest)
        files.append(dict(path=name, bytes=path.stat().st_size, sha256=digest))
    return dict(package="FFmpeg", version="9.0.2", files=files,
                license="env/licenses/FFmpeg-GPL-3.txt", wheel_sha256=WHEEL,
                source="https://pypi.org/project/imageio-ffmpeg/0.8.2/#files")


PORTAL = "env/bin/libflypin-portal.so"
NOTICE = "env/licenses/PipeWire-headers.txt"
PIPEWIRE = "libpipewire-0.3.so.0"
HEADER_FILES = ("pipewire-0.3/pipewire/pipewire.h", "spa-0.2/spa/param/video/format-utils.h")
# Debian 12 amd64 0.3.65-3+deb12u1, extracted as build inputs, never installed.
HEADER_DEBS = {
    "libpipewire-0.3-dev.deb": "5dd9a75ea9d09791b38672b338a57a1b216727c94dcbb78b15a12ab411e99ff5",
    "libspa-0.2-dev.deb": "22350821fe3abe1748240b5f45b5797cbcff6a6a9e4ff0dc4d3ac4d866c34894",
}


def pipewire_headers(selected, assets, work):
    def complete(path):
        return all((path / name).is_file() for name in HEADER_FILES)

    if selected is not None:
        if not complete(selected):
            raise ValueError(f"Incomplete PipeWire/SPA headers at --pipewire-include {selected}")
        return selected
    system = Path("/usr/include")
    if complete(system):
        return system
    if all((assets / name).is_file() for name in HEADER_DEBS):
        root = work / "pipewire-dev"
        for name, expected in HEADER_DEBS.items():
            archive = work / name
            shutil.copyfile(assets / name, archive)
            verify(archive, expected)
            print("PipeWire development package", assets / name, "SHA256", expected, flush=True)
            subprocess.run(["dpkg-deb", "--extract", archive, root], check=True, timeout=30)
        if complete(root / "usr/include"):
            return root / "usr/include"
    raise ValueError("Provide --pipewire-include with pipewire-0.3 and spa-0.2, or both pinned "
                     + " and ".join(HEADER_DEBS) + f" in {assets}")


def pipewire_library(selected=None):
    candidates = [selected.absolute()] if selected is not None else [
        Path(directory) / PIPEWIRE for directory in (
            "/usr/lib/x86_64-linux-gnu", "/usr/lib64", "/usr/lib", "/lib/x86_64-linux-gnu", "/lib64")
    ]
    for path in candidates:
        if not path.is_file():
            continue
        with path.open("rb") as stream:
            header = stream.read(20)
        if header[:6] != b"\x7fELF\x02\x01" or header[16:20] != b"\x03\x00\x3e\x00":
            continue
        # Without a SONAME the linker can embed an absolute build-machine
        # path into the loader dependency of env/bin/libflypin-portal.so.
        dynamic = subprocess.check_output(["readelf", "-dW", path], text=True, timeout=15,
                                          env=dict(os.environ, LC_ALL="C"))
        if any("(SONAME)" in line and f"[{PIPEWIRE}]" in line for line in dynamic.splitlines()):
            return path
    raise ValueError(f"Provide an x86_64 shared library with SONAME {PIPEWIRE} using --pipewire-library")


def stage(folder, wheel, license_file, zig=None, includes=None, library=None):
    verify(wheel, WHEEL)
    if not (folder / "env/recorder/FlyPin.Recording").is_file():
        raise ValueError("Publish linux-x64 recording backend first")
    guard = "env/bin/flypin-capture-guard"
    if any((folder / name).exists() for name in (*FILES, guard, PORTAL, NOTICE)):
        raise ValueError("Use a fresh publish directory")
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        includes = pipewire_headers(includes, wheel.parent, root)
        (root / "env/bin").mkdir(parents=True)
        (root / "env/licenses").mkdir()
        with ZipFile(wheel) as archive:
            for name, member in (
                ("env/bin/ffmpeg", "imageio_ffmpeg/binaries/ffmpeg-linux-x86_64-v9.0.2"),
                ("env/licenses/imageio-ffmpeg.txt", "imageio_ffmpeg-0.8.2.dist-info/licenses/LICENSE"),
            ):
                with archive.open(member) as source, (root / name).open("xb") as dest:
                    shutil.copyfileobj(source, dest)
        shutil.copyfile(license_file, root / "env/licenses/FFmpeg-GPL-3.txt")
        inventory(root)
        source_c = Path(__file__).resolve().parents[1] / "Recording/capture_guard.c"
        compiler = [zig, "cc", "-target", "x86_64-linux-gnu.2.28"] if zig else ["cc"]
        env = os.environ.copy()
        if zig:
            env.setdefault("ZIG_GLOBAL_CACHE_DIR", str(root / "zig-cache"))
            env.setdefault("ZIG_LOCAL_CACHE_DIR", str(root / "zig-local"))
        subprocess.run([*compiler, "-s", "-std=c11", "-O2", "-Wall", "-Wextra", "-Werror",
                        "-fPIE", "-pie", "-Wl,-z,relro,-z,now", "-o", root / guard, source_c],
                       check=True, timeout=120, env=env)
        native = Path(__file__).with_name("portal_video.c")
        library = pipewire_library(library)
        subprocess.run([*compiler, "-s", "-std=gnu11", "-O2", "-Wall", "-Wextra", "-Werror",
                        "-isystem", includes/"pipewire-0.3", "-isystem", includes/"spa-0.2",
                        "-pthread", "-fPIC", "-shared", "-Wl,-z,defs,-z,relro,-z,now",
                        "-o", root / PORTAL, native, library],
                       check=True, timeout=120, env=env)
        shutil.copyfile(native.with_name("PipeWire-headers.txt"), root / NOTICE)
        for name in (*FILES, guard, PORTAL, NOTICE):
            target = folder / name
            target.parent.mkdir(parents=True, exist_ok=True)
            with (root / name).open("rb") as source, target.open("xb") as dest:
                shutil.copyfileobj(source, dest)
        (folder / guard).chmod(0o755)
        (folder / "env/bin/ffmpeg").chmod(0o755)
        print("PASS staged Linux FFmpeg", inventory(folder)["version"])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("wheel", type=Path)
    parser.add_argument("--gpl", type=Path, default=Path("/usr/share/common-licenses/GPL-3"))
    parser.add_argument("--zig", type=Path, help="Use Zig cc targeting glibc 2.28 on newer hosts")
    parser.add_argument("--pipewire-include", type=Path,
                        help="Override /usr/include or the pinned PipeWire and SPA .deb files next to the wheel")
    parser.add_argument("--pipewire-library", type=Path,
                        help="Select a local x86_64 libpipewire-0.3.so.0 instead of probing system directories")
    args = parser.parse_args()
    stage(args.folder, args.wheel, args.gpl, args.zig, args.pipewire_include, args.pipewire_library)

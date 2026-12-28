"""Compile the standalone GNOME Wayland selection owner from a pinned local source.

Use: python3 stage_clipboard.py NEW_FOLDER ASSETS [--zig /path/to/zig]
ASSETS contains the original source archive. The Linux builder supplies
wayland-scanner and libwayland-dev. The XML tree may be provided offline
in ASSETS/wayland-protocols, through --wayland-protocols or via
FLYPIN_WAYLAND_PROTOCOLS. No downloads.
"""
import argparse
import hashlib
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import tarfile
import tempfile

SOURCE = "wl-clipboard_2.2.1.orig.tar.gz"
URL = "https://deb.debian.org/debian/pool/main/w/wl-clipboard/" + SOURCE
SHA256 = "6eb8081207fb5581d1d82c4bcd9587205a31a3d47bea3ebeb7f41aa1143783eb"
BINARY = "env/bin/wl-copy"
NOTICES = "env/licenses/wl-clipboard"
FILES = (BINARY, *(f"{NOTICES}/{name}" for name in (SOURCE, "COPYING", "stage_clipboard.py")))
XDG_SHELL = "stable/xdg-shell/xdg-shell.xml"


def read_source(path: Path) -> bytes:
    if path.is_symlink() or path.stat().st_size != 49421:
        raise ValueError(f"Expected original source {URL}")
    body = path.read_bytes()
    if hashlib.sha256(body).hexdigest() != SHA256:
        raise ValueError(f"Unexpected source digest for {SOURCE}")
    return body


def inventory(folder: Path):
    original = read_source(folder / NOTICES / SOURCE)
    with tarfile.open(fileobj=io.BytesIO(original), mode="r:gz") as src:
        license_text = src.extractfile("wl-clipboard-2.2.1/COPYING").read()
    if ((folder / NOTICES / "COPYING").read_bytes() != license_text or
            (folder / NOTICES / "stage_clipboard.py").read_bytes() != Path(__file__).read_bytes()):
        raise ValueError("Wrong wl-clipboard license or build recipe")
    data = (folder / BINARY).read_bytes()
    if (data[:6] != b"\x7fELF\x02\x01" or data[16:20] != b"\x03\x00\x3e\x00" or
            b"libwayland-client.so.0\x00" not in data or b"wl_display_connect\x00" not in data):
        raise ValueError("Expected the x86-64 Wayland clipboard helper")
    entries = []
    for name in FILES:
        item = folder / name
        if item.is_symlink() or not item.is_file():
            raise ValueError(f"Invalid clipboard payload: {name}")
        entries.append(dict(path=name, bytes=item.stat().st_size,
                            sha256=hashlib.sha256(item.read_bytes()).hexdigest()))
    return dict(package="wl-clipboard", version="2.2.1", source=URL, source_sha256=SHA256,
                license=NOTICES + "/COPYING", files=entries)


def pkg(package, variable):
    if not shutil.which("pkg-config"):
        return None
    result = sp.run(["pkg-config", "--variable=" + variable, package], text=True,
                    stdout=sp.PIPE, stderr=sp.DEVNULL, timeout=10)
    return Path(result.stdout.strip()) if result.returncode == 0 and result.stdout.strip() else None


def build_inputs(assets: Path, protocols=None):
    if not shutil.which("wayland-scanner"):
        raise ValueError("Missing wayland-scanner on PATH (Wayland build tools)")
    include = pkg("wayland-client", "includedir") or Path("/usr/include")
    for name in ("wayland-client.h", "wayland-client-core.h", "wayland-client-protocol.h",
                 "wayland-util.h", "wayland-version.h"):
        if not (include / name).is_file():
            raise ValueError(f"Missing Wayland client development header {include / name}")
    paths = [pkg("wayland-client", "libdir"), Path("/usr/lib/x86_64-linux-gnu"),
             Path("/usr/lib64"), Path("/usr/lib")]
    library = next((path / "libwayland-client.so.0" for path in paths
                    if path and (path / "libwayland-client.so.0").is_file()), None)
    if not library:
        raise ValueError("Missing libwayland-client.so.0 for the Linux Wayland clipboard helper")
    if protocols is None and os.environ.get("FLYPIN_WAYLAND_PROTOCOLS"):
        protocols = Path(os.environ["FLYPIN_WAYLAND_PROTOCOLS"])
    if protocols is None:
        local = assets / "wayland-protocols"
        if local.exists():
            protocols = local
        else:
            protocols = pkg("wayland-protocols", "pkgdatadir") or Path("/usr/share/wayland-protocols")
    if not (protocols / XDG_SHELL).is_file():
        raise ValueError(f"Missing {protocols / XDG_SHELL}. Provide --wayland-protocols or "
                         f"place the Wayland protocol XML tree under {assets / 'wayland-protocols'}")
    return include, library, protocols.absolute()


def compile_helper(root: Path, source: Path, zig, inputs):
    # Follow upstream src/{,protocol/}meson.build for the wl-copy target only.
    # Keep the client headers separate from host libc headers for Zig builds.
    headers = root / "include"
    headers.mkdir()
    include, library, protocols = inputs
    for header in include.glob("wayland-*.h"):
        shutil.copyfile(header, headers / header.name)
    generated = {
        "xdg-shell": protocols / XDG_SHELL,
        "gtk-shell": source / "protocol/gtk-shell.xml",
        "wlr-data-control": source / "protocol/wlr-data-control-unstable-v1.xml",
        "gtk-primary-selection": source / "protocol/gtk-primary-selection.xml",
    }
    for key, xml in (("wp-primary-selection", "unstable/primary-selection/primary-selection-unstable-v1.xml"),
                     ("xdg-activation", "staging/xdg-activation/xdg-activation-v1.xml")):
        if (protocols / xml).is_file():
            generated[key] = protocols / xml
    config = ['#define PROJECT_VERSION "2.2.1"', '#define HAVE_MEMFD 1']
    for key, xml in generated.items():
        if xml.is_relative_to(protocols):
            print("Wayland protocol", xml, "SHA256", hashlib.sha256(xml.read_bytes()).hexdigest(), flush=True)
        config.append("#define HAVE_" + key.upper().replace("-", "_") + " 1")
        for mode, suffix in (("client-header", ".h"), ("private-code", ".c")):
            sp.run(["wayland-scanner", mode, xml, headers / (key + suffix)], check=True, timeout=15)
    (headers / "config.h").write_text("\n".join(config) + "\n", encoding="ascii")
    env = os.environ.copy()
    cc = ["cc"]
    if zig:
        cc = [zig, "cc", "-target", "x86_64-linux-gnu.2.28"]
        env.setdefault("ZIG_GLOBAL_CACHE_DIR", str(root / "zig-cache"))
        env.setdefault("ZIG_LOCAL_CACHE_DIR", str(root / "zig-local"))
    target = root / "wl-copy"
    sp.run([*cc, "-s", "-std=gnu99", "-O2", "-fPIE", "-pie", "-Wl,-z,relro,-z,now",
            "-I", source, "-I", headers, source / "wl-copy.c",
            *sorted(source.glob("types/*.c")), *sorted(source.glob("util/*.c")),
            *sorted(headers.glob("*.c")), library, "-o", target],
           check=True, timeout=120, env=env)
    return target


def stage(folder: Path, assets: Path, zig=None, protocols=None):
    if any(os.path.lexists(folder / name) for name in FILES):
        raise ValueError("Use a fresh clipboard staging directory")
    body = read_source(assets / SOURCE)
    inputs = build_inputs(assets, protocols)
    with tempfile.TemporaryDirectory(prefix="flypin-clipboard-") as stage_dir:
        root = Path(stage_dir)
        # Extract only regular build inputs from the digest-checked archive.
        with tarfile.open(fileobj=io.BytesIO(body), mode="r:gz") as archive:
            for item in archive:
                if item.isfile() and item.name.startswith("wl-clipboard-2.2.1/") and ".." not in Path(item.name).parts:
                    path = root / item.name
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_bytes(archive.extractfile(item).read())
        source = root / "wl-clipboard-2.2.1"
        tool = compile_helper(root, source / "src", zig, inputs)
        bundle = root / "bundle"
        (bundle / BINARY).parent.mkdir(parents=True)
        (bundle / NOTICES).mkdir(parents=True)
        shutil.copyfile(tool, bundle / BINARY)
        (bundle / NOTICES / SOURCE).write_bytes(body)
        shutil.copyfile(source / "COPYING", bundle / NOTICES / "COPYING")
        shutil.copyfile(__file__, bundle / NOTICES / "stage_clipboard.py")
        inventory(bundle)
        for name in FILES:
            dest = folder / name
            dest.parent.mkdir(parents=True, exist_ok=True)
            with dest.open("xb") as output:
                output.write((bundle / name).read_bytes())
            dest.chmod(0o755 if name == BINARY else 0o644)
    print("Staged wl-clipboard 2.2.1 for Linux x64")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("assets", type=Path)
    parser.add_argument("--zig", type=Path)
    parser.add_argument("--wayland-protocols", type=Path, help="Local directory containing " + XDG_SHELL)
    args = parser.parse_args()
    stage(args.folder, args.assets, args.zig, args.wayland_protocols)

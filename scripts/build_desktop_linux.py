"""Build the six local Linux x64 desktop packages from a single checkout, offline.

Run as a regular Linux x64 user with Python 3.11+, .NET 10, readelf, tar, dpkg-deb,
rpmbuild, mksquashfs, PipeWire 0.3 (runtime and development headers), SPA headers,
wayland-scanner, Wayland client development files, wayland-protocols and a compiler
targeting glibc 2.28. On newer systems pass --zig /path/to/zig or a pinned
Linux x64 ziglang 0.14.1 wheel with --zig /path/to/guard-zig.whl.

--cache is a populated NuGet global packages directory including .nupkg archives
and their original metadata. The default layout of --assets is:

    node-v22.22.2-linux-x64.tar.xz
    imageio_ffmpeg-0.8.2-py3-none-manylinux_2_28_x86_64.whl
    wl-clipboard_2.2.1.orig.tar.gz
    type2-runtime-x86_64
    GPL-3
    ocr/LICENSE
    ocr/tesseract-core-lstm.js
    ocr/tesseract-core-lstm.wasm
    ocr/models/chi_sim.traineddata
    ocr/models/eng.traineddata

When the system lacks PipeWire/SPA headers, put the pinned Debian 12 amd64
libpipewire-0.3-dev.deb and libspa-0.2-dev.deb in --assets, or point
--pipewire-include at an extracted usr/include. For offline Wayland XML use
--assets/wayland-protocols/stable/xdg-shell/xdg-shell.xml, --wayland-protocols
or FLYPIN_WAYLAND_PROTOCOLS. Only temporary build files are extracted.

Example from the repository root:
    python3 scripts/build_desktop_linux.py --version 0.0.9 --output /work/candidate \
        --cache /work/nuget --assets /work/input --zig /opt/zig/zig
"""

import argparse
import hashlib
import os
from pathlib import Path
import platform
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
from zipfile import ZipFile


ROOT = Path(__file__).resolve().parents[1]
NODE = "node-v22.22.2-linux-x64.tar.xz"
WHEEL = "imageio_ffmpeg-0.8.2-py3-none-manylinux_2_28_x86_64.whl"
ZIG_WHEEL_SHA256 = "6eb9d4d759b292c83810dbee2e9e8e3fbfbf01d864e6e9811bae711fd74e1c2f"


def arguments():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--version", required=True, help="Three-part numeric candidate version")
    parser.add_argument("--rid", choices=["linux-x64"], default="linux-x64")
    parser.add_argument("--output", type=Path, required=True, help="New directory for packages and SHA256SUMS.txt")
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--assets", type=Path, required=True)
    parser.add_argument("--dotnet", default="dotnet", help="Path or command name of the local SDK")
    parser.add_argument("--node-archives", type=Path, help="Directory containing the Node archive")
    parser.add_argument("--ocr", type=Path, help="Directory containing the OCR engine, license and models")
    parser.add_argument("--wheel", type=Path, help="Pinned imageio-ffmpeg wheel")
    parser.add_argument("--runtime", type=Path, help="Pinned Type 2 AppImage runtime")
    parser.add_argument("--gpl", type=Path, help="FFmpeg GPL-3 text")
    parser.add_argument("--zig", type=Path, help="Zig binary or pinned ziglang 0.14.1 Linux x64 wheel")
    parser.add_argument("--pipewire-include", type=Path,
                        help="Directory containing pipewire-0.3 and spa-0.2 instead of system or offline headers")
    parser.add_argument("--wayland-protocols", type=Path, help="Directory containing stable/xdg-shell/xdg-shell.xml")
    parser.add_argument("--pipewire-library", type=Path,
                        help="Local x86_64 libpipewire-0.3.so.0 to link, e.g. from an offline sysroot")
    parser.add_argument("--dry-run", action="store_true", help="Print the offline plan without accessing inputs or building")
    args = parser.parse_args()
    if (not re.fullmatch(r"[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}", args.version) or
            any(int(part) >= 65535 or str(int(part)) != part for part in args.version.split("."))):
        parser.error("Use three numeric version components from 0 to 65534 without leading zeros")
    if not args.dry_run:
        # The repository's existing offline cache separates OCR and Node assets.
        if not args.node_archives and not (args.assets / NODE).exists() and (args.assets / "ocr-lab" / NODE).is_file():
            args.node_archives = args.assets / "ocr-lab"
        if not args.ocr and not (args.assets / "ocr").exists() and (ROOT / "env/ocr").is_dir():
            args.ocr = ROOT / "env/ocr"
        if not args.gpl and not (args.assets / "GPL-3").exists() and Path("/usr/share/common-licenses/GPL-3").is_file():
            args.gpl = Path("/usr/share/common-licenses/GPL-3")
    args.node_archives = args.node_archives or args.assets
    args.ocr = args.ocr or args.assets / "ocr"
    args.wheel = args.wheel or args.assets / WHEEL
    args.runtime = args.runtime or args.assets / "type2-runtime-x86_64"
    args.gpl = args.gpl or args.assets / "GPL-3"
    for key, value in vars(args).items():
        if isinstance(value, Path):
            setattr(args, key, value.absolute())
    if os.path.dirname(args.dotnet):
        args.dotnet = os.path.abspath(args.dotnet)
    return args


def preflight(args):
    if not sys.platform.startswith("linux") or platform.machine() != "x86_64" or os.geteuid() == 0:
        raise ValueError("Use a non-root Linux x64 account for local builds")
    if sys.version_info < (3, 11) or not __debug__:
        raise ValueError("Use Python 3.11 or newer with assertions enabled")
    if os.path.lexists(args.output):
        raise ValueError(f"Output must not exist: {args.output}")
    tools = [args.dotnet, "readelf", "rpmbuild", "dpkg-deb", "tar", "mksquashfs", "wayland-scanner"]
    if not args.zig or args.zig.suffix != ".whl":
        tools.append(str(args.zig or "cc"))
    missing = [tool for tool in tools if not shutil.which(tool)]
    if missing:
        raise ValueError("Missing build tools: " + ", ".join(missing))
    if not args.cache.is_dir():
        raise ValueError(f"Missing local NuGet cache: {args.cache}")
    inputs = [args.node_archives / NODE, args.wheel, args.runtime, args.gpl,
              args.assets / "wl-clipboard_2.2.1.orig.tar.gz"]
    if args.zig and args.zig.suffix == ".whl":
        inputs.append(args.zig)
    if args.pipewire_library:
        inputs.append(args.pipewire_library)
    inputs.extend(args.ocr / name for name in ("LICENSE", "tesseract-core-lstm.js", "tesseract-core-lstm.wasm",
                                             "models/chi_sim.traineddata", "models/eng.traineddata"))
    missing = [str(path) for path in inputs if not path.is_file()]
    if missing:
        raise ValueError("Missing local inputs:\n" + "\n".join(missing))


def native_inputs(args, work):
    if args.dry_run:
        args.pipewire_include = args.pipewire_include or Path("<system-or-offline-headers>")
    else:
        sys.path.insert(0, str(ROOT / "prototypes/Save"))
        try:
            import linux_encoder
            import stage_clipboard
        finally:
            sys.path.pop(0)
        stage_clipboard.read_source(args.assets / stage_clipboard.SOURCE)
        include, library, args.wayland_protocols = stage_clipboard.build_inputs(args.assets, args.wayland_protocols)
        print("Wayland inputs", include, library, args.wayland_protocols, flush=True)
        args.pipewire_library = linux_encoder.pipewire_library(args.pipewire_library)
        args.pipewire_include = linux_encoder.pipewire_headers(args.pipewire_include, args.assets, work)
        print("PipeWire inputs", args.pipewire_include, args.pipewire_library, flush=True)
    if args.zig and args.zig.suffix == ".whl":
        print("Extract Zig 0.14.1", args.zig, "required SHA256", ZIG_WHEEL_SHA256, flush=True)
        compiler = work / "ziglang/zig"
        if not args.dry_run:
            with args.zig.open("rb") as stream:
                if hashlib.file_digest(stream, "sha256").hexdigest() != ZIG_WHEEL_SHA256:
                    raise ValueError(f"Unexpected digest for Zig wheel {args.zig}")
                stream.seek(0)
                with ZipFile(stream) as archive:
                    for name in archive.namelist():
                        if name == "ziglang/zig" or name.startswith("ziglang/lib/"):
                            archive.extract(name, work)
            compiler.chmod(0o755)
        args.zig = compiler


def build(args, work):
    env = dict(os.environ, NUGET_PACKAGES=str(args.cache), NUGET_CERT_REVOCATION_MODE="offline",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="1",
               DOTNET_CLI_HOME=str(work / "dotnet-home"), DOTNET_NOLOGO="1")
    config = work / "NuGet.Config"
    if not args.dry_run:
        # Keep machine and user feeds out of restore. The only source is the local cache.
        config.write_text("<configuration><packageSources><clear /></packageSources>"
                          "<fallbackPackageFolders><clear /></fallbackPackageFolders></configuration>\n",
                          encoding="utf-8")

    def run(*command):
        print("+", shlex.join(map(str, command)), flush=True)
        if not args.dry_run:
            subprocess.run(command, cwd=ROOT, env=env, check=True)

    def script(name, *params):
        run(sys.executable, "-Bu", ROOT / "prototypes" / name, *params)

    version, rid = args.version, args.rid
    app, host, packages = work / "desktop", work / "host", work / "packages"
    for project, target in (("Save", app), ("Recording", app / "env/recorder"), ("Host", host)):
        run(args.dotnet, "publish", f"prototypes/{project}/FlyPin.{project}.csproj",
            "-c", "Release", "-r", rid, "--self-contained", "true", "--source", args.cache,
            f"-p:RestoreConfigFile={config}", "-p:NuGetAudit=false", "-p:UsedAvaloniaProducts=",
            f"-p:Version={version}", "-p:DebugType=None", "-p:DebugSymbols=false",
            "--artifacts-path", work / "build", "-o", target)

    script("Save/stage_ocr.py", app, rid, args.node_archives, "--assets", args.ocr)
    compiler = ["--zig", args.zig] if args.zig else []
    library = ["--pipewire-library", args.pipewire_library] if args.pipewire_library else []
    script("Save/linux_encoder.py", app, args.wheel, "--gpl", args.gpl,
           "--pipewire-include", args.pipewire_include, *library, *compiler)
    protocols = ["--wayland-protocols", args.wayland_protocols] if args.wayland_protocols else []
    script("Save/stage_clipboard.py", app, args.assets, *compiler, *protocols)
    script("Save/package_notices.py", app, args.cache, "--linux-recording")

    base = f"FlyPin-{version}-{rid}"
    portable, image = packages / f"{base}.tar.gz", packages / f"{base}.AppImage"
    script("Save/build_linux.py", app, args.cache, packages, "--version", version,
           "--formats", "tar", "deb", "rpm", "--repair-zip")
    script("Save/build_appimage.py", app, args.runtime, image, "--recording-cache", args.cache)
    script("Host/build_managed.py", portable, host, args.cache, packages)

    files = sorted([portable, image, packages / f"{base}-components.zip",
                    packages / f"flypin_{version}-1_amd64.deb", packages / f"flypin-{version}-1.x86_64.rpm",
                    packages / f"FlyPin-Desktop-{version}-{rid}-managed.tar.gz"])
    print(f"Output {args.output}")
    for path in files:
        print(" ", path.name)
    print("  SHA256SUMS.txt")
    if args.dry_run:
        return
    if sorted(packages.iterdir()) != files:
        raise ValueError("Unexpected set of local Linux packages")
    with (packages / "SHA256SUMS.txt").open("x", encoding="ascii", newline="\n") as sums:
        for path in files:
            if path.is_symlink() or not path.is_file() or not path.stat().st_size:
                raise ValueError(f"Invalid output: {path.name}")
            with path.open("rb") as stream:
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            sums.write(f"{digest}  {path.name}\n")
    if os.path.lexists(args.output):
        raise ValueError(f"Output already exists: {args.output}")
    packages.rename(args.output)


def main():
    args = arguments()
    if args.dry_run:
        print(f"Offline {args.rid} build plan in {ROOT} (no commands executed)")
        native_inputs(args, Path("<temporary-tools>"))
        build(args, args.output.parent / "<temporary-build>")
        return
    preflight(args)
    with tempfile.TemporaryDirectory(prefix="flypin-native-") as tools:
        native_inputs(args, Path(tools))
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".flypin-linux-", dir=args.output.parent) as work:
            build(args, Path(work))


if __name__ == "__main__":
    main()

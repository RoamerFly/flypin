"""Build local Linux x64 test packages from the same checked desktop payload."""
import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile

from check_linux_abi import check as check_abi
from check_publish import inspect, check_native
from linux_components import PROGRAMS, write_components, write_manifest
from linux_desktop import write_desktop

HERE = Path(__file__).resolve().parent
DEB = """Package: flypin
Version: {version}-1
Architecture: amd64
Maintainer: FlyPin <RoamerFly@users.noreply.github.com>
Installed-Size: {size}
Depends: libc6 (>= 2.28), libgcc-s1, libstdc++6, zlib1g, libicu74 | libicu76 | libicu72 | libicu70 | libicu78,
 libssl3t64 | libssl3, libfontconfig1, libx11-6, libxext6, libxrender1, libxrandr2, libxfixes3,
 libxcomposite1, libxmu6, libxcb1, libxi6, libxcursor1, libsm6, libice6, libwayland-client0, libxkbcommon0
Recommends: pulseaudio-utils, xdg-desktop-portal, libpipewire-0.3-0t64 | libpipewire-0.3-0,
 gstreamer1.0-pipewire, gstreamer1.0-plugins-base, libgstreamer-plugins-base1.0-0,
 libatspi2.0-0t64 | libatspi2.0-0, cups-client, espeak-ng | espeak, desktop-file-utils, xdg-utils, fonts-noto-cjk
Description: FlyPin screenshot editor (local test build)
 Capture, annotate, pin, recognize and record desktop content.
"""
SPEC = """%global __os_install_post %{{nil}}
%global debug_package %{{nil}}
%global _build_id_links none
%global _binary_payload w3.zstdio
Name: flypin
Version: {version}
Release: 1
Summary: FlyPin screenshot editor (local test build)
License: LicenseRef-FlyPin-local
AutoReqProv: no
Requires: glibc >= 2.28, libgcc, libstdc++, libicu, openssl-libs, fontconfig, libX11, libXext, libXrender, libXrandr, libXfixes, libxkbcommon, libwayland-client.so.0()(64bit), libz.so.1()(64bit)
Requires: libXcomposite.so.1()(64bit), libXmu.so.6()(64bit), libxcb, libXi, libXcursor, libSM, libICE
Requires(post): /usr/bin/python3
Recommends: pulseaudio-utils, xdg-desktop-portal
Recommends: libpipewire-0.3.so.0()(64bit), pipewire-gstreamer, gstreamer1-plugins-base, libgstapp-1.0.so.0()(64bit)
Recommends: libatspi.so.0()(64bit), /usr/bin/lp, espeak-ng, desktop-file-utils, xdg-utils
%description
Capture, annotate, pin, recognize and record desktop content.

%install
mkdir -p "%{{buildroot}}"
cp -a "%{{_topdir}}/payload/." "%{{buildroot}}/"
%post
/usr/bin/python3 -I -S - <<'FLYPIN_RPM_RECOVERY'
{recovery}
FLYPIN_RPM_RECOVERY

%files
%defattr(-,root,root,-)
/opt/flypin
/usr/bin/flypin
/usr/share/applications/flypin.desktop
/usr/share/mime/packages/flypin.xml
/usr/share/pixmaps/flypin.png
"""


def stage(source, binary, cache):
    if (source/"env/data").exists() or any(p.is_symlink() for p in source.rglob("*")):
        raise ValueError("Use a fresh publish directory without user data or links")
    shutil.copytree(source, binary)
    for p in binary.rglob("*"):
        p.chmod(0o755 if p.is_dir() or p.relative_to(binary).as_posix() in PROGRAMS else 0o644)
    binary.chmod(0o755)
    inspect(binary, "linux-x64")
    check_abi(binary)
    for name in PROGRAMS:
        check_native(binary/name, "linux-x64")
    sp.run([sys.executable, "-B", HERE/"package_notices.py", binary, cache,
            "--linux-recording", "--verify"], check=True)
    sp.run([sys.executable, "-B", HERE.parent/"Recording/verify_guard.py",
            binary/"env/bin/flypin-capture-guard"], check=True, timeout=20)
    for tool, flag in (("node", "--version"), ("ffmpeg", "-version")):
        print(sp.check_output([binary/"env/bin"/tool, flag], timeout=15).splitlines()[0])


def build(source, cache, output, version, formats, repair_zip=False):
    if not __debug__ or not sys.platform.startswith("linux") or os.geteuid() == 0:
        raise ValueError("Build as a non-root Linux user with assertions enabled")
    if not re.fullmatch(r"[0-9]+[.][0-9]+[.][0-9]+", version):
        raise ValueError("Supply a numeric test version")
    if repair_zip and "tar" not in formats:
        raise ValueError("--repair-zip requires --formats tar")
    if output.is_relative_to(source) or output.exists():
        raise ValueError("Use a new output directory outside the application")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="flypin-pkg-") as tmp:
        work = Path(tmp)
        payload = work/"payload"
        app = payload/"opt/flypin"
        stage(source, app, cache)
        # The clean source and third-party attribution checks stay unchanged.
        # All four Linux formats include the same inventory for offline scans.
        components = write_manifest(app)
        for path in ("usr/bin", "usr/share/pixmaps"):
            (payload/path).mkdir(parents=True)
        (payload/"usr/bin/flypin").symlink_to("/opt/flypin/FlyPin.Save")
        write_desktop(payload)
        shutil.copyfile(HERE.parents[1]/"assets/flypin.png", payload/"usr/share/pixmaps/flypin.png")
        dest = work/"packages"
        dest.mkdir()
        if "rpm" in formats:
            spec = work/"flypin.spec"
            names = sorted(p.relative_to(app).as_posix() for p in app.rglob("*") if p.is_file())
            recovery = f"INVENTORY = {ascii(names)}\n" + (HERE/"rpm_recover.py").read_text()
            spec.write_text(SPEC.format(version=version, recovery=recovery.replace("%", "%%")))
            sp.run(["rpmbuild", "--quiet", "--define", f"_topdir {work}", "--target", "x86_64",
                    "-bb", spec], check=True)
            rpm, = (work/"RPMS").glob("x86_64/*.rpm")
            shutil.move(rpm, dest/rpm.name)
        if "deb" in formats:
            size = sum((p.stat().st_size + 1023)//1024 for p in app.rglob("*") if p.is_file())
            (payload/"DEBIAN").mkdir()
            (payload/"DEBIAN/control").write_text(DEB.format(version=version, size=size))
            sp.run(["dpkg-deb", "--root-owner-group", "-Zgzip", "-z2", "--build", payload,
                    dest/f"flypin_{version}-1_amd64.deb"], check=True)
        if "tar" in formats:
            sp.run(["tar", "--owner=0", "--group=0", "--sort=name", "-czf",
                    dest/f"FlyPin-{version}-linux-x64.tar.gz", "-C", app.parent, app.name], check=True)
            if repair_zip:
                write_components(app, components, dest/f"FlyPin-{version}-linux-x64-components.zip")
        for package in sorted(dest.iterdir()):
            with package.open("rb") as stream:
                print(package.name, package.stat().st_size, hashlib.file_digest(stream, "sha256").hexdigest())
        shutil.copytree(dest, output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source", "cache", "output"):
        parser.add_argument(name, type=Path)
    parser.add_argument("--version", required=True)
    parser.add_argument("--formats", nargs="+", choices=["rpm", "deb", "tar"], default=["rpm", "deb", "tar"])
    parser.add_argument("--repair-zip", action="store_true",
                        help="also create the matching component-only offline ZIP for the portable tarball")
    args = parser.parse_args()
    os.umask(0o022)
    build(args.source.resolve(strict=True), args.cache.resolve(strict=True),
          args.output.resolve(), args.version, args.formats, args.repair_zip)

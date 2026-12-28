"""Transfer a checked offline kit, then assemble and round-trip local ZIP/DMG on its target Mac."""
import argparse
import json
import os
import platform
import plistlib
from pathlib import Path
import shutil
import stat
import subprocess as sp
import sys
import tempfile
import unicodedata
from zipfile import ZipFile, ZIP_DEFLATED

import build_macos as mac
import mac_signing as signing
import mac_notary
from package_notices import require
from stage_ocr import digest

SCRIPTS = ("mac_distribution", "mac_signing", "mac_notary", "check_publish", "linux_encoder", "package_notices", "stage_ocr")


def identity(contents, rid):
    info = plistlib.loads((contents / "Info.plist").read_bytes())
    version = info["CFBundleShortVersionString"]
    require(info == mac.metadata(version), "Unexpected bundle metadata or privacy declarations")
    binary = contents / "MacOS"
    for name in ("FlyPin.Save", "env/recorder/FlyPin.Recording"):
        deps = json.loads((binary / (name + ".deps.json")).read_bytes())
        target = deps["runtimeTarget"]["name"]
        require(target.endswith("/" + rid) and Path(name).name + "/" + version in deps["targets"][target],
                "Bundle and runtime version or architecture mismatch")
    for folder in ("data", "temp"):
        require(not os.path.lexists(binary / "env" / folder), "Unexpected local data or recordings")
    return version


def preflight(stage, sha):
    require(not stage.is_symlink() and not (stage / "Contents").is_symlink(), "Stage link")
    rid = mac.validate(stage, sha)
    version = identity(stage / "Contents", rid)
    print("PASS offline inputs", rid, version, flush=True)
    return rid, version


def kit(stage, sha, out):
    rid, version = preflight(stage, sha)
    target = out / ("FlyPin-build-inputs-" + version + "-" + rid + ".zip")
    require(not os.path.lexists(target), "Kit already exists")
    scripts = set(mac.native_inputs())
    scripts.update("prototypes/Save/" + name + ".py" for name in SCRIPTS)
    manifest = json.loads((stage / "stage.json").read_bytes())
    files = manifest["files"]
    managed = ("材料包含同架构更新宿主。组装后 FlyPin-managed 目录内有 FlyPin.app、host 和 incoming。\n"
               "转移受管版时使用单独的 -managed.zip，完整解压到可写目录。普通 ZIP 用于独立应用及更新。\n"
               "通过签名与公证后，从受管目录运行 ./host/FlyPin.Host --launch。未配置可信团队的宿主不能启动。\n"
               if "host" in manifest else "")
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        archive = Path(tmp) / target.name
        with ZipFile(archive, "x", ZIP_DEFLATED, compresslevel=2) as z:
            for name in sorted(scripts):
                z.write(mac.ROOT / name, name)
            z.write(stage / "stage.json", "stage/stage.json")
            z.writestr("stage/Contents/Resources/", b"")
            for name in sorted(files):
                z.write(stage / "Contents" / name, "stage/Contents/" + name)
            for name in sorted(manifest.get("host", {})):
                z.write(stage / "host" / name, "stage/host/" + name)
            command = "python3 -B prototypes/Save/mac_distribution.py"
            z.writestr("README.txt", (
                f"FlyPin {rid} {version} 离线构建材料，不能直接安装。\n"
                "先在目标架构的 Mac 上核对外部提供的 ZIP SHA-256，然后完整解压。\n"
                "需要 Python 3.11 或更高版本和 Xcode 命令行工具。进入本目录执行\n\n"
                f"{command} verify stage {sha}\n"
                f"{command} build stage {sha} local-output\n\n"
                f"{managed}"
                "如需在测试 Mac 上本地签名，需使用已配置同一团队的宿主。给 build 命令追加\n"
                "--sign-identity 证书的40位十六进制指纹 --team 10位团队编号\n"
                "此选项会调用系统签名和时间戳服务，不提交公证、不发布。\n"
                "生成的 ZIP 和 DMG 仅供本地测试。未进行正式签名、公证和实机功能验收。\n").encode())
        # Test the exact files that will travel, in a separate interpreter.
        unpacked = Path(tmp) / "isolated kit"
        with ZipFile(archive) as z:
            z.extractall(unpacked)
        sp.run([sys.executable, "-E", "-s", "-B", "prototypes/Save/mac_distribution.py",
                "verify", "stage", sha], cwd=unpacked, check=True)
        archive.rename(target)
    print("PASS offline kit", target.name, digest(target), flush=True)


def run(*cmd):
    sp.run(cmd, check=True, timeout=240)


def inspect_app(app, rid, version, expected):
    require(app.is_dir() and not app.is_symlink() and mac.tree(app) == expected,
            "Packaged app content changed")
    contents = app / "Contents"
    require(identity(contents, rid) == version, "Unexpected packaged version")
    icon = contents / "Resources/FlyPin.icns"
    require(icon.read_bytes()[:4] == b"icns", "Invalid app icon")
    binary = contents / "MacOS"
    for name in signing.APP_TOOLS:
        mac.check_native(binary / name, rid)
        require((binary / name).stat().st_mode & stat.S_IXUSR and os.access(binary / name, os.X_OK),
                "Missing execute permission: " + name)


def inspect_zip(archive, expected):
    # The managed updater reads the central directory, not Finder metadata.
    tools = {"FlyPin.app/Contents/MacOS/" + name for name in signing.APP_TOOLS}
    files = {"FlyPin.app/" + name for name in expected}
    seen = set()
    with ZipFile(archive) as package:
        for entry in package.infolist():
            name = entry.filename.removesuffix("/")
            key = unicodedata.normalize("NFD", name).casefold()
            mode = entry.external_attr >> 16
            kind = stat.S_IFDIR if entry.is_dir() else stat.S_IFREG
            require(key not in seen and stat.S_IFMT(mode) in (0, kind) and not entry.external_attr & 0x400,
                    "Duplicate, linked or special ZIP entry: " + name)
            seen.add(key)
            if entry.is_dir():
                require(name in ("FlyPin.app", "FlyPin.app/Contents") or name.startswith("FlyPin.app/Contents/"),
                        "Unexpected ZIP directory: " + name)
                continue
            require(name.startswith("FlyPin.app/Contents/") and name in files, "Unexpected ZIP file: " + name)
            files.remove(name)
            if name in tools:
                require(mode & stat.S_IXUSR, "Missing ZIP execute permission: " + name)
                tools.remove(name)
    require(not files and not tools, "Incomplete application ZIP")


def managed_layout(stage, app, destination, rid, version):
    """Copy an app without modifying it. The independent host survives an app swap."""
    manifest = json.loads((stage / "stage.json").read_bytes())
    require("host" in manifest and manifest["rid"] == rid, "Missing managed host")
    require(not os.path.lexists(destination), "Managed destination already exists")
    require(not app.is_symlink() and not (stage / "host").is_symlink(), "Linked input")
    require(mac.tree(stage / "host") == manifest["host"], "Staged host changed")
    expected = mac.tree(app)
    require(identity(app / "Contents", rid) == version, "Unexpected managed app version")
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as temp:
        root = Path(temp) / "managed"
        root.mkdir()
        installed = root / "FlyPin.app"
        host = root / "host"
        shutil.copytree(app, installed)
        shutil.copytree(stage / "host", host)
        (root / "incoming").mkdir()
        mac.restore_executables(host, signing.HOST_TOOLS)
        mac.check_host(host, rid, version)
        for name in signing.HOST_TOOLS:
            require(os.access(host / name, os.X_OK), "Host tool is not executable: " + name)
        require(mac.tree(host) == manifest["host"] and mac.tree(installed) == expected,
                "Managed installation differs from source")
        require(not os.path.lexists(destination), "Managed destination already exists")
        root.rename(destination)
    print("PASS managed layout", rid, version, len(expected), len(manifest["host"]), flush=True)


def package_managed(root, rid, version):
    """Keep the host, app and empty inbox together when moving a fresh installation."""
    require(root.name == "FlyPin-managed" and {item.name for item in root.iterdir()} ==
            {"FlyPin.app", "host", "incoming"}, "Unexpected managed installation layout")
    inbox = root / "incoming"
    require(inbox.is_dir() and not inbox.is_symlink() and not any(inbox.iterdir()),
            "Only an empty incoming directory can be packaged")
    files = mac.tree(root)
    tools = {"FlyPin.app/Contents/MacOS/" + name for name in signing.APP_TOOLS}
    tools.update("host/" + name for name in signing.HOST_TOOLS)
    require(tools <= files.keys(), "Managed archive is missing executable files")
    output = root.parent
    sums = output / "managed-files.sha256"
    archive = output / f"FlyPin-Desktop-{version}-{rid}-managed.zip"
    # ZipFile.write carries the original Unix modes on the target Mac. Only
    # include the staged bytes, never data from a previous installation.
    with ZipFile(archive, "x", ZIP_DEFLATED, compresslevel=4) as package:
        package.write(inbox, root.name + "/incoming/")
        for name in files:
            target = root.name + "/" + name
            package.write(root / name, target)
            if name in tools:
                mode = package.getinfo(target).external_attr >> 16
                require(mode & stat.S_IXUSR, "Missing managed ZIP execute permission: " + name)
    sums.write_text("".join(f"{value}  {root.name}/{path}\n" for path, value in files.items()), encoding="utf-8")
    return archive, sums


def build(stage, sha, out, signer=None, notary=None):
    rid, version = preflight(stage, sha)
    require(sys.platform == "darwin" and platform.machine() == mac.ENCODERS[rid][0],
            "Native package assembly requires the matching Mac")
    require(not os.path.lexists(out), "Choose a new output directory")
    out.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=out.parent) as tmp:
        root = Path(tmp)
        app = root / "image/FlyPin.app"
        app.mkdir(parents=True)
        mac.assemble(argparse.Namespace(stage=stage, sha256=sha), app)
        if signer:
            mac.sign_with_manifest(app, rid, signer, signing.plan(app, rid))
        else:
            mac.write_component_manifest(app, rid)
        result = root / "result"
        result.mkdir()
        managed = None
        if (stage / "host").exists():
            managed = result / "FlyPin-managed"
            managed_layout(stage, app, managed, rid, version)
            if signer:
                signer.sign(signing.plan(managed / "host", rid, host=True))
                signer.check_host(managed / "host")
        if notary:
            require(signer is not None and managed is not None and
                    json.loads((stage / "stage.json").read_bytes()).get("team") == signer.team,
                    "Notarization needs a signed and team-bound managed build")
            notary.application(managed, app, root / "FlyPin-submission.zip")
            # The app ticket changes the bundle. The standalone and managed
            # archives and the disk image must all use this final app tree.
            shutil.copytree(app, managed / "FlyPin.app", dirs_exist_ok=True)
            signer.verify(signing.plan(app, rid)[-1])
        expected = mac.tree(app)
        inspect_app(app, rid, version, expected)
        name = f"FlyPin-{version}-{rid}"
        archive, dmg = result / (name + ".zip"), result / (name + ".dmg")
        run("ditto", "-c", "-k", "--norsrc", "--keepParent", app, archive)
        inspect_zip(archive, expected)
        run("ditto", "-x", "-k", archive, root / "unpacked")
        inspect_app(root / "unpacked/FlyPin.app", rid, version, expected)
        if signer:
            signer.verify(signing.plan(root / "unpacked/FlyPin.app", rid)[-1])
        if notary:
            notary.validate(root / "unpacked/FlyPin.app")
        products = [archive, dmg]
        if managed:
            inspect_app(managed / "FlyPin.app", rid, version, expected)
            if signer:
                signer.verify(signing.plan(managed / "FlyPin.app", rid)[-1])
            if notary:
                notary.validate(managed / "FlyPin.app")
            # Record the final bytes after any local signing.
            products.extend(package_managed(managed, rid, version))
        (app.parent / "Applications").symlink_to("/Applications")
        run("hdiutil", "create", "-volname", "FlyPin", "-srcfolder", app.parent,
            "-format", "UDZO", "-fs", "HFS+", dmg)
        if signer:
            signer.sign([signing.Item(dmg, signing.APP + ".disk-image", image=True)])
        if notary:
            notary.disk(dmg)
            signer.verify(signing.Item(dmg, signing.APP + ".disk-image", image=True))
        run("hdiutil", "verify", dmg)
        mount = Path(tempfile.mkdtemp(prefix="flypin-verify-"))
        try:
            run("hdiutil", "attach", "-readonly", "-nobrowse", "-noautoopen", "-mountpoint", mount, dmg)
            try:
                inspect_app(mount / "FlyPin.app", rid, version, expected)
                if signer:
                    signer.verify(signing.plan(mount / "FlyPin.app", rid)[-1])
                if notary:
                    notary.validate(mount / "FlyPin.app")
                require(os.readlink(mount / "Applications") == "/Applications", "Missing install shortcut")
            finally:
                run("hdiutil", "detach", mount)
        finally:
            if not os.path.ismount(mount):
                mount.rmdir()
        (result / "SHA256SUMS.txt").write_text(
            "".join(f"{digest(p)}  {p.name}\n" for p in products), encoding="utf-8")
        if notary:
            notary.report(result, rid, version, signer.team)
        result.rename(out)
        print("PASS local ZIP and DMG round trip", rid, version,
              "Apple receipts and app/DMG tickets checked" if notary else
              "Developer ID checked, notarization pending" if signer else "signing and notarization pending")


if __name__ == "__main__":
    require(__debug__, "Do not disable native checks")
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("mode", choices=("kit", "verify", "build"))
    parser.add_argument("stage", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("output", nargs="?", type=Path)
    parser.add_argument("--sign-identity", help="Developer ID Application certificate fingerprint")
    parser.add_argument("--team", help="Expected Developer ID team")
    parser.add_argument("--notary-profile", help="Keychain profile name on the signing Mac")
    parser.add_argument("--submit-to-apple", action="store_true", help="Submit signed app, host and DMG to Apple")
    args = parser.parse_args()
    signer = None
    if args.sign_identity is not None or args.team is not None:
        require(args.mode == "build", "Signing options are for local builds only")
        signer = signing.DeveloperID(args.sign_identity, args.team)
    notary = mac_notary.options(args.mode, signer, args.submit_to_apple, args.notary_profile)
    if args.mode == "verify":
        preflight(args.stage, args.sha256)
    else:
        require(args.output is not None and not args.output.resolve().is_relative_to(args.stage.resolve()),
                "Choose an output outside the stage")
        if args.mode == "kit":
            kit(args.stage.absolute(), args.sha256, args.output.absolute())
        else:
            build(args.stage.absolute(), args.sha256, args.output.absolute(), signer, notary)

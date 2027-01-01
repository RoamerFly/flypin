"""Prepare a checked macOS payload on any host, then build a local .app on its target Mac."""
import argparse
import hashlib
import json
import platform
import plistlib
import re
import shutil
import subprocess as sp
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

from check_publish import check_native, inspect
from linux_encoder import FILES as LICENSES, verify
from mac_signing import APP_TOOLS, HOST_TOOLS
from package_notices import collect, require
from stage_ocr import CORE as OCR_FILES, digest

ROOT = Path(__file__).resolve().parents[2]
RECORDING = ROOT / "prototypes/Recording"
ENCODERS = {
    "osx-arm64": ("arm64", "aarch64-v9.0",
                  "113f7c0b6ea4bbc67005ddb0d8b63ed27a35b01c13c79ea9c459442f627aa4f3",
                  "591260c945d0eef150e3bf82b0ef988bd36a9cecc18ff05d6679617159f0a95e"),
    "osx-x64": ("x86_64", "x86_64-v9.0.2",
                "f9cbd6416cf0238f0e94167d91b3326b22d4588eeae1fd788c2e7cac9fc0c7c5",
                "a45b462cf91ed89148ae218c4577e30896485d7a6792c3673bcf5f823fa01b63"),
}
HELPERS = {
    "Capture": "Cocoa CoreMedia CoreGraphics CoreVideo ScreenCaptureKit",
    "Microphone": "Foundation AVFoundation CoreMedia",
    "Camera": "Foundation AVFoundation CoreMedia CoreVideo CoreImage CoreGraphics",
}
PROGRAMS = ("FlyPin.Save", "env/recorder/FlyPin.Recording", "env/bin/node", "env/bin/ffmpeg")


def tree(root):
    files = {}
    for path in sorted(root.rglob("*")):
        require(not path.is_symlink(), f"Unexpected link: {path}")
        if path.is_file():
            files[path.relative_to(root).as_posix()] = digest(path)
    return files


def sign_with_manifest(app, rid, signer, items):
    """Bind component health checks to the signed files, then seal the app."""
    require(rid in ENCODERS and len(items) > 1 and items[-1].bundle and items[-1].path == app and
            not any(item.bundle or item.image for item in items[:-1]), "Invalid app signing order")
    # codesign changes native file contents and sizes. The last item signs
    # FlyPin.Save and the outer bundle, neither of which belongs in the inventory.
    signer.sign(items[:-1])
    write_component_manifest(app, rid)
    signer.sign(items[-1:])


def write_component_manifest(app, rid):
    binary = app / "Contents/MacOS"
    manifest = binary / "env/runtime-manifest.json"
    require(not manifest.exists() and not manifest.is_symlink(), "Unexpected staged runtime manifest")
    files = []
    for folder in ("env/bin", "env/ocr", "env/recorder"):
        base = binary / folder
        require(base.is_dir() and not base.is_symlink(), "Missing component folder: " + folder)
        for name, sha in tree(base).items():
            path = folder + "/" + name
            size = (binary / path).stat().st_size
            require(0 < size <= 2 * 1024**3, "Invalid component size: " + path)
            files.append(dict(path=path, bytes=size, sha256=sha))
    paths = {item["path"] for item in files}
    required = {"env/ocr/ocr.cjs", *PROGRAMS[1:], *("env/recorder/FlyPin." + name for name in HELPERS)}
    require(required <= paths, "Incomplete app component set")
    require(len({p.casefold() for p in paths}) == len(files) <= 8192 and
            sum(item["bytes"] for item in files) <= 8 * 1024**3, "Duplicate or oversized runtime inventory")
    payload = (json.dumps(dict(version=1, rid=rid, files=files), ensure_ascii=False, indent=2) + "\n").encode()
    require(len(payload) <= 8 * 1024**2, "Runtime inventory is too large")
    with manifest.open("xb") as output:
        output.write(payload)


def encoder(binary, rid, wheel, gpl):
    _, suffix, wheel_hash, executable_hash = ENCODERS[rid]
    verify(wheel, wheel_hash)
    files = {"env/bin/ffmpeg": executable_hash,
             **{k: v for k, v in LICENSES.items() if k.startswith("env/licenses/")}}
    with ZipFile(wheel) as package:
        for member, path in [
            ("imageio_ffmpeg/binaries/ffmpeg-macos-" + suffix, "env/bin/ffmpeg"),
            ("imageio_ffmpeg-0.8.2.dist-info/licenses/LICENSE", "env/licenses/imageio-ffmpeg.txt"),
        ]:
            with package.open(member) as src, (binary / path).open("xb") as dest:
                shutil.copyfileobj(src, dest)
    shutil.copyfile(gpl, binary / "env/licenses/FFmpeg-GPL-3.txt")
    for path, expected in files.items():
        verify(binary / path, expected)
    return dict(package="FFmpeg", version=suffix.split("-v")[1], wheel_sha256=wheel_hash,
                source="https://pypi.org/project/imageio-ffmpeg/0.8.2/#files",
                license="env/licenses/FFmpeg-GPL-3.txt", files=[
                    dict(path=k, sha256=v, bytes=(binary/k).stat().st_size) for k, v in files.items()])


def metadata(version):
    require(re.fullmatch(r"[0-9]+(?:[.][0-9]+){0,2}", version), "Expected numeric test build version")
    record_type = "app.flypin.desktop.document"
    webm_type = "org.webmproject.webm"

    def viewer(name, *types):
        return dict(CFBundleTypeName=name, CFBundleTypeRole="Viewer", LSHandlerRank="Alternate",
                    LSItemContentTypes=list(types))

    info = dict(CFBundleExecutable="FlyPin.Save", CFBundleName="FlyPin",
                CFBundleIdentifier="app.flypin.desktop", CFBundlePackageType="APPL",
                CFBundleIconFile="FlyPin.icns", CFBundleVersion=version,
                CFBundleShortVersionString=version, LSMinimumSystemVersion="13.0",
                NSHighResolutionCapable=True,
                CFBundleDocumentTypes=[
                    viewer("Picture", "public.png", "public.jpeg", "public.tiff", "com.microsoft.bmp",
                           "com.compuserve.gif", "org.webmproject.webp", "com.microsoft.ico"),
                    viewer("FlyPin Screenshot", record_type),
                    viewer("Recording", "public.mpeg-4", webm_type)],
                UTExportedTypeDeclarations=[dict(
                    UTTypeIdentifier=record_type, UTTypeDescription="FlyPin Screenshot",
                    UTTypeConformsTo=["public.data"],
                    UTTypeTagSpecification={"public.filename-extension": ["flypin"]})],
                UTImportedTypeDeclarations=[dict(
                    UTTypeIdentifier=webm_type, UTTypeDescription="WebM Video",
                    UTTypeConformsTo=["public.movie"],
                    UTTypeTagSpecification={"public.filename-extension": ["webm"], "public.mime-type": "video/webm"})])
    # Finder delivers a file URL on a private service pasteboard. Open With
    # continues to use the document declarations, independently of this action.
    info["NSServices"] = [dict(
        NSMenuItem={"default": "用 FlyPin 置顶图片"}, NSMessage="flypinPinImage",
        NSPortName=info["CFBundleName"], NSRequiredContext=dict(NSApplicationIdentifier="com.apple.finder"),
        NSSendFileTypes=list(info["CFBundleDocumentTypes"][0]["LSItemContentTypes"]))]
    for helper in ("Camera", "Microphone"):
        key = f"NS{helper}UsageDescription"
        info[key] = plistlib.loads((RECORDING / f"{helper}.plist").read_bytes())[key]
    return info


def restore_executables(folder, tools):
    # The offline kit may have been created on Windows or unpacked without Unix modes.
    # Unsigned local builds need the same executable set as signed distributions.
    for name in tools:
        path = folder / name
        require(path.is_file() and not path.is_symlink(), "Missing or linked executable: " + name)
        path.chmod(0o755)


def check_runtime(folder, entry):
    for name in (entry + ".dll", entry + ".runtimeconfig.json", "System.Private.CoreLib.dll",
                 "createdump", "libcoreclr.dylib", "libhostfxr.dylib", "libhostpolicy.dylib"):
        path = folder / name
        require(path.is_file() and path.stat().st_size > 0, f"Missing {entry} runtime file: {name}")
    options = json.loads((folder / (entry + ".runtimeconfig.json")).read_bytes())["runtimeOptions"]
    require(options.get("tfm") == "net10.0" and
            any(item["name"] == "Microsoft.NETCore.App" for item in options.get("includedFrameworks", [])),
            "Expected a self-contained runtime for " + entry)


def check_components(binary):
    check_runtime(binary, "FlyPin.Save")
    check_runtime(binary / "env/recorder", "FlyPin.Recording")
    for name in ("zxing.dll", "env/ocr/ocr.cjs", *("env/ocr/" + key for key in OCR_FILES)):
        path = binary / name
        require(path.is_file() and path.stat().st_size > 0, "Missing recognition component: " + name)


def check_payload(binary, rid):
    check_components(binary)
    for name in ("FlyPin.Save", "env/recorder/FlyPin.Recording"):
        deps = json.loads((binary / (name + ".deps.json")).read_bytes())
        require(deps["runtimeTarget"]["name"].endswith("/" + rid), "Mismatched .NET runtime")
    for program in (*PROGRAMS, "createdump", "env/recorder/createdump"):
        check_native(binary / program, rid)
    for base in (binary, binary / "env/recorder"):
        for lib in base.glob("*.dylib"):
            check_native(lib, rid)
    require(not (binary / "env/data").exists(), "Local data in app")
    inspect(binary, rid)


def native_inputs():
    paths = [ROOT / "assets/flypin.png", Path(__file__).resolve(),
             Path(__file__).with_name("mac_signing.py").resolve(),
             Path(__file__).with_name("mac_distribution.py").resolve()]
    for name in HELPERS:
        paths.append(RECORDING / f"mac_{name.lower()}.m")
        if name != "Capture":
            paths.append(RECORDING / f"{name}.plist")
    # The Mac checkout can use LF even when staging from Windows.
    return {p.relative_to(ROOT).as_posix(): (digest(p) if p.suffix == ".png" else
            hashlib.sha256(p.read_bytes().replace(b"\r\n", b"\n")).hexdigest()) for p in paths}


def check_host(host, rid, version):
    require(host.is_dir() and not host.is_symlink(), "Missing or linked update host")
    require(not any(p.is_symlink() or (p.is_dir() and not p.is_relative_to(host / "notices"))
                    for p in host.rglob("*")), "Unexpected host directory or link")
    check_runtime(host, "FlyPin.Host")
    deps = json.loads((host / "FlyPin.Host.deps.json").read_bytes())
    target = deps["runtimeTarget"]["name"]
    require(target.endswith("/" + rid), "Host architecture mismatch")
    for name in ("FlyPin.Host", "FlyPin.Updates"):
        require(name + "/" + version in deps["targets"][target], "Host version mismatch")
        require((host / (name + ".dll")).stat().st_size > 0, "Missing host assembly")
    for name in HOST_TOOLS:
        check_native(host / name, rid)
    for lib in host.glob("*.dylib"):
        check_native(lib, rid)
    inventory = json.loads((host / "notices/inventory.json").read_bytes())
    require(inventory["rid"] == rid, "Host notices architecture mismatch")
    for package in inventory["packages"]:
        for item in package["files"]:
            verify(host / item["path"], item["sha256"])


def prepare(args, work):
    binary = work / "Contents/MacOS"
    require((args.desktop / "env/ocr").is_dir(), "Stage OCR before preparing the app")
    for source in (args.desktop, args.recorder):
        require(not (source / "env/data").exists(), "Unexpected user data")
        require(not (source / "env/notices").exists(), "Use clean builds without previous notices")
        require(not any(p.is_symlink() for p in source.rglob("*")), "Unexpected input link")
    # Filter the input tree before collecting notices and computing the
    # stage hashes. Both the portable app and managed ZIP consume this stage.
    symbols = shutil.ignore_patterns("*.pdb", "*.PDB")
    shutil.copytree(args.desktop, binary, ignore=symbols)
    notices = binary / "env/notices"
    notices.mkdir()
    rid, _, _ = collect(binary, args.cache, notices)
    require(rid == args.rid, "Desktop architecture mismatch")
    recorder = binary / "env/recorder"
    shutil.copytree(args.recorder, recorder, ignore=symbols)
    nested = notices / "recorder"
    nested.mkdir()
    backend, _, _ = collect(recorder, args.cache, nested, "FlyPin.Recording")
    require(backend == rid, "Recorder architecture mismatch")
    listing = notices / "inventory.json"
    info = json.loads(listing.read_bytes())
    info["recorder"] = dict(base="env/recorder", inventory="recorder/inventory.json")
    info["encoder"] = encoder(binary, rid, args.wheel, args.gpl)
    listing.write_bytes((json.dumps(info, ensure_ascii=False, indent=2) + "\n").encode())
    (work / "Contents/Info.plist").write_bytes(plistlib.dumps(metadata(args.version)))
    (work / "Contents/Resources").mkdir()
    check_payload(binary, rid)
    info = dict(rid=rid, native=native_inputs(), files=tree(work / "Contents"))
    if args.host:
        require(args.host.is_dir() and not args.host.is_symlink() and
                all(p.is_file() and not p.is_symlink() for p in args.host.iterdir()),
                "Use a clean host publish without subdirectories or links")
        host = work / "host"
        shutil.copytree(args.host, host, ignore=symbols)
        notices = work / "host-notices"
        notices.mkdir()
        backend, _, _ = collect(host, args.cache, notices, "FlyPin.Host")
        require(backend == rid, "Host architecture mismatch")
        notices.rename(host / "notices")
        check_host(host, rid, args.version)
        info["host"] = tree(host)
    manifest = work / "stage.json"
    manifest.write_bytes(json.dumps(info,
                                    ensure_ascii=False, sort_keys=True).encode())
    print("STAGED", rid, "stage.json SHA256", digest(manifest), "native helpers still required")


def validate(stage, expected):
    verify(stage / "stage.json", expected)
    info = json.loads((stage / "stage.json").read_bytes())
    require(info["native"] == native_inputs(), "Native build inputs changed")
    require(tree(stage / "Contents") == info["files"], "Staged files changed")
    check_payload(stage / "Contents/MacOS", info["rid"])
    host = stage / "host"
    if "host" in info:
        require(not host.is_symlink() and tree(host) == info["host"], "Staged host changed")
        version = plistlib.loads((stage / "Contents/Info.plist").read_bytes())["CFBundleShortVersionString"]
        check_host(host, info["rid"], version)
    else:
        require(not host.exists() and not host.is_symlink(), "Unlisted update host")
    return info["rid"]


def assemble(args, work):
    rid = validate(args.stage, args.sha256)
    arch = ENCODERS[rid][0]
    require(sys.platform == "darwin" and platform.machine() == arch, "Run on the target Mac")
    contents = work / "Contents"
    shutil.copytree(args.stage / "Contents", contents)
    binary = contents / "MacOS"
    for helper, frameworks in HELPERS.items():
        cmd = ["xcrun", "clang", "-arch", arch, "-fobjc-arc", "-mmacosx-version-min=13.0"]
        for framework in frameworks.split():
            cmd.extend(["-framework", framework])
        if helper != "Capture":
            cmd.append(f"-Wl,-sectcreate,__TEXT,__info_plist,{helper}.plist")
        dest = binary / "env/recorder" / ("FlyPin." + helper)
        sp.run([*cmd, f"mac_{helper.lower()}.m", "-o", dest], cwd=RECORDING, check=True)
        check_native(dest, rid)
    restore_executables(binary, APP_TOOLS)
    icons = work / "FlyPin.iconset"
    icons.mkdir()
    for size in (16, 32, 128, 256, 512):
        for factor, suffix in ((1, ""), (2, "@2x")):
            pixels = str(size * factor)
            sp.run(["sips", "-z", pixels, pixels, ROOT / "assets/flypin.png", "--out",
                    icons / f"icon_{size}x{size}{suffix}.png"], check=True)
    sp.run(["iconutil", "-c", "icns", icons, "-o", contents / "Resources/FlyPin.icns"], check=True)
    shutil.rmtree(icons)
    sp.run(["plutil", "-lint", contents / "Info.plist"], check=True)
    for tool in ("node", "ffmpeg"):
        sp.run([binary / "env/bin" / tool, "--version" if tool == "node" else "-version"],
               check=True, timeout=20)
    check_payload(binary, rid)
    print("Local app only. Signing, notarization and device tests pending.")


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Native checks require assertions")
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="mode", required=True)
    stage = modes.add_parser("prepare")
    stage.add_argument("rid", choices=ENCODERS)
    for name in ("desktop", "recorder", "cache", "wheel", "gpl", "output"):
        stage.add_argument(name, type=Path)
    stage.add_argument("--version", required=True)
    stage.add_argument("--host", type=Path, help="Matching clean FlyPin.Host publish for managed installation tests")
    for mode in ("verify", "assemble"):
        sub = modes.add_parser(mode)
        sub.add_argument("stage", type=Path)
        sub.add_argument("sha256")
        if mode == "assemble":
            sub.add_argument("output", type=Path)
    args = parser.parse_args()
    if args.mode == "verify":
        print("PASS preflight", validate(args.stage, args.sha256))
    else:
        target = args.output.absolute()
        require((target.suffix.lower() == ".app") == (args.mode == "assemble"),
                "Only native assembly produces a .app")
        require(not target.exists(), "Choose a new destination")
        sources = (args.desktop, args.recorder) if args.mode == "prepare" else (args.stage,)
        if args.mode == "prepare" and args.host:
            sources += (args.host,)
        for source in sources:
            require(not target.resolve().is_relative_to(source.resolve()), "Output inside input tree")
        target.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=target.parent) as tmp:
            work = Path(tmp) / "payload"
            work.mkdir()
            (prepare if args.mode == "prepare" else assemble)(args, work)
            work.rename(target)

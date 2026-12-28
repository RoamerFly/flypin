"""Offline Windows desktop payload checks shared by ZIP and NSIS packaging."""
import argparse
import json
from pathlib import Path

from check_publish import check_native
from package_notices import require
from stage_ocr import digest

RID = "win-x64"
TARGET = ".NETCoreApp,Version=v10.0/" + RID
REPAIR = ("env/bin/", "env/ocr/", "env/recorder/")


def metadata(path):
    def unique(items):
        result = dict(items)
        require(len(result) == len(items), f"Duplicate property in {path.name}")
        return result

    require(path.stat().st_size <= 8 * 1024 * 1024, f"Oversized runtime metadata: {path.name}")
    return json.loads(path.read_text("utf-8"), object_pairs_hook=unique)


def runtime_entries(root, version):
    """Check both self-contained apps and derive the repair inventory from actual files."""
    require(__debug__, "Native checks require Python assertions")
    files = {}
    for path in root.rglob("*"):
        require(not path.is_symlink() and not getattr(path, "is_junction", lambda: False)(),
                f"Unexpected component link: {path}")
        if path.is_file():
            files[path.relative_to(root).as_posix()] = path

    def required(name):
        require(name in files and files[name].stat().st_size > 0, f"Missing desktop component: {name}")
        return files[name]

    def application(base, name, host, notices):
        exe = required(base + host)
        check_native(exe, RID)
        require(exe.stat().st_size <= 8 * 1024 * 1024 and
                (name + ".dll\0").encode() in exe.read_bytes(), f"Wrong entry point: {host}")
        for lib in ("hostfxr.dll", "hostpolicy.dll", "coreclr.dll"):
            check_native(required(base + lib), RID)
        required(base + "System.Private.CoreLib.dll")
        required(base + name + ".dll")
        config = metadata(required(base + name + ".runtimeconfig.json"))["runtimeOptions"]
        deps = metadata(required(base + name + ".deps.json"))
        graph = deps["targets"].get(TARGET, {})
        require(deps["runtimeTarget"]["name"] == TARGET and f"{name}/{version}" in graph and
                (base or f"FlyPin.Core/{version}" in graph) and config.get("tfm") == "net10.0" and
                any(f["name"] == "Microsoft.NETCore.App" and f["version"].startswith("10.") and
                    "runtimepack.Microsoft.NETCore.App.Runtime.win-x64/" + f["version"] in graph
                    for f in config.get("includedFrameworks", ())),
                f"Expected self-contained {name} {version} for {RID}")
        # Publish flattens runtime/native asset paths, except for omitted debug symbols.
        artifacts = set()
        for package, groups in graph.items():
            for kind in ("runtime", "native", "resources"):
                for asset in groups.get(kind, {}):
                    leaf = asset.rsplit("/", 1)[-1]
                    if leaf.lower().endswith(".pdb"):
                        continue
                    required(base + leaf)
                    if not package.startswith(("FlyPin.Save/", "FlyPin.Core/", "FlyPin.Recording/")):
                        artifacts.add(base + leaf)
        require(notices["rid"] == RID, f"Wrong component inventory: {name}")
        listed = {base + f["path"] for p in notices["packages"] for f in p["files"]}
        require(artifacts == listed, f"Dependency inventory mismatch: {sorted(artifacts ^ listed)}")

    for name in ("FlyPin.Core.dll", "Avalonia.Base.dll", "Avalonia.Win32.dll", "SkiaSharp.dll",
                 "zxing.dll", "env/recorder/NAudio.Core.dll", "env/recorder/NAudio.Wasapi.dll",
                 "env/ocr/ocr.cjs", "env/ocr/tesseract-core-lstm.js", "env/ocr/tesseract-core-lstm.wasm",
                 "env/ocr/models/eng.traineddata", "env/ocr/models/chi_sim.traineddata"):
        required(name)
    for name in ("libSkiaSharp.dll", "libHarfBuzzSharp.dll", "env/bin/node.exe", "env/bin/ffmpeg.exe"):
        check_native(required(name), RID)
    editor = metadata(required("env/notices/inventory.json"))
    recorder = metadata(required("env/notices/recorder/inventory.json"))
    application("", "FlyPin.Save", "FlyPin.exe", editor)
    application("env/recorder/", "FlyPin.Recording", "FlyPin.Recording.exe", recorder)

    # Compare to the existing NuGet, OCR and encoder inventories before minting
    # a repair manifest or turning an independently supplied ZIP into an installer.
    hashes = {}

    def fingerprint(name):
        if name not in hashes:
            path = required(name)
            hashes[name] = dict(path=name, bytes=path.stat().st_size, sha256=digest(path))
        return hashes[name]

    for base, sections in (("", [*editor["packages"], editor["ocr"], editor["encoder"]]),
                           ("env/recorder/", recorder["packages"])):
        for section in sections:
            for item in section["files"]:
                name = base + item["path"]
                require(fingerprint(name) == dict(item, path=name), f"Changed desktop component: {name}")
    components = {name for name in files if name.startswith(REPAIR)}
    listed = {name for name in hashes if name.startswith(REPAIR)}
    listed.update("env/recorder/FlyPin.Recording" + ext
                  for ext in (".exe", ".dll", ".deps.json", ".runtimeconfig.json"))
    require(components == listed, f"Unclassified desktop components: {sorted(components ^ listed)}")
    # Keep the same native Path ordering as package_notices --verify.
    return [fingerprint(name) for name in sorted(components, key=Path)]


def verify(root, version):
    path = root / "env/runtime-manifest.json"
    require(path.is_file(), "Missing runtime-manifest.json")
    expected = sorted(runtime_entries(root, version), key=lambda f: f["path"])
    manifest = metadata(path)
    actual = sorted(manifest["files"], key=lambda f: f["path"])
    require(dict(manifest, files=actual) == dict(version=1, rid=RID, files=expected) and
            type(manifest["version"]) is int and all(type(f["bytes"]) is int for f in actual),
            "Desktop runtime-manifest.json does not match the packaged components")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("payload", type=Path)
    parser.add_argument("version")
    args = parser.parse_args()
    verify(args.payload, args.version)

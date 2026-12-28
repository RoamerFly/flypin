"""Build env/notices for a self-contained FlyPin.Save publish from its local NuGet cache."""

import argparse
import base64
import hashlib
import json
import re
import tempfile
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

# The NuGet archives for these exact source revisions declare MIT without a file.
SOURCES = {
    "v2.2.1": (
        "NAudio",
        "naudio/NAudio",
        "license.txt",
        "303e01786b271eb464b3f43d18a375f2f17d37bc708a37c2fdf45b289fb5bfaa",
    ),
    "544998eebf83ef4682b3201b40118a5554f9a69d": (
        "Avalonia",
        "AvaloniaUI/Avalonia",
        "licence.md",
        "213814d306090074d234d760239ff0f67eb9b8d20eefb4d5631bb39dbe0b769b",
    ),
    "cd2fa3c89525fbe7b46bd13f9ec8c77bd829e815": (
        "MicroCom",
        "kekekeks/MicroCom",
        "LICENSE",
        "6ee769c9ac4dac9abb16b98b1341e9528ff9f4ab685481410d3376d14148f3a9",
    ),
    "2c37c6f84c45e2e0428221b24ff486187e8ae873": (
        "NWayland",
        "kekekeks/NWayland",
        "licence.md",
        "0cecedf0e29de5fd9ec3fc17926e2de31385924742359253f1e4a28069ad79f6",
    ),
    "b4a7fed0b878f74cb54f7cca84d2889af4e596ba": (
        "Tmds.DBus",
        "tmds/Tmds.DBus",
        "COPYING",
        "aca3b49277abcc7886ccb2f115603a9f5b15fc3f96019a10c00f2974098b210c",
    ),
}


def require(condition, message):
    if not condition:
        raise ValueError(message)


def notices(package, meta, archive, output):
    declaration = meta.find("{*}license")
    require(
        declaration is not None and declaration.text,
        f"No license declaration: {package}",
    )
    files = {}
    for entry in archive.namelist():
        if entry.lower() in {"license", "license.txt", "third-party-notices.txt"}:
            files[entry] = archive.read(entry)
    if package == "ZXing.Net":
        require(meta.findtext("{*}version") == "0.16.11" and declaration.text == "Apache-2.0"
                and declaration.get("type") == "expression", "Review new ZXing license or version")
        with Path(archive.filename).open("rb") as stream:
            require(hashlib.file_digest(stream, "sha256").hexdigest() ==
                    "7d39234d668e558b3d374d18116ed57021d7c0df482801f1e1db4f1db9314ec3", "Unexpected ZXing archive")
        data = (Path(__file__).resolve().parents[2] / "third-party/ZXing-LICENSE.txt").read_bytes()
        require(hashlib.sha256(data.replace(b"\r\n", b"\n")).hexdigest() ==
                "c71d239df91726fc519c6eb72d318ec65820627232b2f796219e87dcf35d0ab4", "Changed ZXing license")
        files["LICENSE.txt"] = data
    elif declaration.get("type") == "file":
        require(declaration.text in files, f"Missing license file: {package}")
    else:
        require(declaration.text == "MIT", f"Review new expression: {package}")
    source = None
    if not any(name.lower().startswith("license") for name in files):
        repo = meta.find("{*}repository")
        revision = repo.get("commit") if repo is not None else None
        # NAudio 2.2.1 omits a commit. Pin the upstream tag only for this release.
        if (
            package in {"NAudio.Core", "NAudio.Wasapi"}
            and meta.findtext("{*}version") == "2.2.1"
            and repo is not None
            and not revision
        ):
            revision = "v2.2.1"
        require(revision in SOURCES, f"Unreviewed source revision: {package}")
        name, slug, filename, digest = SOURCES[revision]
        url = f"https://github.com/{slug}"
        require(repo.get("url", "").rstrip("/").removesuffix(".git") == url, package)
        data = (
            Path(__file__).resolve().parents[2]
            / "third-party/prototype"
            / f"{name}.txt"
        ).read_bytes()
        require(
            hashlib.sha256(data).hexdigest() == digest, f"Changed license: {package}"
        )
        files["LICENSE.txt"] = data
        source = f"{url}/blob/{revision}/{filename}"
    if package.startswith(
        (
            "Microsoft.NETCore.App.Runtime.",
            "SkiaSharp.NativeAssets.",
            "HarfBuzzSharp.NativeAssets.",
        )
    ):
        require(
            any(n.lower() == "third-party-notices.txt" for n in files),
            f"Missing notices: {package}",
        )
    folder = output / package
    folder.mkdir()
    records = []
    for name, data in sorted(files.items()):
        require(data.strip(), f"Empty notice: {package}")
        (folder / name).write_bytes(data)
        records.append(
            {"path": f"{package}/{name}", "sha256": hashlib.sha256(data).hexdigest()}
        )
    return {
        "license": declaration.text,
        "copyright": meta.findtext("{*}copyright"),
        "upstream_license": source,
        "notices": records,
    }


def windows_encoder(folder):
    expected = {
        "env/bin/ffmpeg.exe": "09948d4cdd0650da6ff5a87577469f2a218dc2615ae379f8f734d24c49de0f73",
        "env/licenses/FFmpeg-LICENSE.txt": "8ceb4b9ee5adedde47b31e975c1d90c73ad27b6b165a1dcd80c7c545eb65b903",
    }
    files = []
    for name, digest in expected.items():
        path = folder / name
        with path.open("rb") as stream:
            require(
                hashlib.file_digest(stream, "sha256").hexdigest() == digest,
                f"Unexpected FFmpeg file: {name}",
            )
        files.append({"path": name, "bytes": path.stat().st_size, "sha256": digest})
    return {
        "package": "FFmpeg",
        "version": "8.1.1-full_build",
        "files": files,
        "license": "env/licenses/FFmpeg-LICENSE.txt",
        "source": "https://github.com/GyanD/codexffmpeg/releases/download/8.1.1/ffmpeg-8.1.1-full_build.zip",
    }


def collect(folder, cache, output, app="FlyPin.Save", windows_recording=False, linux_recording=False):
    deps = json.loads((folder / f"{app}.deps.json").read_text(encoding="utf-8-sig"))
    target = deps["runtimeTarget"]["name"]
    rid = target.split("/")[-1]
    require(rid in {"win-x64", "osx-arm64", "osx-x64", "linux-x64"}, target)
    packages = []
    owned = set()
    for key, parts in sorted(deps["targets"][target].items()):
        info = deps["libraries"][key]
        if info["type"] == "project":
            require(key.startswith(app + "/") or
                    (app == "FlyPin.Save" and key.startswith("FlyPin.Core/")) or
                    (app == "FlyPin.Host" and key.startswith("FlyPin.Updates/")), key)
            continue
        package, version = key.removeprefix("runtimepack.").split("/")
        for value in (package, version):
            require(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9.+_-]*", value), key)
        directory = cache / package.lower() / version.lower()
        nupkg = directory / f"{package}.{version}.nupkg".lower()
        metadata = json.loads(
            (directory / ".nupkg.metadata").read_text(encoding="utf-8-sig")
        )
        require(
            metadata["source"] == "https://api.nuget.org/v3/index.json",
            f"Review source: {key}",
        )
        if info.get("sha512"):
            require(
                info["sha512"] == "sha512-" + metadata["contentHash"],
                f"Restore mismatch: {key}",
            )
        with nupkg.open("rb") as file:
            checksum = base64.b64encode(
                hashlib.file_digest(file, "sha512").digest()
            ).decode()
        require(
            checksum == Path(str(nupkg) + ".sha512").read_text().strip(),
            f"Archive mismatch: {key}",
        )
        with ZipFile(nupkg) as archive:
            (spec,) = [n for n in archive.namelist() if n.lower().endswith(".nuspec")]
            meta = ET.fromstring(archive.read(spec)).find("{*}metadata")
            require(
                meta.findtext("{*}id").lower() == package.lower()
                and meta.findtext("{*}version") == version,
                key,
            )
            files = []
            for group in ("runtime", "native", "resources"):
                for member in sorted(parts.get(group, {})):
                    name = Path(member).name
                    # Windows native packages can list optional debug symbols in deps.json.
                    if name.lower().endswith(".pdb") and not (folder / name).exists():
                        continue
                    require(
                        name not in owned and name not in {"", ".", ".."},
                        f"Duplicate asset: {name}",
                    )
                    owned.add(name)
                    data = (folder / name).read_bytes()
                    require(
                        any(
                            archive.read(n) == data
                            for n in archive.namelist()
                            if Path(n).name == name
                        ),
                        f"Published bytes differ from {key}: {name}",
                    )
                    files.append(
                        {
                            "path": name,
                            "bytes": len(data),
                            "sha256": hashlib.sha256(data).hexdigest(),
                        }
                    )
            packages.append(
                {
                    "package": package,
                    "version": version,
                    "source": f"https://www.nuget.org/packages/{package}/{version}",
                    "archive_sha512": checksum,
                    "files": files,
                    **notices(package, meta, archive, output),
                }
            )
    own = {
        app + suffix
        for suffix in (
            ".dll",
            ".pdb",
            ".deps.json",
            ".runtimeconfig.json",
            ".exe" if rid == "win-x64" else "",
        )
    }
    if app == "FlyPin.Save" and any(key.startswith("FlyPin.Core/") for key in deps["targets"][target]):
        own.add("FlyPin.Core.dll")
        if (folder / "FlyPin.Core.pdb").exists():
            own.add("FlyPin.Core.pdb")
    if app == "FlyPin.Save" and rid == "win-x64" and (folder / "FlyPin.exe").is_file():
        own.remove("FlyPin.Save.exe")
        own.add("FlyPin.exe")
    if app == "FlyPin.Host":
        own.add("FlyPin.Updates.dll")
        if (folder / "FlyPin.Updates.pdb").exists():
            own.add("FlyPin.Updates.pdb")
    if rid == "linux-x64" and app == "FlyPin.Save":
        own.update(
            {
                "env/desktop/README.md",
                "env/desktop/pin-above@flypin.zip",
                "env/desktop/flypin.kwinrule",
            }
        )
    inventory = {"rid": rid, "packages": packages}
    if app in {"FlyPin.Save", "FlyPin.Host"}:
        project = output / "FlyPin"
        project.mkdir()
        root = Path(__file__).resolve().parents[2]
        for name in ("LICENSE", "TRADEMARKS.md", "COMMERCIAL.md", "THIRD_PARTY_NOTICES.md"):
            (project / name).write_bytes((root / name).read_bytes())
    if app == "FlyPin.Save" and (folder / "env/ocr").exists():
        from stage_ocr import inventory as ocr_inventory
        inventory["ocr"] = ocr_inventory(folder, rid)
        own.update(entry["path"] for entry in inventory["ocr"]["files"])
    if windows_recording or linux_recording:
        require(not (windows_recording and linux_recording), "Choose one recording platform")
        require(rid == ("linux-x64" if linux_recording else "win-x64"), "Wrong recorder platform")
        recorder = folder / "env/recorder"
        nested = output / "recorder"
        nested.mkdir()
        backend, _, _ = collect(recorder, cache, nested, "FlyPin.Recording")
        require(backend == rid, "Mismatched recorder architecture")
        if linux_recording:
            from linux_encoder import inventory as linux_encoder, PORTAL, NOTICE
            from stage_clipboard import inventory as clipboard_inventory
            encoder = linux_encoder(folder)
            inventory["clipboard"] = clipboard_inventory(folder)
            own.update(item["path"] for item in inventory["clipboard"]["files"])
            guard = "env/bin/flypin-capture-guard"
            data = (folder / guard).read_bytes()
            require(data[:6] == b"\x7fELF\x02\x01" and data[18:20] == b"\x3e\x00",
                    "Expected x86-64 Linux capture guard")
            own.add(guard)
            shared = (folder / PORTAL).read_bytes()
            require(shared[:6] == b"\x7fELF\x02\x01" and shared[16:20] == b"\x03\x00\x3e\x00"
                    and b"flypin_pw_open\x00" in shared and b"flypin_pw_take\x00" in shared,
                    "Expected x86-64 PipeWire monitor reader")
            require((folder / NOTICE).read_bytes() == Path(__file__).with_name("PipeWire-headers.txt").read_bytes(),
                    "PipeWire notice mismatch")
            own.update((PORTAL, NOTICE))
            inventory["portal_monitor"] = dict(path=PORTAL, bytes=len(shared), license=NOTICE,
                                               sha256=hashlib.sha256(shared).hexdigest())
            inventory["capture_guard"] = dict(path=guard, bytes=len(data),
                                              sha256=hashlib.sha256(data).hexdigest())
        else:
            audio = {"NAudio.Core", "NAudio.Wasapi"}
            require(
                all((nested / name).is_dir() for name in audio),
                "Missing Windows audio dependencies",
            )
            encoder = windows_encoder(folder)
        own.update(entry["path"] for entry in encoder["files"])
        inventory["encoder"] = encoder
        inventory["recorder"] = {
            "base": "env/recorder",
            "inventory": "recorder/inventory.json",
        }
    if (windows_recording or linux_recording) and (folder / "env/runtime-manifest.json").is_file():
        manifest = json.loads((folder / "env/runtime-manifest.json").read_bytes())
        expected = []
        for sub in ("bin", "ocr", "recorder"):
            for path in sorted((folder / "env" / sub).rglob("*")):
                require(not path.is_symlink(), f"Unexpected component link: {path}")
                if path.is_file():
                    with path.open("rb") as stream:
                        expected.append(dict(path=path.relative_to(folder).as_posix(), bytes=path.stat().st_size,
                                             sha256=hashlib.file_digest(stream, "sha256").hexdigest()))
        require(manifest == dict(version=1, rid=rid, files=expected), "Incorrect runtime repair inventory")
        own.add("env/runtime-manifest.json")
    published = set()
    for path in folder.rglob("*"):
        require(not path.is_symlink(), f"Unexpected link: {path.name}")
        if (windows_recording or linux_recording) and path.is_relative_to(folder / "env/recorder"):
            continue
        if app == "FlyPin.Save" and path.is_relative_to(folder / "env/notices"):
            continue
        if path.is_file():
            published.add(path.relative_to(folder).as_posix())
    extra = published - owned - own
    missing = own - published - {app + ".pdb"}
    require(not missing, f"Missing application files: {sorted(missing)}")
    require(not extra, f"Unclassified files: {sorted(extra)}")
    require(
        any(p["package"] == "Microsoft.NETCore.App.Runtime." + rid for p in packages),
        "Missing runtime",
    )
    (output / "inventory.json").write_text(
        json.dumps(inventory, ensure_ascii=False, indent=2) + "\n",
        encoding="utf8",
        newline="\n",
    )
    return rid, len(packages), len(owned)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("publish", type=Path)
    parser.add_argument("cache", type=Path)
    parser.add_argument(
        "--verify",
        action="store_true",
        help="rebuild expected notices in temporary storage and compare every file",
    )
    parser.add_argument(
        "--windows-recording",
        action="store_true",
        help="verify bundled env/recorder and pinned FFmpeg 8.1.1",
    )
    parser.add_argument("--linux-recording", action="store_true", help="verify bundled linux-x64 recorder and FFmpeg")
    args = parser.parse_args()
    target = args.publish / "env/notices"
    if args.verify:
        require(target.is_dir(), "Missing env/notices")
    else:
        require(not target.exists(), "Use a fresh publish directory")
    with tempfile.TemporaryDirectory(
        dir=None if args.verify else args.publish.parent
    ) as temp:
        stage = Path(temp) / "notices"
        stage.mkdir()
        result = collect(
            args.publish, args.cache, stage, windows_recording=args.windows_recording,
            linux_recording=args.linux_recording,
        )
        if args.verify:
            expected = {f.relative_to(stage) for f in stage.rglob("*") if f.is_file()}
            actual = {f.relative_to(target) for f in target.rglob("*") if f.is_file()}
            require(
                actual == expected,
                f"Notice file list changed: {sorted(expected ^ actual)}",
            )
            for path in sorted(expected):
                require(
                    (stage / path).read_bytes() == (target / path).read_bytes(),
                    f"Notice contents changed: {path}",
                )
        else:
            target.parent.mkdir(exist_ok=True)
            stage.rename(target)
        print("PASS", "verified" if args.verify else "generated", "notices", *result)

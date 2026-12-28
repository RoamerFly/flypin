"""Stage local, checksum-pinned OCR components into a fresh desktop publish."""
import argparse
import hashlib
from pathlib import Path
import shutil
import tarfile
import tempfile
import zipfile

from check_publish import check_native

# https://nodejs.org/dist/v22.22.2/SHASUMS256.txt
NODE = {
    "win-x64": ("win-x64.zip", "7c93e9d92bf68c07182b471aa187e35ee6cd08ef0f24ab060dfff605fcc1c57c"),
    "linux-x64": ("linux-x64.tar.xz", "88fd1ce767091fd8d4a99fdb2356e98c819f93f3b1f8663853a2dee9b438068a"),
    "osx-arm64": ("darwin-arm64.tar.gz", "db4b275b83736df67533529a18cc55de2549a8329ace6c7bcc68f8d22d3c9000"),
    "osx-x64": ("darwin-x64.tar.gz", "12a6abb9c2902cf48a21120da13f87fde1ed1b71a13330712949e8db818708ba"),
}
CORE = {
    "tesseract-core-lstm.js": "6510efc4e8b45c5465df30679b9911ffe0071cd2ee982fa064e6f5136ef2de85",
    "tesseract-core-lstm.wasm": "66b17df6e20c5329a17ffa9c202a47eaa3e32500b253d4c7f38e7f2bc01457c3",
    "models/chi_sim.traineddata": "a5fcb6f0db1e1d6d8522f39db4e848f05984669172e584e8d76b6b3141e1f730",
    "models/eng.traineddata": "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2",
    "LICENSE": "c6596eb7be8581c18be736c846fb9173b69eccf6ef94c5135893ec56bd92ba08",
}


def digest(path):
    hasher = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            hasher.update(block)
    return hasher.hexdigest()


BINARY = {
    "linux-x64": "81925c0995b5c1427b5d538e6a90ca2fdc4daffb786b09af749beaf7369d4e90",
    "win-x64": "ae1a50511be58e987483fdbc12125407443926d2d394669ade2352776e920dd3",
    "osx-arm64": "5c899797c4eb8f1db5563eea56538342ddb3e9276ee1b04a5a1f0f1023d2b011",
    "osx-x64": "c2e43022d8903698377cc7ae8bb71db2d227990d089cad2237f60a0f60756ff8",
}


def inventory(folder, rid):
    root = Path(__file__).resolve().parents[2]
    windows = rid == "win-x64"
    expected = {"ocr/" + name: checksum for name, checksum in CORE.items()}
    expected["bin/node.exe" if windows else "bin/node"] = BINARY[rid]
    expected["licenses/Node-LICENSE.txt"] = (
        "8cc9bb466b19fc7e7cc99d03e9df1132021fda8b01eea2624c58bb372dbef576" if windows else
        "c738ae413cf561f174e34f6961f8ca458aae2369a73640dda6234c629b98bcc4")
    expected["licenses/OCR-LICENSE.txt"] = digest(root / "third-party/OCR-LICENSE.txt")
    expected["ocr/ocr.cjs"] = digest(root / "runtime/ocr.cjs")
    listing = "".join(f"{expected[name]}  {name}\n" for name in sorted(expected))
    expected["licenses/ocr.sha256"] = hashlib.sha256(listing.encode()).hexdigest()
    entries = []
    for name, checksum in sorted(expected.items()):
        path = folder / "env" / name
        if not path.is_file() or path.is_symlink() or digest(path) != checksum:
            raise ValueError(f"OCR component missing or changed: {name}")
        entries.append(dict(path="env/" + name, bytes=path.stat().st_size, sha256=checksum))
    suffix, archive_hash = NODE[rid]
    return dict(node=f"https://nodejs.org/dist/v22.22.2/node-v22.22.2-{suffix}",
                archive_sha256=archive_hash, engine="tesseract.js-core 6.1.1",
                tessdata_fast="87416418657359cb625c412a48b6e1d6d41c29bd", files=entries)


def stage(folder, rid, archives, assets):
    if not __debug__:
        raise RuntimeError("Native checks require Python assertions")
    windows = rid == "win-x64"
    check_native(folder / ("FlyPin.Save.exe" if windows else "FlyPin.Save"), rid)
    suffix, expected = NODE[rid]
    archive = archives / ("node-v22.22.2-" + suffix)
    if digest(archive) != expected:
        raise ValueError(f"Node archive checksum mismatch: {archive}")
    name = "node.exe" if windows else "node"
    directory = archive.name.split(".zip" if windows else ".tar.")[0]
    paths = {"node.exe" if windows else "bin/node": "bin/" + name,
             "LICENSE": "licenses/Node-LICENSE.txt"}
    root = Path(__file__).resolve().parents[2]
    with tempfile.TemporaryDirectory(dir=folder) as tmp:
        work = Path(tmp)
        with (zipfile.ZipFile(archive) if windows else tarfile.open(archive)) as package:
            for member, destination in paths.items():
                key = f"{directory}/{member}"
                target = work / destination
                target.parent.mkdir(parents=True, exist_ok=True)
                with (package.open(key) if windows else package.extractfile(key)) as src, target.open("xb") as out:
                    shutil.copyfileobj(src, out)
        node = work / "bin" / name
        node.chmod(0o755)
        check_native(node, rid)
        for file, expected in CORE.items():
            target = work / "ocr" / file
            target.parent.mkdir(exist_ok=True, parents=True)
            shutil.copyfile(assets / file, target)
            if digest(target) != expected:
                raise ValueError(f"OCR component checksum mismatch: {file}")
        shutil.copyfile(root / "runtime/ocr.cjs", work / "ocr/ocr.cjs")
        shutil.copyfile(root / "third-party/OCR-LICENSE.txt", work / "licenses/OCR-LICENSE.txt")
        paths = sorted(p for p in work.rglob("*") if p.is_file())
        listing = "".join(f"{digest(p)}  {p.relative_to(work).as_posix()}\n" for p in paths)
        (work / "licenses/ocr.sha256").write_bytes(listing.encode())
        shutil.copytree(work, folder / "env", dirs_exist_ok=True)
        inventory(folder, rid)
    print("PASS", rid, archive.name, len(paths), "OCR files", digest(folder / "env/licenses/ocr.sha256"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("rid", choices=NODE)
    parser.add_argument("archives", type=Path)
    parser.add_argument("--assets", type=Path, default=Path(__file__).resolve().parents[2] / "env/ocr")
    options = parser.parse_args()
    stage(options.folder.resolve(strict=True), options.rid, options.archives, options.assets)

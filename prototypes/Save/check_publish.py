"""Inspect a self-contained desktop prototype without executing foreign binaries."""
import hashlib
import json
from pathlib import Path
import struct
import sys


def check_native(path, rid):
    with path.open("rb") as stream:
        block = stream.read(4096)
        if rid == "win-x64":
            assert block[:2] == b"MZ", path
            stream.seek(struct.unpack_from("<I", block, 60)[0])
            assert stream.read(6) == b"PE\0\0\x64\x86", path
        elif rid == "linux-x64":
            assert block[:6] == b"\x7fELF\x02\x01" and block[18:20] == b"\x3e\0", path
        else:
            cpu = {"osx-x64": 0x1000007, "osx-arm64": 0x100000C}[rid]
            magic = struct.unpack_from(">I", block)[0]
            if magic in (0xCAFEBABE, 0xCAFEBABF):
                count = struct.unpack_from(">I", block, 4)[0]
                assert 0 < count <= 32, path
                fmt = ">IIIII" if magic == 0xCAFEBABE else ">IIQQII"
                slices = [struct.unpack_from(fmt, block, 8+i*struct.calcsize(fmt)) for i in range(count)]
                match = [arch for arch in slices if arch[0] == cpu]
                assert len(match) == 1, path
                stream.seek(match[0][2])
                block = stream.read(8)
            assert struct.unpack_from("<II", block) == (0xFEEDFACF, cpu), path


def inspect(folder, rid):
    base = "FlyPin.Save"
    deps = json.loads((folder / (base+".deps.json")).read_text(encoding="utf-8-sig"))
    target = deps["runtimeTarget"]["name"]
    assert target.endswith("/"+rid) and target in deps["targets"], target
    for name in (base, "FlyPin.Core", "Avalonia.Base", "System.Private.CoreLib", "SkiaSharp", "HarfBuzzSharp"):
        assert (folder / (name+".dll")).stat().st_size > 0, name
    suffix = {"win":".dll", "linux":".so", "osx":".dylib"}[rid.split("-")[0]]
    prefix = "" if rid.startswith("win") else "lib"
    check_native(folder / (base + (".exe" if rid.startswith("win") else "")), rid)
    libraries = [prefix + lib for lib in ("coreclr", "hostfxr", "hostpolicy")]
    libraries.extend(["libSkiaSharp","libHarfBuzzSharp"])
    if rid.startswith("osx"):
        libraries.append("libAvaloniaNative")
    for lib in libraries:
        check_native(folder / (lib+suffix), rid)
    sizes = []
    tree = hashlib.sha256()
    for path in sorted(folder.rglob("*"), key=lambda file: file.relative_to(folder).as_posix()):
        if not path.is_file():
            continue
        size = path.stat().st_size
        sizes.append(size)
        with path.open("rb") as stream:
            digest = hashlib.sha256()
            for chunk in iter(lambda: stream.read(1024*1024), b""):
                digest.update(chunk)
        tree.update(path.relative_to(folder).as_posix().encode("utf8")+b"\0"+digest.digest())
    print("PASS", rid, len(sizes), sum(sizes), tree.hexdigest())


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Run with assertions enabled")
    inspect(Path(sys.argv[1]), sys.argv[2])

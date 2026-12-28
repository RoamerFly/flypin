"""Check Mac package permissions on a Unix filesystem, without launching any staged code."""
import argparse
from pathlib import Path
import stat
import tempfile
from zipfile import ZipFile

import build_macos as mac
from mac_distribution import inspect_zip
from package_notices import require


def reject(action, reason):
    try:
        action()
    except ValueError as exc:
        require(reason in str(exc), str(exc))
        return
    raise RuntimeError("Expected rejection: " + reason)


def check(stage, rid):
    source = stage / "Contents/MacOS"
    mac.check_components(source)
    mac.check_runtime(stage / "host", "FlyPin.Host")
    with tempfile.TemporaryDirectory(prefix="flypin-mac-") as temp:
        root = Path(temp)
        app = root / "FlyPin.app"
        binary = app / "Contents/MacOS"
        # Model ZIP extraction without modes. Only use small local samples, not an app.
        for original, target, tools in ((source, binary, mac.APP_TOOLS),
                                        (stage / "host", root / "host", mac.HOST_TOOLS)):
            mac.check_native(original / "createdump", rid)
            with (original / "createdump").open("rb") as stream:
                header = stream.read(4096)
            for name in tools:
                path = target / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(header)
                path.chmod(0o644)
            mac.restore_executables(target, tools)
            for name in tools:
                require(stat.S_IMODE((target / name).stat().st_mode) == 0o755, "Wrong mode: " + name)

        recorder = binary / "env/recorder"
        for name in ("FlyPin.Recording.dll", "FlyPin.Recording.runtimeconfig.json",
                     "System.Private.CoreLib.dll", "libcoreclr.dylib", "libhostfxr.dylib"):
            with (source / "env/recorder" / name).open("rb") as stream:
                (recorder / name).write_bytes(stream.read(4096))
        reject(lambda: mac.check_runtime(recorder, "FlyPin.Recording"), "libhostpolicy.dylib")

        expected = mac.tree(app)
        archive = root / "sample.zip"

        def pack():
            with ZipFile(archive, "w") as package:
                for name in expected:
                    package.write(app / name, "FlyPin.app/" + name)
            inspect_zip(archive, expected)

        pack()
        with ZipFile(archive, "a") as package:
            package.writestr("__MACOSX/._FlyPin.app", b"metadata")
        reject(lambda: inspect_zip(archive, expected), "Unexpected ZIP file")
        (recorder / "createdump").chmod(0o644)
        reject(pack, "Missing ZIP execute permission: FlyPin.app/Contents/MacOS/env/recorder/createdump")
        print("PASS", rid, "offline runtime paths, app + host modes, ZIP permission and metadata checks")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stages", type=Path, help="Parent of osx-arm64 and osx-x64 input directories")
    args = parser.parse_args()
    require(__debug__, "Run with assertions enabled")
    for architecture in mac.ENCODERS:
        check(args.stages / architecture, architecture)

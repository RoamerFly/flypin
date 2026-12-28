"""Check failure paths of the two unsigned macOS build inputs without launching them."""
import argparse
import json
import plistlib
import shutil
import tempfile
from pathlib import Path

from build_macos import ENCODERS, PROGRAMS, check_native, digest, validate, verify


def rejects(action, description):
    try:
        action()
    except (ValueError, AssertionError) as error:
        print("PASS rejected", description, str(error)[:90])
        return
    raise AssertionError("Unexpectedly accepted " + description)


def check(stage, other, rid, tmp):
    expected = digest(stage / "stage.json")
    assert validate(stage, expected) == rid
    rejects(lambda: validate(stage, "0"*64), "wrong stage digest")
    plist = plistlib.loads((stage / "Contents/Info.plist").read_bytes())
    assert plist["CFBundleExecutable"] == PROGRAMS[0]
    assert plist["NSCameraUsageDescription"] and plist["NSMicrophoneUsageDescription"]
    binary = stage / "Contents/MacOS"
    inventory = json.loads((binary / "env/notices/inventory.json").read_bytes())
    assert inventory["rid"] == rid and inventory["ocr"]["files"]
    recorder = json.loads((binary / "env/notices" / inventory["recorder"]["inventory"]).read_bytes())
    assert recorder["rid"] == rid
    verify(binary / "env/bin/ffmpeg", ENCODERS[rid][3])
    for program in PROGRAMS:
        foreign = other / "Contents/MacOS" / program
        rejects(lambda: check_native(foreign, rid), f"other CPU {program}")
    if (stage / "host").exists():
        assert (other / "host").is_dir()
        for program in ("FlyPin.Host", "libhostfxr.dylib", "libcoreclr.dylib", "libhostpolicy.dylib"):
            rejects(lambda: check_native(other / "host" / program, rid), f"other CPU host/{program}")
    copy = tmp / rid
    shutil.copytree(stage, copy)
    encoder = copy / "Contents/MacOS/env/bin/ffmpeg"
    encoder.unlink()
    rejects(lambda: validate(copy, expected), "missing encoder")
    shutil.copyfile(other / "Contents/MacOS/env/bin/ffmpeg", encoder)
    rejects(lambda: validate(copy, expected), "swapped encoder")
    print("PASS staged package regression", rid)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions are required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="Parent of osx-arm64 and osx-x64 stage directories")
    root = parser.parse_args().root
    for rid in ENCODERS:
        other, = set(ENCODERS) - {rid}
        with tempfile.TemporaryDirectory() as tmp:
            check(root/rid, root/other, rid, Path(tmp))

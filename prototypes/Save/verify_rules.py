"""Validate the opt-in Linux desktop adapters from the publish directory."""
from pathlib import Path
import json
import sys
import zipfile


def check(root):
    source = Path(__file__).resolve().parent / "wayland"
    desktop = root / "env" / "desktop"
    for name in ("README.md", "flypin.kwinrule"):
        assert (desktop / name).read_bytes() == (source / name).read_bytes(), name
    with zipfile.ZipFile(desktop / "pin-above@flypin.zip") as archive:
        assert sorted(archive.namelist()) == ["extension.js", "fullscreen.js", "metadata.json", "recording.js", "scroll.js"]
        assert archive.testzip() is None
        for name in archive.namelist():
            assert archive.read(name) == (source / "pin-above@flypin" / name).read_bytes()
        metadata = json.loads(archive.read("metadata.json"))
        assert metadata["uuid"] == "pin-above@flypin"
        assert b"org.flypin.pin" in archive.read("extension.js")
    assert b"wmclass=org.flypin.pin" in (desktop / "flypin.kwinrule").read_bytes()
    print("PASS packaged GNOME extension, KDE rule and instructions")


if __name__ == "__main__":
    check(Path(sys.argv[1]))

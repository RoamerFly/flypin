"""Inspect the build plans and local app manifest without invoking compilers or packaging tools."""
import json
from pathlib import Path
import subprocess as sp
import sys
import tempfile

project = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(project / "scripts"))
sys.path.insert(0, str(project / "prototypes/Save"))
import candidate_inventory as inventory
import build_macos as mac


def check():
    version = "0.0.10"
    with tempfile.TemporaryDirectory(prefix="FlyPin 候选 ") as temp:
        root = Path(temp)
        output = root / "candidate"
        for rid, formats in inventory.packages(version).items():
            if sys.argv[1:] and rid not in sys.argv[1:]:
                continue
            cmd = [sys.executable, "-Bu", "-X", "utf8", project / "scripts/build_candidate.py",
                   "--version", version, "--output", output, "--rid", rid, "--dry-run"]
            expected = set(formats.values()) | inventory.auxiliary(rid, version)
            def plan(*opts):
                lines = sp.check_output([*cmd, *opts], encoding="utf-8", cwd=project).splitlines()
                meta = json.loads(lines[0])
                assert meta["target"] == rid and len(meta["commit"]) == 40
                assert str(output / (("kit-" if rid.startswith("osx-") and "--kit" not in opts else "") + rid)) in meta["command"]
                assert not output.exists()
                if rid != "win-x64":
                    assert len(lines) > 1 and any("PLAN " in s or s.startswith("+ ") for s in lines)
                return meta
            meta = plan("--cache", root / "local cache", "--assets", root / "offline")
            if rid.startswith("osx-"):
                name = f"FlyPin-build-inputs-{version}-{rid}.zip"
                assert meta["products"] == [name]
                meta = plan("--kit", root / name)
            assert set(meta["products"]) == expected, meta
            assert not output.exists()
            print("PASS", rid, "planned products", len(expected))
        app = root / "FlyPin.app"
        binary = app / "Contents/MacOS"
        for name in ("env/ocr/ocr.cjs", *mac.PROGRAMS[1:], *("env/recorder/FlyPin." + n for n in mac.HELPERS)):
            path = binary / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"sample")
        mac.write_component_manifest(app, "osx-arm64")
        manifest = json.loads((binary / "env/runtime-manifest.json").read_bytes())
        assert manifest["rid"] == "osx-arm64" and len(manifest["files"]) == 7
        assert all(entry["bytes"] == 6 for entry in manifest["files"])
        print("PASS local app scan manifest for unsigned assembly")


if __name__ == "__main__":
    if not __debug__:
        sys.exit("Run with assertions enabled")
    check()

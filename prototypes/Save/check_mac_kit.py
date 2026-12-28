"""Test trusted internal build kits in a disposable directory, without invoking Apple tools."""
import argparse
import hashlib
import json
import plistlib
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unicodedata
import zipfile


def require(condition, reason):
    if not condition:
        raise RuntimeError(reason)


def check(archive, expected, rid):
    with archive.open("rb") as stream:
        require(hashlib.file_digest(stream, "sha256").hexdigest() == expected, "Wrong kit digest")
    with tempfile.TemporaryDirectory(prefix="FlyPin 离线 ") as tmp:
        root = Path(tmp)
        with zipfile.ZipFile(archive) as z:
            names = [unicodedata.normalize("NFD", p).casefold() for p in z.namelist()]
            require(len(names) == len(set(names)), "Case or normalization collision")
            z.extractall(root)
        stage = root / "stage"
        contents = stage / "Contents"
        binary = contents / "MacOS"
        listing = stage / "stage.json"
        manifest = json.loads(listing.read_bytes())
        require(manifest["rid"] == rid and (contents / "Resources").is_dir(), "Wrong stage layout")
        expected_sha = hashlib.sha256(listing.read_bytes()).hexdigest()
        require(expected_sha in (root / "README.txt").read_text(encoding="utf-8"), "Wrong instructions")

        def verify(label, message, mode="verify"):
            command = [sys.executable, "-E", "-X", "utf8", "-s", "-B", "prototypes/Save/mac_distribution.py",
                       mode, "stage", expected_sha]
            if mode == "build":
                command.append("local-output")
            result = subprocess.run(command, cwd=root, capture_output=True, encoding="utf-8", timeout=120)
            require((result.returncode == 0) == (label == "clean") and
                    message in result.stdout + result.stderr, label + ": " + result.stderr[-500:])
            require(not (root / "local-output").exists(), "Unexpected native output")
            print("PASS", rid, label, flush=True)

        verify("clean", "PASS offline inputs " + rid)
        other = "osx-arm64" if rid == "osx-x64" else "osx-x64"
        if "host" in manifest:
            host = stage / "host"
            require("FlyPin-managed" in (root / "README.txt").read_text(encoding="utf-8"), "No managed instructions")
            # Use preassembled Contents only, without imitating signing or Apple helpers.
            app = root / "input/FlyPin.app"
            shutil.copytree(contents, app / "Contents")
            run = """import sys
from pathlib import Path
sys.path.insert(0, 'prototypes/Save')
from mac_distribution import managed_layout, identity
rid = sys.argv[1]
managed_layout(Path('stage'), Path('input/FlyPin.app'), Path('test/FlyPin-managed'),
               rid, identity(Path('stage/Contents'), rid))"""
            subprocess.run([sys.executable, "-I", "-B", "-c", run, rid], cwd=root, check=True, timeout=120)
            installed = root / "test/FlyPin-managed"
            require({p.name for p in installed.iterdir()} == {"FlyPin.app", "host", "incoming"} and
                    not any((installed / "incoming").iterdir()), "Managed install layout")
            require(not (installed / "FlyPin.app/host").exists(), "Host inside app")
            for name, files in (("host", manifest["host"]), ("FlyPin.app/Contents", manifest["files"])):
                for rel, sha in files.items():
                    with (installed / name / rel).open("rb") as stream:
                        require(hashlib.file_digest(stream, "sha256").hexdigest() == sha, "Managed file changed")
            print("PASS", rid, "managed copy verified", flush=True)
            updates = host / "FlyPin.Updates.dll"
            updates.rename(root / "hidden-updates")
            verify("reject incomplete host", "Staged host changed")
            (root / "hidden-updates").rename(updates)
            (host / "data").mkdir()
            verify("reject host user folder", "Unexpected host directory")
            (host / "data").rmdir()
            deps = host / "FlyPin.Host.deps.json"
            original = deps.read_bytes()
            version = plistlib.loads((contents / "Info.plist").read_bytes())["CFBundleVersion"]
            for key, value, error in [(rid, other, "Host architecture mismatch"),
                                      ("FlyPin.Updates/" + version, "FlyPin.Updates/99.0.0", "Host version mismatch")]:
                deps.write_bytes(original.replace(key.encode(), value.encode()))
                manifest["host"][deps.name] = hashlib.sha256(deps.read_bytes()).hexdigest()
                listing.write_bytes(json.dumps(manifest).encode())
                expected_sha = hashlib.sha256(listing.read_bytes()).hexdigest()
                verify("reject " + error, error)
            deps.write_bytes(original)
            manifest["host"][deps.name] = hashlib.sha256(original).hexdigest()
            listing.write_bytes(json.dumps(manifest).encode())
            expected_sha = hashlib.sha256(listing.read_bytes()).hexdigest()
        if sys.platform != "darwin":
            verify("reject foreign host", "matching Mac", "build")
        signer = root / "prototypes/Save/mac_signing.py"
        if signer.exists():
            original = signer.read_bytes()
            signer.write_bytes(original + b"\n# changed")
            verify("reject altered signing rules", "Native build inputs changed")
            signer.write_bytes(original)
        helper = root / "prototypes/Recording/mac_camera.m"
        source = helper.read_bytes()
        helper.write_bytes(source + b"// changed")
        verify("reject altered camera", "Native build inputs changed")
        helper.write_bytes(source)
        ffmpeg = binary / "env/bin/ffmpeg"
        ffmpeg.rename(root / "hidden-encoder")
        verify("reject missing encoder", "Staged files changed")
        (root / "hidden-encoder").rename(ffmpeg)
        for folder in ("temp", "data"):
            location = binary / "env" / folder
            location.mkdir()
            verify("reject local " + folder, "Unexpected local" if folder == "temp" else "Local data in app")
            location.rmdir()

        # Regenerate the trusted fixture listing to test independent metadata checks.
        def replace(path, data):
            nonlocal expected_sha
            path.write_bytes(data)
            manifest["files"][path.relative_to(contents).as_posix()] = hashlib.sha256(data).hexdigest()
            listing.write_bytes(json.dumps(manifest).encode())
            expected_sha = hashlib.sha256(listing.read_bytes()).hexdigest()

        plist = contents / "Info.plist"
        info = plistlib.loads(plist.read_bytes())
        info["CFBundleVersion"] = info["CFBundleShortVersionString"] = "99.0.0"
        original = plist.read_bytes()
        replace(plist, plistlib.dumps(info))
        verify("reject inconsistent version", "Host version mismatch" if "host" in manifest else "Bundle and runtime version")
        replace(plist, original)
        recorder = binary / "env/recorder/FlyPin.Recording.deps.json"
        replace(recorder, recorder.read_bytes().replace(rid.encode(), other.encode()))
        verify("reject mixed runtime", "Mismatched .NET runtime")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("sha256")
    parser.add_argument("rid", choices=("osx-x64", "osx-arm64"))
    args = parser.parse_args()
    check(args.archive, args.sha256, args.rid)

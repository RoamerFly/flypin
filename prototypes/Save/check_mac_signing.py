"""Audit signing plans with staged binaries; never invoke a signer or run a staged app."""
import argparse
import plistlib
import shutil
import tempfile
from unittest.mock import patch
import subprocess
from pathlib import Path

from build_macos import validate
from mac_signing import APP, JIT, AUDIO, CAMERA, DeveloperID, Item, plan
from package_notices import require
from stage_ocr import digest


def reject(action, reason):
    try:
        action()
    except ValueError as exc:
        require(reason in str(exc), str(exc))
        return
    raise RuntimeError("Expected rejection: " + reason)


def check(stage):
    rid = validate(stage, digest(stage / "stage.json"))
    cert = "a" * 40
    team = "A12BC34D56"
    for fingerprint, group, reason in [
        ("-", team, "fingerprint"), (None, team, "fingerprint"), (cert, None, "team"),
        (cert, "abc", "team"), (cert, "123456789!", "team")
    ]:
        reject(lambda: DeveloperID(fingerprint, group), reason)
    signer = DeveloperID(cert, team)
    host = plan(stage / "host", rid, host=True)
    require([item.path.name for item in host if item.rights] == ["FlyPin.Host"], "Host permissions")
    with tempfile.TemporaryDirectory(prefix="FlyPin signing plan ") as temp:
        root = Path(temp)
        app = root / "FlyPin.app"
        shutil.copytree(stage / "Contents", app / "Contents")
        reject(lambda: plan(app, rid), "Incomplete executable set")
        binary = app / "Contents/MacOS"
        recorder = binary / "env/recorder"
        # Test-only Mach-O headers for helper names. Never execute these samples.
        with (recorder / "createdump").open("rb") as stream:
            header = stream.read(4096)
        for helper in ("Capture", "Microphone", "Camera"):
            (recorder / ("FlyPin." + helper)).write_bytes(header)
        unexpected = binary / "unexpected"
        unexpected.write_bytes(header)
        reject(lambda: plan(app, rid), "Unknown native executable")
        unexpected.unlink()
        items = plan(app, rid)
        require(items[-1].bundle and items[-1].path == app and items[-1].identifier == APP, "Signing order")
        require(all(not item.bundle and item.path.name != "FlyPin.Save" for item in items[:-1]), "Main signed twice")
        expected = {"FlyPin.app": (JIT, CAMERA, AUDIO), "FlyPin.Camera": (CAMERA,),
                    "FlyPin.Microphone": (AUDIO,), "FlyPin.Recording": (JIT,), "node": (JIT,),
                    "FlyPin.Host": (JIT,)}
        image = Item(root / "FlyPin.dmg", APP + ".disk-image", image=True)
        for item in [*host, *items, image]:
            require(item.rights == expected.get(item.path.name, ()), "Unexpected permissions")
            command = signer.command(item, root)
            require(command[-1] == str(item.path) and "--timestamp" in command and
                    "--deep" not in command and command[command.index("--sign")+1] == cert, "Signer command")
            require(("runtime" in command) != item.image and ("--identifier" in command) != item.bundle,
                    "Hardened runtime or identifier")
            require(("--entitlements" in command) == bool(item.rights), "Unexpected entitlements file")
            if item.rights:
                path = Path(command[command.index("--entitlements")+1])
                require(plistlib.loads(path.read_bytes()) == dict.fromkeys(item.rights, True), "Entitlements")
        # Exercise the orchestration with isolated command spies only.
        with patch("mac_signing.sys.platform", "darwin"), patch("mac_signing.subprocess.run") as run, \
                patch("mac_signing.subprocess.check_output") as display:
            display.return_value = plistlib.dumps({JIT: True})
            reject(lambda: signer.verify(items[-1]), "Signed entitlements differ")
            calls = [call.args[0] for call in run.call_args_list]
            require(len(calls) == 2 and "--deep" in calls[0] and "--strict" in calls[0] and
                    any(team in arg and APP in arg for arg in calls[1] if isinstance(arg, str)), "Trust requirement")
            run.reset_mock()
            run.side_effect = subprocess.CalledProcessError(1, "test failure")
            try:
                signer.sign(items)
            except subprocess.CalledProcessError:
                require(run.call_count == 1, "Signing continued after rejection")
            else:
                raise RuntimeError("Ignored signing failure")
        print("PASS command simulation rejected entitlement mismatch and stopped at first failure")
        print("PASS", rid, "signing plan only", len(items), "app items,", len(host), "host items, DMG")
        print("PASS missing helpers, unclassified executable, invalid identities, permissions, signing order")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("stage", type=Path)
    args = parser.parse_args()
    require(__debug__, "Run with assertions enabled")
    check(args.stage)

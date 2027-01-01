"""Offline tests for explicit notary consent, receipt handling and packaging order. No Apple calls."""
from contextlib import ExitStack
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from types import SimpleNamespace
from unittest.mock import Mock, patch
import uuid
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "prototypes/Save"))
import mac_distribution as dist
import mac_notary

RID, VERSION, TEAM = "osx-arm64", "1.2.3", "ABC0123456"
PROFILE = "example-local-profile"
TICKET = "Contents/CodeResources"


def denied(action):
    try:
        action()
    except ValueError:
        return
    raise AssertionError("Expected submission to be refused")


def plan():
    args = [sys.executable, "-B", ROOT / "scripts/build_candidate.py", "--plan", "--rid", RID,
            "--version", VERSION, "--kit", f"FlyPin-build-inputs-{VERSION}-{RID}.zip",
            "--team", TEAM, "--sign-identity", "1" * 40, "--kit-sha256", "2" * 64,
            "--output", ROOT / "artifacts/plan-notary", "--submit-to-apple", "--notary-profile", PROFILE]
    result = subprocess.run(args, cwd=ROOT, capture_output=True, encoding="utf-8", timeout=12)
    assert not result.returncode, result.stderr
    assert PROFILE not in result.stdout + result.stderr and "REDACTED" in result.stdout
    assert "PLAN ONLY" in result.stdout
    assert mac_notary.options("build", True, False, None) is None
    for values in ((True, False, PROFILE), (True, True, None), (False, True, PROFILE)):
        denied(lambda: mac_notary.options("build", *values))


def check(directory):
    stage = directory / "stage"
    final = directory / "target"
    (stage / "host").mkdir(parents=True)
    (stage / "stage.json").write_text(json.dumps({"team": TEAM}))
    signer = Mock(team=TEAM)
    session = mac_notary.options("build", signer, True, PROFILE)
    ticket = b"test-ticket"
    received = []
    image = None

    def assemble(args, app):
        (app / "Contents/MacOS").mkdir(parents=True)
        (app / "Contents/MacOS/FlyPin.Save").write_bytes(b"test")
        (app / "Contents/MacOS/FlyPin.Save").chmod(0o755)

    def layout(stage, app, managed, *args):
        shutil.copytree(app, managed / "FlyPin.app")
        (managed / "incoming").mkdir()
        (managed / "host").mkdir()
        (managed / "host/FlyPin.Host").write_bytes(b"host")
        (managed / "host/FlyPin.Host").chmod(0o755)

    def native(cmd, **kwargs):
        nonlocal image
        tool = Path(cmd[0]).name
        if tool == "ditto" and cmd[1] == "-c":
            base = Path(cmd[-2])
            with ZipFile(cmd[-1], "x") as z:
                for f in base.rglob("*"):
                    if f.is_file():
                        z.write(f, f.relative_to(base.parent))
        elif tool == "ditto" and cmd[1] == "-x":
            with ZipFile(cmd[-2]) as z:
                z.extractall(cmd[-1])
        elif tool == "xcrun" and cmd[1:3] == ["notarytool", "submit"]:
            assert cmd[cmd.index("--keychain-profile") + 1] == PROFILE
            source = Path(cmd[3])
            if not received:
                with ZipFile(source) as z:
                    assert z.read("FlyPin-managed/host/FlyPin.Host") == b"host"
                    assert z.read("FlyPin-managed/FlyPin.app/Contents/MacOS/FlyPin.Save") == b"test"
            else:
                assert source.suffix == ".dmg" and source.read_bytes() == b"image"
            received.append(source.suffix)
            return SimpleNamespace(stdout=json.dumps({"id": str(uuid.uuid4()), "status": "Accepted"}), returncode=0)
        elif tool == "xcrun" and cmd[1] == "stapler":
            target = Path(cmd[-1])
            file = target / TICKET if target.suffix == ".app" else target
            if cmd[2] == "staple":
                file.write_bytes(ticket)
            else:
                assert cmd[2] == "validate" and file.read_bytes() == ticket
        elif tool == "hdiutil" and cmd[1] == "create":
            image = Path(cmd[cmd.index("-srcfolder") + 1]) / "FlyPin.app"
            assert (image / TICKET).read_bytes() == ticket
            cmd[-1].write_bytes(b"image")
        elif tool == "hdiutil" and cmd[1] == "attach":
            shutil.copytree(image, cmd[-2] / "FlyPin.app")
        elif tool == "hdiutil" and cmd[1] == "detach":
            shutil.rmtree(cmd[-1] / "FlyPin.app")
        elif tool == "hdiutil" and cmd[1] == "verify":
            assert cmd[-1].read_bytes() == ticket
        else:
            raise AssertionError(tool)

    def inspect(app, rid, version, expected):
        assert (app / TICKET).read_bytes() == ticket and dist.mac.tree(app) == expected

    with ExitStack() as stack:
        fake = stack.enter_context(patch.object(subprocess, "run", side_effect=native))
        stack.enter_context(patch.object(sys, "platform", "darwin"))
        stack.enter_context(patch.object(dist.platform, "machine", return_value="arm64"))
        stack.enter_context(patch.object(Path, "symlink_to"))
        stack.enter_context(patch.object(dist.os, "readlink", return_value="/Applications"))
        stack.enter_context(patch.multiple(dist, preflight=lambda *_: (RID, VERSION),
                                          managed_layout=layout, inspect_app=inspect))
        stack.enter_context(patch.multiple(dist.mac, assemble=assemble, sign_with_manifest=Mock()))
        stack.enter_context(patch.multiple(dist.signing, plan=lambda *a, **kw: [1],
                                          APP_TOOLS={"FlyPin.Save"}, HOST_TOOLS={"FlyPin.Host"}))
        dist.build(stage, "synthetic", final, signer, session)
        assert received == [".zip", ".dmg"]
        report = (final / "notarization.json").read_text()
        receipt = json.loads(report)
        assert PROFILE not in report and len(receipt["submissions"]) == 2
        assert receipt["sumsSHA256"] == dist.digest(final / "SHA256SUMS.txt")
        for line in (final / "SHA256SUMS.txt").read_text().splitlines():
            sha, name = line.split("  ")
            assert sha == dist.digest(final / name)
            if name.endswith(".zip"):
                with ZipFile(final / name) as z:
                    prefix = "FlyPin-managed/" if name.endswith("-managed.zip") else ""
                    assert z.read(prefix + "FlyPin.app/" + TICKET) == ticket
        fake.side_effect = None
        fake.return_value = SimpleNamespace(returncode=0, stdout=json.dumps(
            {"id": str(uuid.uuid4()), "status": "Invalid"}))
        rejected = mac_notary.Notary(PROFILE)
        denied(lambda: rejected.submit(final / "SHA256SUMS.txt", "managed-code"))
        assert not rejected.submissions


if __name__ == "__main__":
    if not __debug__ or sys.platform == "win32":
        sys.exit("Run with Python 3.11+ on a POSIX scratch directory to preserve executable permissions")
    print("SIMULATION ONLY. Local fake tools and receipts. No signing, credentials, network or Apple submission.", flush=True)
    plan()
    with tempfile.TemporaryDirectory() as tmp:
        check(Path(tmp))
    print("PASS simulated notary plan, explicit consent, rejection, signed host inclusion and ticket-before-hash order")

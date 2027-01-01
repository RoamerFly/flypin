"""Plan opt-in Windows / Mac signing. Never invoke a signer or read a certificate."""
import json
from pathlib import Path
import subprocess as sp
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from candidate_inventory import inventory

thumb = "A1" * 20
team = "ABC0123456"
digest = "7e" * 32
version = "0.0.11"
mac = "osx-arm64"
kit = f"FlyPin-build-inputs-{version}-{mac}.zip"


def plan(rid, *options, reject=False):
    result = sp.run([sys.executable, "-B", "-X", "utf8", ROOT / "scripts/build_candidate.py",
                     "--dry-run", "--output", ROOT / "artifacts/签名计划", "--version", version,
                     "--rid", rid, *options], cwd=ROOT, text=True, capture_output=True, encoding="utf8", timeout=12)
    if reject:
        assert result.returncode and "Build not registered:" in result.stderr, result
        return
    if result.returncode:
        raise RuntimeError(result.stderr)
    return json.loads(result.stdout.splitlines()[0])["command"], result.stdout


windows, _ = plan("win-x64", "--cache", ".", "--assets", ".", "--sign-identity", thumb)
assert windows[windows.index("-SignThumbprint") + 1] == thumb
command, log = plan(mac, "--kit", kit, "--team", team, "--sign-identity", thumb, "--kit-sha256", digest)
assert command[command.index("--sha256") + 1] == digest
assert "--sign-identity " + thumb in log and "--team " + team in log and "timestamp" in log
plan(mac, "--kit", kit, "--sign-identity", thumb, reject=True)
plan("linux-x64", "--sign-identity", thumb, reject=True)
plan("win-x64", "--sign-identity", "incorrect", reject=True)
with tempfile.TemporaryDirectory() as name:
    root = Path(name)
    folder = root / mac
    folder.mkdir()
    declaration = {"kind": "developer-id", "team": team, "fingerprint": thumb}
    (folder / "candidate.json").write_text(json.dumps(dict(
        schema=1, commit="9"*40, version=version, artifacts=[], rid=mac, signingRequest=declaration)))
    record = inventory(root, version, "9"*40)
    assert record["signatures"] == "not_checked"
    assert record["targets"][mac]["signingRequest"] == declaration
    assert mac in record["missingTargets"]
print("PASS Windows and macOS signing argument plans, rejection of incomplete or invalid parameters.")
print("PASS request retained in inventory without counting it as certificate verification.")

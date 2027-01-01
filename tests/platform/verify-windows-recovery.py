"""Test recovery dialog re-entry on a private Windows desktop. Requires pywin32."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import runpy
import site
import subprocess
import time
import zipfile

root = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument("--mode", choices=("both", "key", "ipc", "quick"), default="both")
parser.add_argument("--evidence", default="win-dialog50")
args = parser.parse_args()
if os.name != "nt" or not args.evidence.replace("-", "").isalnum():
    raise ValueError("Requires Windows and a single evidence name")
site.addsitedir(str(root / "artifacts/station-lib"))
run_windows = runpy.run_path(str(root / "tests/check-pin-session.py"))["run_windows"]
out = root / "artifacts/verification/win-dialog50"
if args.evidence != "win-dialog50":
    out /= args.evidence
out.mkdir(parents=True)
runner = out / "RecoveryDialogTest.exe"
fx = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319"
subprocess.run([fx / "csc.exe", "/nologo", "/codepage:65001", "/platform:x64", "/out:" + str(runner),
                *["/r:" + str(fx / "WPF" / (name + ".dll"))
                  for name in ("WindowsBase", "UIAutomationClient", "UIAutomationTypes")],
                Path(__file__).with_name("RecoveryDialogTest.cs")], check=True)

bundle = root / "artifacts/candidate-0.0.14/win-x64"
info = json.loads((bundle / "candidate.json").read_bytes())
item = next(e for e in info["artifacts"] if e["path"].endswith("portable.zip"))
target = out / "验收 便携版"
target.mkdir()
with (bundle / item["path"]).open("rb") as stream:
    if hashlib.file_digest(stream, "sha256").hexdigest() != item["sha256"]:
        raise ValueError("Portable ZIP digest mismatch")
    stream.seek(0)
    with zipfile.ZipFile(stream) as archive:
        archive.extractall(target)
data = target / "env/data"
data.mkdir(parents=True)
if args.mode == "quick":
    sample = target / "sample.png"
    sample.write_bytes((root / "assets/flypin.png").read_bytes())
    marker = data / "quick-save.json"
    marker.write_text(json.dumps(dict(Folder=str(sample), Template="retry.png", Overwrite=False, Notify=True)),
                      encoding="utf-8")
    (data / "close-to-tray").write_bytes(b"0")
else:
    marker = data / ".profile-import/applying"
    marker.parent.mkdir()
    marker.write_bytes(b"invalid-recovery-id")
    sample = data / "sample.txt"
    sample.write_text("临时测试资料", encoding="utf-8")
(data / "global-f1").write_bytes(b"0")


def snapshot():
    return [(f.read_bytes(), f.stat().st_ino, f.stat().st_mtime_ns) for f in (marker, sample)]


before = snapshot()
env = {k: v for k, v in os.environ.items() if not k.startswith("FLYPIN_")}
for key in ("APPDATA", "LOCALAPPDATA", "TEMP", "TMP"):
    p = out / key
    p.mkdir()
    env[key] = str(p)
log = out / "recovery.log"
start = time.monotonic()
try:
    code = run_windows([runner, target / "FlyPin.exe", log, args.mode], env, out)
finally:
    if log.exists():
        print(log.read_text(encoding="utf-8"))
result = dict(commit=info["commit"], archive=item, mode=args.mode, exit=code,
              seconds=round(time.monotonic() - start, 3), fixtures_unchanged=snapshot() == before)
(out / "result.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
print(result)
if not result["fixtures_unchanged"] or code:
    raise SystemExit(1)

"""Run CopyPreview by reflection against the original Windows package or only failed cases against a fix."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import runpy
import shutil
import site
import subprocess
import zipfile

root = Path(__file__).resolve().parents[2]
parser = argparse.ArgumentParser()
parser.add_argument("--fix", type=Path, help="patched FlyPin.Save.dll, tested with the original package dependencies")
args = parser.parse_args()
site.addsitedir(str(root / "artifacts/station-lib"))
run = runpy.run_path(str(root / "tests/check-pin-session.py"))["run_windows"]
area = root / "artifacts/verification/color50"
folder = area / ("fix" if args.fix else "baseline")
folder.mkdir(parents=True)
sdk = root / "artifacts/sdk10"
host = sdk / "dotnet.exe"
ref, = (sdk / "packs/Microsoft.NETCore.App.Ref").glob("*/ref/net10.0")
csc, = (sdk / "sdk").glob("*/Roslyn/bincore/csc.dll")
package = root / "artifacts/candidate-0.0.14/win-x64"
info = json.loads((package / "candidate.json").read_bytes())
item = next(e for e in info["artifacts"] if e["path"].endswith("portable.zip"))
with (package / item["path"]).open("rb") as stream:
    if hashlib.file_digest(stream, "sha256").hexdigest() != item["sha256"]:
        raise ValueError("ZIP mismatch")
    stream.seek(0)
    with zipfile.ZipFile(stream) as archive:
        for member in archive.namelist():
            if "/" not in member and member.endswith(".dll") and member.startswith(
                ("FlyPin.", "Avalonia", "SkiaSharp", "lib", "HarfBuzzSharp", "MicroCom", "av_", "zxing")
            ):
                archive.extract(member, folder)
editor = folder / "FlyPin.Save.dll"
if args.fix:
    prior = json.loads((area / "baseline/results.json").read_bytes())
    tests = [row["name"] for row in prior if row["errors"]]
    if not tests:
        raise ValueError("Baseline has no failed cases")
    shutil.copyfile(args.fix.resolve(strict=True), editor)
else:
    tests = [f"{fmt}-{alpha}" for fmt in ["Bgra8888", "Rgba8888"] for alpha in ["Premul", "Unpremul"]]
env = {k: v for k, v in os.environ.items() if not k.startswith("FLYPIN_")}
for key in ("TEMP", "TMP", "APPDATA", "LOCALAPPDATA", "DOTNET_CLI_HOME"):
    env[key] = str(folder)
env.update(DOTNET_CLI_TELEMETRY_OPTOUT="1", DOTNET_NOLOGO="1")
runtime = dict(runtimeOptions=dict(tfm="net10.0", framework=dict(name="Microsoft.NETCore.App", version="10.0.0")))
(folder / "PreviewPixels.runtimeconfig.json").write_text(json.dumps(runtime), encoding="utf-8")
refs = [*ref.glob("*.dll"), *folder.glob("Avalonia*.dll"), folder / "SkiaSharp.dll"]
rsp = folder / "compile.rsp"
rsp.write_text("".join('/r:"' + str(p) + '"\n' for p in refs), encoding="utf-8-sig")
runner = folder / "PreviewPixels.dll"
subprocess.run([host, csc, "/nologo", "/nostdlib+", "@" + str(rsp), "/out:" + str(runner),
                Path(__file__).with_name("PreviewPixels.cs")], cwd=folder, env=env, check=True)
result = folder / "results.json"
code = run([host, runner, result, *tests], env, folder)
meta = dict(archive=item, assembly=hashlib.sha256(editor.read_bytes()).hexdigest(), tests=tests, exit=code)
(folder / "run.json").write_text(json.dumps(meta, indent=2), encoding="utf-8")
if not result.is_file():
    raise RuntimeError(f"Test exited {code} before writing results")
for row in json.loads(result.read_bytes()):
    print(row["name"], row["errors"], "of", len(row["comparisons"]), "pixels differ")
raise SystemExit(code)

"""Run normal file-association launches on a private Windows desktop. Disposable copies only."""
import argparse
import os
from pathlib import Path
import runpy
import shutil
import sys
from PIL import Image

tests = Path(__file__).resolve().parent
run_windows = runpy.run_path(str(tests / "check-pin-session.py"))["run_windows"]
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("exe", type=Path)
parser.add_argument("output", type=Path)
parser.add_argument("--host", type=Path)
args = parser.parse_args()
exe, output = args.exe.resolve(strict=True), args.output.resolve()
target = (tests.parent / "artifacts/verification").resolve(strict=True)
if (os.name != "nt" or not exe.is_relative_to(target) or not output.is_relative_to(target)
        or output.exists() or exe.name not in ("FlyPin.exe", "FlyPin.Save.exe")):
    raise ValueError("Use an isolated application copy and a fresh output in artifacts/verification")
profile = exe.parent / "env/data"
if profile.exists() and (profile.is_symlink() or any(profile.iterdir())):
    raise ValueError("Isolated application profile required")
output.mkdir(parents=True)
profile.mkdir(parents=True, exist_ok=True)
with (profile / "close-to-tray").open("xb") as flag:
    flag.write(b"0")
for name, size, color in (("初稿 01.png", (813, 271), "teal"), ("示意图 02.png", (293, 586), "blue"),
                           ("下页 图三.PNG", (347, 347), "orange")):
    Image.new("RGB", size, color).save(output / name)
env = {k: v for k, v in os.environ.items() if not k.upper().startswith(("FLYPIN_", "DOTNET_", "COMPLUS_"))}
for key in ("APPDATA", "LOCALAPPDATA", "USERPROFILE", "HOME", "TEMP", "TMP"):
    folder = output / key
    folder.mkdir()
    env[key] = str(folder)
params = [shutil.which("pwsh"), "-NoProfile", "-NonInteractive", "-STA", "-File", tests / "desktop-documents.ps1",
          "-App", exe, "-Output", output]
if args.host:
    host = args.host.resolve(strict=True)
    if not host.is_relative_to(target) or host.name != "FlyPin.Host.exe":
        raise ValueError("Expected isolated host")
    params += ["-HostExe", host]
code = run_windows(params, env, output)
log = output / "documents.log"
if log.exists():
    print(log.read_text(encoding="utf-8"))
else:
    raise RuntimeError(f"Private desktop driver returned {code} without a report")
sys.exit(code)

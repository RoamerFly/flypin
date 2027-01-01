"""One isolated Windows check for the editor-copy workflow, with a synthetic frame."""
from pathlib import Path
import os
import runpy
import sys

run = runpy.run_path(str(Path(__file__).resolve().parents[1] / "check-pin-session.py"))["run_windows"]
program, output = map(lambda p: Path(p).resolve(), sys.argv[1:])
if output.exists():
    raise FileExistsError(output)
env = os.environ.copy()
for key in ("FLYPIN_PORTABLE_READY", "FLYPIN_BUNDLE_ROOT"):
    env.pop(key, None)
env.update(APPDATA=str(output.parent), LOCALAPPDATA=str(output.parent))
code = run([program, output], env, output.parent)
print((output / "result.txt").read_text(encoding="utf-8")[:1400])
raise SystemExit(code)

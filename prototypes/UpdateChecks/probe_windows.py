"""Run the Windows portable media checks in a temporary installation."""
import os
import site
import subprocess
import sys
from pathlib import Path

exe = Path(sys.argv[1]).resolve(strict=True)
output = exe.parent / "env" / "temp" / "switch-probe"
output.mkdir(exist_ok=False)
command = [exe, "--media-test", output]
if os.getenv("FLYPIN_SWITCH_TEST_DESKTOP") == "1":
    # The fixture creates a topmost synthetic scrolling chart for CopyFromScreen.
    code = subprocess.run(command, cwd=exe.parent, timeout=120, check=False).returncode
else:
    if os.getenv("FLYPIN_CHECK_PYTHON"):
        site.addsitedir(os.environ["FLYPIN_CHECK_PYTHON"])
    sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "Save"))
    from verify_place_undo import launch
    code = launch(command)
result = (output / "result.txt").read_text(encoding="utf-8-sig")
print(result)
if code or not result.startswith("PASS:"):
    raise SystemExit(1)

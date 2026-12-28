"""One isolated process per selected media case, reporting individual outcomes."""
import os
from pathlib import Path
import subprocess
import sys

if not (os.environ.get("GITHUB_ACTIONS") == "true" and os.environ.get("RUNNER_OS") == "Linux"):
    sys.exit("Use the private Linux runner")
app = Path(sys.argv[1]).resolve(strict=True)
out = Path("artifacts/media").resolve()
out.mkdir(parents=True, exist_ok=True)
cases = os.environ["MEDIA_CASES"].split()
if not cases or len(set(cases)) != len(cases) or not set(cases) <= {
    "x11", "scroll", "revoke", "record", "resize", "interrupt", "follow",
    "live", "liveend", "livehide", "liveclose", "livecancel",
}:
    sys.exit("Use the explicit, unique fixture names")
failed = []
for case in cases:
    path = out / f"{case}.log"
    args = ["/usr/bin/python3", "-Bu"]
    if case == "x11":
        args.extend(["prototypes/Save/verify_classic_x11.py", app, out/"x11-record"])
    else:
        args.extend(["prototypes/Save/verify_cast.py", app])
    with path.open("w") as stream:
        try:
            result = subprocess.run(args, env=dict(os.environ, FLYPIN_CAST_ONLY=case), stdout=stream,
                                    stderr=subprocess.STDOUT, timeout=190)
            rc = result.returncode
        except subprocess.TimeoutExpired:
            rc = 124
    lines = path.read_text(errors="replace").splitlines()
    if rc == 0 and any(s.startswith("PASS") for s in lines):
        print(f"::notice title=Media {case}::PASS", flush=True)
    else:
        failed.append(case)
        useful = [s.strip() for s in lines if "FlyPin." in s or "Exception" in s or
                  "Error" in s or "Assertion" in s or "failed" in s]
        msg = " / ".join((useful or lines)[:6])[:790].replace("%", "%25")
        print(f"::error title=Media {case}::exit {rc} {msg}", flush=True)
if failed:
    sys.exit(", ".join(failed))

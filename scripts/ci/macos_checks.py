"""Run the installed Mac programs with generated inputs, without requesting TCC access."""
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import traceback

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "prototypes/Save"))
import verify as image_checks


def main(products: Path, work: Path, evidence: Path):
    catalog = json.loads((products / "candidate.json").read_bytes())
    rid, version = catalog["rid"], catalog["version"]
    report = {
        "rid": rid, "version": version, "commit": catalog["commit"],
        "packages": {item["path"]: item["sha256"] for item in catalog["artifacts"]},
        "notRun": ["real screen, microphone and camera capture", "Finder installation",
                   "Developer ID and notarization", "team-bound host activation"],
        "checks": {},
    }
    results = report["checks"]
    for key in list(os.environ):
        if key.startswith("FLYPIN_"):
            del os.environ[key]

    def attempt(label, check):
        print("RUN", label)
        try:
            check()
            results[label] = "passed"
        except Exception:
            traceback.print_exc()
            results[label] = "failed"
        (evidence / "checks.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        print(results[label].upper(), label)

    def unpack(name, destination):
        subprocess.run(["/usr/bin/ditto", "-x", "-k", products / name, destination], check=True, timeout=120)

    def editor():
        unpack(f"FlyPin-{version}-{rid}.zip", work / "standalone")
        app = work / "standalone/FlyPin.app/Contents/MacOS/FlyPin.Save"
        test = work / "image test"
        test.mkdir()
        result = test / "测试 结果"
        try:
            # verify.run launches --smoke with a synthetic four-quadrant PNG.
            # window.png is rendered by Avalonia, without taking a desktop screenshot.
            image_checks.run(app, test)
        finally:
            for name in ("window.png", "result.txt", "failure.txt", "导出 目录/测试图片.jpg", "导出 目录/测试图片.png"):
                path = result / name
                if path.is_file():
                    shutil.copyfile(path, evidence / path.name)

    def helpers():
        folder = work / "standalone/FlyPin.app/Contents/MacOS/env/recorder"
        for name in ("Capture", "Microphone", "Camera"):
            helper = folder / ("FlyPin." + name)
            # argc == 3 reaches each program's usage error before enumeration,
            # authorization or capture. A loader failure has a different exit status.
            result = subprocess.run([helper, "--ci-usage", "--no-devices"], stdin=subprocess.DEVNULL,
                                    stdout=subprocess.DEVNULL, timeout=12)
            if result.returncode != 2:
                raise RuntimeError(f"{name} did not reach its argument check: {result.returncode}")
            print("Loaded", helper.name)

    def recorder():
        extracted = work / "managed"
        unpack(f"FlyPin-Desktop-{version}-{rid}-managed.zip", extracted)
        managed = extracted / "FlyPin-managed"
        if not (managed / "incoming").is_dir() or not os.access(managed / "host/FlyPin.Host", os.X_OK):
            raise RuntimeError("Managed ZIP lost the inbox or executable host")
        with (evidence / "managed-files.log").open("wb") as log:
            subprocess.run(["/usr/bin/shasum", "-a", "256", "-c", products / "managed-files.sha256"],
                           cwd=extracted, stdout=log, check=True, timeout=120)
        backend = managed / "FlyPin.app/Contents/MacOS/env/recorder/FlyPin.Recording"
        subprocess.run([sys.executable, "-Bu", ROOT / "tests/verify-recording-ink.py", backend],
                       check=True, timeout=150)

    attempt("zip_editor_save", editor)
    attempt("zip_native_helper_load", helpers)
    attempt("managed_zip_offline_recording_export", recorder)
    if "failed" in results.values():
        raise SystemExit("One or more native package checks failed. See checks.json and build.log.")


if __name__ == "__main__":
    main(*(Path(arg).resolve(strict=True) for arg in sys.argv[1:]))

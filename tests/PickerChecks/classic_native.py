"""Run just the outstanding desktop probes, each in its own process/profile."""
from pathlib import Path
import os
import subprocess
import sys

display, *suites = sys.argv[1:]
if display not in ("x11", "wayland", "osx-arm64", "osx-x64") or not suites:
    raise SystemExit("Choose platform and explicit cases")
if not set(suites) <= {"ink-shapes","scroll-control","scroll-view","scroll-output","scroll-return","portal-preview","large-wide","large-area","ink-undo","pin-state","scroll-state","quick-route","save-look","relink-place","save-transform","size-preview","format-files","save-path","layout-long","save-crop","save-retry","question-capture","selection-exit","explicit-save","marked-handoff","tray-delivery","x11-flow","modal-retake","nested-cursor","shortcut-life","glyphs","upgrade-release","ratios","captions","edges","canvas","masks","translation-edge", "export-retry", "export-blocked", "device-options", "recording-folders", "scroll-recall", "customize", "outline", "nested", "scroll-finish", "text-delivery", "pin-offset", "mouse", "recall", "retention", "region-tools", "settings-detail", "pin-detail", "details", "scroll-behavior", "history-admin", "tiff", "keys", "toolbar", "archive", "quick", "base", "access", "workbench", "save-layout", "pin", "scroll", "history", "tray", "cards"}:
    raise SystemExit("Unknown interaction case")

root = Path("artifacts/parity").resolve() / display
root.mkdir(parents=True, exist_ok=True)
target = Path("artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll").resolve()
if not target.is_file():
    raise SystemExit("Interaction target missing")
failed = []
for case in suites:
    directory = root / case
    env = dict(os.environ, FLYPIN_CHECK_INCREMENT=case)
    if case in ("scroll-control","scroll-view","scroll-output","scroll-return","portal-preview"):
        groups = {"scroll-control":"axis,restart", "scroll-view":"preview,edge",
                  "scroll-output":"pdf-v,pdf-h,output,save,quick",
                  "scroll-return":"pin-retry,save-return,actions-return", "portal-preview":"portal-preview,portal-edge"}
        env.update(FLYPIN_CHECK_INCREMENT="scroll-state", FLYPIN_SCROLL_STATE=groups[case])
    if case in ("large-wide","large-area"):
        env.update(FLYPIN_CHECK_INCREMENT="large-memory", FLYPIN_LARGE_CASES=case.split("-")[1])
    if case == "translation-edge":
        env.update(FLYPIN_CHECK_INCREMENT="text-delivery", FLYPIN_TEXT_PART="edge")
    if case == "export-blocked":
        env.update(FLYPIN_CHECK_INCREMENT="export-retry", FLYPIN_CHECK_EXPORT_BLOCKED="1")
    if case == "scroll-recall":
        env.update(FLYPIN_CHECK_INCREMENT="scroll-finish", FLYPIN_SCROLL_CASES="17")
    if case == "pin-offset":
        env.update(FLYPIN_CHECK_INCREMENT="pin-detail", FLYPIN_PIN_CASES="07")
    if case == "tiff":
        env["FLYPIN_TIFF_CASE"] = str(Path("artifacts/tiff-fixture").resolve(strict=True))
    try:
        probe = subprocess.run(["dotnet", str(target), str(directory)], timeout=51, env=env)
        report = (directory / "checks.txt").read_text(encoding="utf-8").splitlines()
        if probe.returncode != 0 or report[-1:] != ["PASS"]:
            raise RuntimeError("probe returned " + str(probe.returncode))
    except (OSError, RuntimeError, subprocess.TimeoutExpired) as error:
        failed.append(case)
        status = directory / "checks.txt"
        if status.is_file():
            progress = status.read_text(encoding="utf-8").splitlines()
            print(f"::notice title={display} {case} progress::{len(progress)} checks, last {progress[-1:]}")
        detail = directory / "error.txt"
        reason = str(error)
        if detail.is_file():
            reason = " / ".join(detail.read_text(encoding="utf-8").splitlines()[:3])
        print(f"::error title={display} {case}::{reason[:690].replace('%','%25')}")
        continue
    peak = next((item for item in report if "export_peak_bytes=" in item), "")
    print(f"::notice title={display} {case}::PASS {peak}".rstrip())
if failed:
    raise SystemExit(", ".join(failed))

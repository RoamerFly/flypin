"""Mac-only CI. Each case uses a new app, empty profile and native pasteboard peer."""
import os
import json
from pathlib import Path
import platform
import shutil
import subprocess as sp
import sys
import tempfile
import time


CASES = ("hex", "rgb", "alpha", "file", "multi", "folder", "text", "color", "alt", "translation",
         "tray-sync", "tray-pause", "native-copy", "native-enter")
FOCUS_CASES = ("fullscreen", "maximized", "fullscreen-exit")  # Explicit only, with the production Carbon listener.
STARTUP_CASES = ("status-fresh", "status-legacy")
RELEASE_CASES = ("status-release-fresh", "status-release-legacy", "status-release-candidate")
REFRESH_CASES = ("status-refresh", "status-refresh-button")
POINTER_CASES = ("status-pointer-key", "status-pointer-menu")
SCROLL_CASES = ("status-scroll-inside", "status-scroll-outside")
QUESTION_CASES = ("status-question-web", "status-question-chat", "status-question-full")
LEGACY_STATUS = (b"<Preferences><Hotkeys>true</Hotkeys><CaptureKey>F1</CaptureKey>"
                 b"<PauseFullscreen>true</PauseFullscreen><CaptureTextButtons>true</CaptureTextButtons></Preferences>")
# Same historical inputs as WindowsReleaseCase and RegionUpgradeCase. The
# candidate's original 11-item default is migrated in memory by FlyPin.
LEGACY_RELEASE = (b"<Preferences><CaptureKey>F1</CaptureKey><CaptureTextButtons>true</CaptureTextButtons>"
                  b"<CaptureToolbarLayout>actionPin,ink-arrow,actionAsk:menu</CaptureToolbarLayout></Preferences>")
OLD_ACTIONS = ("Copy", "Pin", "Ocr", "Translate", "Ask", "Annotate", "QuickSave", "Edit",
               "Scroll", "ScrollHorizontal", "Record")
CANDIDATE_RELEASE = json.dumps({"TextButtons": False, "Items": [
    {"Action": action, "Place": "More" if action in OLD_ACTIONS[-3:] else "Bar"} for action in OLD_ACTIONS
]}, separators=(",", ":")).encode()


def main(rid, *requested):
    if (sys.platform != "darwin" or os.geteuid() == 0 or
            os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or
            rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine()) or
            sp.run(["sysctl", "-in", "sysctl.proc_translated"], stdout=sp.PIPE).stdout.strip() == b"1"):
        raise SystemExit("Native GitHub-hosted Mac required")
    cases = requested or CASES
    if cases == ("status-startup",):
        cases = STARTUP_CASES
    if cases == ("status-release",):
        cases = RELEASE_CASES
    if cases == ("status-pointer",):
        cases = POINTER_CASES
    if cases == ("status-scroll-pointer",):
        cases = SCROLL_CASES
    scrolling = set(cases) <= {*SCROLL_CASES, "status-scroll-layout"}
    focus = set(cases) <= set(FOCUS_CASES)
    question = set(cases) <= set(QUESTION_CASES)
    status = (cases in (("status-click",), ("status-right",), ("status-conflict",), ("status-copy",), ("status-nested",),
                        ("status-through",))
              or set(cases) <= set(STARTUP_CASES) or set(cases) <= set(RELEASE_CASES)
              or set(cases) <= set(REFRESH_CASES) or set(cases) <= set(POINTER_CASES) or question or scrolling)
    if len(cases) != len(set(cases)) or not (focus or status or set(cases) <= set(CASES)):
        raise SystemExit("Unknown or repeated case")
    root = Path(__file__).resolve().parents[2]
    os.chdir(root)
    evidence = root / "artifacts/parity" / rid
    evidence.mkdir(parents=True, exist_ok=True)
    revision = sp.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    summary = [f"{revision} {rid} {platform.machine()} macOS {platform.mac_ver()[0]}"]
    failed = []
    log = evidence / "mac-input.txt"
    log.write_text(summary[0] + "\n", encoding="utf-8")

    def build(stage, args, timeout):
        start = time.monotonic()
        try:
            sp.run(args, check=True, timeout=timeout)
        except (sp.CalledProcessError, sp.TimeoutExpired, OSError) as error:
            message = f"{stage} {type(error).__name__} after {time.monotonic()-start:.1f}s"
            print(f"::error title={rid} preparation::{message}")
            with log.open("a", encoding="utf-8") as out:
                print(message, file=out)
            raise
        summary.append(f"{stage} built in {time.monotonic()-start:.1f}s")
        log.write_text("\n".join(summary) + "\n", encoding="utf-8")

    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as tmp:
        work = Path(tmp)
        peer = work / "peer"
        peer_source, targets = "mac_input_peer.m", "MacClassicInput.targets"
        options = []
        if focus:
            peer_source, targets = "mac_fullscreen_peer.m", "MacFullscreenInput.targets"
            # Enable only the existing synthetic frame provider. A project-wide
            # CLASSIC_NATIVE would turn off WindowsPickerCommands.ListenMac.
            source = (root / "prototypes/Save/SelectionDelivery.cs").read_text(encoding="utf-8-sig")
            if source.count("if (testCaptureSource != null) return testCaptureSource(area, cancel);") != 1:
                raise SystemExit("Missing capture fixture hook")
            delivery = work / "SelectionDelivery.cs"
            delivery.write_text("#define CLASSIC_NATIVE\n" + source, encoding="utf-8")
            options.append(f"-p:MacFixtureDelivery={delivery}")
        if status:
            peer_source, targets = "mac_fullscreen_peer.m", "MacStatusInput.targets"
            options.append("-p:UseAppHost=true")
        peer_options = ["-framework", "Carbon"] if focus or status else []
        if question:
            peer_source = "mac_question_peer.m"
            peer_options += ["-framework", "WebKit"]
        build("AppKit", ["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0",
                         "-framework", "AppKit", "-framework", "Foundation",
                         "-framework", "CoreGraphics", "-framework", "QuartzCore", "-framework", "ScreenCaptureKit",
                         *peer_options, f"tests/PickerChecks/{peer_source}", "-o", peer], timeout=120)
        build("FlyPin", ["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "--artifacts-path", work / "checks",
                         "-c", "Release", "-p:NuGetAudit=false",
                         f"-p:CustomAfterMicrosoftCommonTargets={root}/tests/PickerChecks/{targets}", *options],
              timeout=480)
        target = work / "checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
        if status:
            build("Status item observer", ["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0",
                   "-dynamiclib", "-framework", "AppKit", "-framework", "ApplicationServices",
                   "tests/PickerChecks/mac_status_input.m", "-o", target.parent / "libMacStatusInput.dylib"],
                  timeout=120)
        if focus:
            build("Local picker observer", ["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0",
                   "-dynamiclib", "-framework", "AppKit", "-framework", "Carbon",
                   "tests/PickerChecks/mac_picker_input.m", "-o", target.parent / "libMacPickerInput.dylib"],
                  timeout=120)
        for name in cases:
            proof = evidence / ("mac-" + name)
            try:
                # AppKit can treat path arguments as launch documents before
                # managed code starts. Run the actual apphost with empty argv.
                command = [target.with_suffix("")] if status else ["dotnet", target, name, proof, peer]
                profile = None
                if (name in STARTUP_CASES or name in RELEASE_CASES or name in REFRESH_CASES
                        or name in POINTER_CASES or question or scrolling):
                    # Cold starts never share the app, profile, activation scope or native observer.
                    # A confirmed refresh also records a new selection in env/data.
                    app = shutil.copytree(target.parent, work / name / "bin/FlyPin.Save/release")
                    command = [app / "FlyPin.Save"]
                    profile = {"status-legacy": ("settings.xml", LEGACY_STATUS),
                               "status-release-legacy": ("settings.xml", LEGACY_RELEASE),
                               "status-release-candidate": ("region-toolbar.json", CANDIDATE_RELEASE)}.get(name)
                    if profile:
                        settings = app / "env/data" / profile[0]
                        settings.parent.mkdir(parents=True, exist_ok=True)
                        settings.write_bytes(profile[1])
                env = dict(os.environ, FLYPIN_CI_STATUS_CASE=name) if status else None
                result = sp.run(command, env=env, timeout=125 if question or scrolling else 45)
                lines = (proof / "checks.txt").read_text(encoding="utf-8").splitlines()
                if result.returncode or lines[-1:] != ["PASS"]:
                    raise RuntimeError(f"exit {result.returncode}, checks={len(lines)}")
                if profile and settings.read_bytes() != profile[1]:
                    raise RuntimeError("Original profile changed on exit")
            except (OSError, RuntimeError, sp.TimeoutExpired) as exc:
                error = proof / "error.txt"
                reason = str(exc)
                if error.is_file():
                    reason = error.read_text(encoding="utf-8").splitlines()[0]
                failed.append(name)
                summary.append(f"{name} FAIL {reason}")
                print(f"::error title={rid} {name}::{reason[:500].replace('%','%25')}")
            else:
                summary.append(f"{name} PASS " + " | ".join(lines[:-1]))
                print(summary[-1])
            log.write_text("\n".join(summary) + "\n", encoding="utf-8")
    passed = [name for name in cases if name not in failed]
    print(f"::notice title={rid} Mac input::{len(passed)}/{len(cases)} " + " ".join(passed))
    if failed:
        raise SystemExit("Failed: " + ", ".join(failed))


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except (sp.SubprocessError, OSError, SystemExit) as error:
        print(f"::error title=Mac input startup or completion::{str(error)[:450]}")
        raise

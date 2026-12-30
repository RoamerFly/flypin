"""F05-23. Separate AppKit paste receiver and ordinary workbench copy command."""
import os
from pathlib import Path
import platform
import shutil
import subprocess as sp
import sys
import tempfile
import time


def run_case(sender_app, receiver, mode, proof):
    with tempfile.TemporaryDirectory(prefix="flypin-feedback-", dir=os.environ["RUNNER_TEMP"]) as tmp:
        root = Path(tmp)
        app = shutil.copytree(sender_app, root / "FlyPin")
        env = dict(os.environ, FLYPIN_FEEDBACK_MODE=mode, FLYPIN_FEEDBACK_ROOT=tmp)
        sender = None
        peer = sp.Popen([receiver], cwd=root, env=env, stdout=sp.PIPE, stderr=sp.STDOUT, text=True)
        try:
            until = time.monotonic() + 8
            while not (root / "receiver").is_file():
                if peer.poll() is not None:
                    raise RuntimeError(f"receiver startup {peer.returncode}: {peer.communicate()[0]}")
                if time.monotonic() > until:
                    raise TimeoutError("receiver startup")
                time.sleep(.04)
            env["FLYPIN_FEEDBACK_RECEIVER_PID"] = str(peer.pid)
            with (root / "sender.log").open("w") as log:
                sender = sp.Popen([app / "FlyPin.Save"], cwd=app, env=env, stdout=log, stderr=sp.STDOUT)
                until = time.monotonic() + 40
                while peer.poll() is None:
                    if sender.poll() is not None and not (root / "pasted").exists():
                        detail = (root / "sender.log").read_text(errors="replace")
                        raise RuntimeError(f"sender exit {sender.returncode}: {detail[-500:]}")
                    if time.monotonic() > until:
                        raise TimeoutError("AppKit paste")
                    time.sleep(.05)
                result = peer.communicate()[0].strip()
                if peer.returncode:
                    raise RuntimeError(f"AppKit exit {peer.returncode}: {result[-500:]}")
                if (root / "ready").read_text() != f"Avalonia.Native {sender.pid}" or not (root / "pasted").is_file():
                    raise RuntimeError("Sender/receiver mismatch")
                if sender.wait(timeout=6):
                    raise RuntimeError("Sender shutdown failed")
                return result.splitlines()[-1]
        finally:
            for process in (sender, peer):
                if process and process.poll() is None:
                    process.kill()
                    process.wait()
            for name in ("plain.txt", "embedded.png", "expected.png", "expected.txt", "sender.log"):
                if (root / name).is_file():
                    shutil.copyfile(root / name, proof / f"{mode}-{name}")


def main(rid, *modes):
    modes = modes or ("both", "image", "text")
    if (sys.platform != "darwin" or os.geteuid() == 0 or
            os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or
            rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine()) or
            sp.run(["sysctl", "-in", "sysctl.proc_translated"], stdout=sp.PIPE).stdout.strip() == b"1" or
            len(modes) != len(set(modes)) or not set(modes) <= {"both", "image", "text"}):
        raise SystemExit("Native hosted Mac and distinct feedback modes required")
    root = Path(__file__).resolve().parents[2]
    os.chdir(root)
    proof = root / "artifacts/parity" / rid / "mac-feedback"
    proof.mkdir(parents=True, exist_ok=True)
    log = proof / "checks.txt"
    log.write_text(sp.check_output(["git", "rev-parse", "HEAD"], text=True).strip() +
                   f" {rid} macOS {platform.mac_ver()[0]}\n", encoding="utf-8")

    def report(mode, passed, message):
        line = " ".join(str(message).split())
        with log.open("a", encoding="utf-8") as out:
            print(mode, "PASS" if passed else "FAIL", line, file=out)
        print(f"::{'notice' if passed else 'error'} title={rid} F05-23 {mode}::{line[:650].replace('%','%25')}",
              flush=True)

    failed = False
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as tmp:
        work = Path(tmp)
        receiver = work / "MacFeedbackReceiver"
        try:
            sp.run(["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=14.0", "-framework", "AppKit",
                    "-framework", "CoreGraphics", "tests/PickerChecks/mac_feedback.m", "-o", receiver],
                   check=True, timeout=100, stderr=sp.PIPE, text=True)
            sp.run(["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "-c", "Release",
                    "--artifacts-path", work / "build", "-p:UseAppHost=true", "-p:NuGetAudit=false",
                    f"-p:CustomAfterMicrosoftCommonTargets={root}/tests/PickerChecks/linux_feedback.targets"],
                   check=True, timeout=480)
        except Exception as error:
            report("build", False, getattr(error, "stderr", None) or error)
            return 1
        for mode in modes:
            try:
                report(mode, True, run_case(work / "build/bin/FlyPin.Save/release", receiver, mode, proof))
            except Exception as error:
                report(mode, False, error)
                failed = True
    return int(failed)


if __name__ == "__main__":
    sys.exit(main(*sys.argv[1:]))

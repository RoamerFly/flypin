"""Hosted-only Aqua login acceptance. No changes to the runner's LaunchAgents or launchd domains."""
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "prototypes/Save"))


def annotation(kind, value):
    text = str(value).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{kind} title=Mac login {platform.machine()}::{text}", flush=True)


def run(phase, command, cwd, env, timeout=40):
    try:
        result = subprocess.run(command, cwd=cwd, env=env, timeout=timeout, text=True,
                                stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    except subprocess.TimeoutExpired as e:
        raise RuntimeError(f"{phase} timeout {(e.stdout or b'').decode(errors='replace')[-1200:]}") from e
    print(phase, result.stdout)
    if result.returncode or (phase in ("enable", "move", "withdraw") and "MAC_LOGIN_OK " + phase not in result.stdout):
        raise RuntimeError(f"{phase} exit={result.returncode} {result.stdout[-1500:]}")


def main():
    if (sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true" or
            os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted"):
        raise SystemExit("Requires a hosted macOS runner")
    from build_macos import metadata
    output = ROOT / "artifacts/mac-login"
    target = Path(__file__).resolve().with_name("MacLogin.targets")
    run("build", ["dotnet", "build", "prototypes/Save/FlyPin.Save.csproj", "-c", "Release",
                  "--artifacts-path", output, "-p:NuGetAudit=false", f"-p:CustomAfterMicrosoftCommonTargets={target}"],
        ROOT, os.environ, timeout=300)
    source = output / "bin/FlyPin.Save/release"
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    with tempfile.TemporaryDirectory(prefix="flypin-login-", dir=temp) as directory:
        home = Path(directory)
        scratch = home / "scratch"
        scratch.mkdir()
        old, new = (home / name / "FlyPin.app" for name in ("原 目录 & A", "新 目录 & B"))
        shutil.copytree(source, old / "Contents/MacOS", ignore=shutil.ignore_patterns("env"))
        (old / "Contents/Info.plist").write_bytes(plistlib.dumps(metadata("0.0.71")))
        entry = home / "Library/LaunchAgents/app.flypin.desktop.login.plist"
        overrides = dict(HOME=directory, CFFIXED_USER_HOME=directory, RUNNER_TEMP=str(temp),
                         TMPDIR=str(scratch), RUNNER_ENVIRONMENT="github-hosted", GITHUB_ACTIONS="true",
                         DOTNET_ROOT=str(Path(shutil.which("dotnet")).resolve().parent))
        env = dict(os.environ, **overrides)

        def check(app):
            if not entry.is_file() or entry.is_symlink() or entry.stat().st_mode & 0o077:
                raise RuntimeError("missing or unsafe isolated LaunchAgent")
            run("lint", ["/usr/bin/plutil", "-lint", entry], home, env)
            actual = plistlib.loads(entry.read_bytes())
            expected = {"Label": "app.flypin.desktop.login", "ProgramArguments": ["/usr/bin/open", str(app)],
                        "RunAtLoad": True, "LimitLoadToSessionType": "Aqua"}
            if actual != expected:
                raise RuntimeError(f"wrong Aqua entry {actual}")
            return actual["ProgramArguments"]

        def settings(app, phase):
            run(phase, [app / "Contents/MacOS/FlyPin.Save"], home, dict(env, FLYPIN_LOGIN_PHASE=phase))

        settings(old, "enable")
        launcher, bundle = check(old)
        annotation("notice", "UI draft/cancel/apply isolated Aqua plist plutil permissions Unicode and XML escaping")
        # Execute the checked ProgramArguments. Forward only isolation and
        # runtime variables to LaunchServices. No launchctl load or bootstrap.
        args = [launcher, "-W", "--stderr", home / "open.err", "--stdout", home / "open.out"]
        for key, value in dict(overrides, FLYPIN_LOGIN_PHASE="open").items():
            args.extend(["--env", f"{key}={value}"])
        run("open", [*args, bundle], home, env)
        if not (home / "login-ready").is_file():
            log = "".join(p.read_text(errors="replace") for p in home.glob("open.*"))
            raise RuntimeError(f"open did not start the isolated resident {log[-1200:]}")
        annotation("notice", "checked ProgramArguments /usr/bin/open resident tray hidden editor no pins no documents")
        new.parent.mkdir()
        old.rename(new)
        settings(new, "move")
        check(new)
        settings(new, "withdraw")
        if entry.exists() or entry.is_symlink():
            raise RuntimeError("withdrawal left a LaunchAgent")
        annotation("notice", "MAC_LOGIN_PASS relocation foreign-plist symlink no-overwrite refresh reapply withdraw")


if __name__ == "__main__":
    try:
        main()
    except (Exception, SystemExit) as e:
        annotation("error", f"{type(e).__name__} {e}")
        raise

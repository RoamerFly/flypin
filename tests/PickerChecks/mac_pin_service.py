"""Exercise AppKit's installed receiver without registering an app or changing Services preferences."""
import ctypes
import os
from pathlib import Path
import platform
import plistlib
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "prototypes/Save"))


def annotation(kind, value):
    text = str(value).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::{kind} title=Finder {platform.machine()}::{text}", flush=True)


def check_identity(bundle, rid):
    """Seal only the fresh disposable bundle, without identities or a timestamp service."""
    from mac_signing import MAGICS, check_native

    def codesign(*args):
        return subprocess.run(["/usr/bin/codesign", *args, bundle], text=True,
                              stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=15)

    verify = codesign("--verify", "--strict", "--verbose=2")
    annotation("notice", f"bundle before verify={verify.returncode} {verify.stdout[-300:]}")
    if verify.returncode:
        binary = bundle / "Contents/MacOS"
        resources = bundle / "Contents/Resources"
        # The apphost carries managed assemblies and their runtime config.
        # A symlinked primary DLL would relocate AppContext.BaseDirectory
        # and hostpolicy probing to Resources instead of Contents/MacOS.
        check_native(binary / "FlyPin.Save", rid)
        if list(binary.glob("*.dll")) or (binary / "FlyPin.Save.runtimeconfig.json").exists():
            raise RuntimeError("Expected managed assemblies embedded in the test apphost")
        # .NET 10 links CoreCLR into single-file macOS apphosts.
        for name in ("libHarfBuzzSharp.dylib", "libSkiaSharp.dylib", "libAvaloniaNative.dylib"):
            check_native(binary / name, rid)
        resources.mkdir()
        native = 0
        for item in sorted(binary.iterdir()):
            if item.is_symlink():
                raise RuntimeError(f"Unexpected staged link {item.name}")
            if item.is_file():
                with item.open("rb") as stream:
                    macho = stream.read(4) in MAGICS
                if macho:
                    check_native(item, rid)
                    if item.name == "FlyPin.Save":
                        continue  # Sealed by the outer signature.
                    if item.name != "createdump" and item.suffix != ".dylib":
                        raise RuntimeError(f"Unexpected native file {item.name}")
                    sign = subprocess.run(["/usr/bin/codesign", "--force", "--sign", "-", "--timestamp=none",
                                           "--identifier", "app.flypin.desktop." + item.name, item],
                                          text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=15)
                    if sign.returncode:
                        raise RuntimeError(f"ad-hoc {item.name} {sign.stdout[-600:]}")
                    native += 1
                    continue
            # Only non-executable resources go outside the apphost directory.
            item.rename(resources / item.name)
        annotation("notice", f"RID={rid} single-file apphost signed native dependencies={native} resources={len(list(resources.iterdir()))}")
        sign = codesign("--force", "--sign", "-", "--timestamp=none")
        if sign.returncode:
            raise RuntimeError(f"temporary ad-hoc seal {sign.stdout[-900:]}")
        verify = codesign("--verify", "--deep", "--strict", "--all-architectures", "--verbose=2")
    identity = codesign("--display", "--verbose=3")
    summary = " ".join(line for line in identity.stdout.splitlines() if line.startswith(("Identifier=", "Signature=")))
    annotation("notice", f"bundle verify={verify.returncode} {summary}")
    if verify.returncode or identity.returncode or "Identifier=app.flypin.desktop" not in summary:
        raise RuntimeError(f"temporary bundle verify {verify.stdout[-900:]}")


def service_log():
    # Only messages naming this service or app on the disposable runner.
    query = ('(process == "Finder" OR process == "pbs" OR process == "FlyPin.Save" OR process == "lsd") '
             'AND eventMessage CONTAINS[c] "flypin" AND (eventMessage CONTAINS[c] "service" '
             'OR eventMessage CONTAINS[c] "denied" OR eventMessage CONTAINS[c] "error")')
    try:
        data = subprocess.run(["/usr/bin/log", "show", "--last", "50s", "--style", "compact", "--info",
                               "--predicate", query], text=True, stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, timeout=8)
        annotation("notice", "service log " + data.stdout[-1200:])
    except subprocess.TimeoutExpired:
        annotation("notice", "service log query timed out")


def main():
    if (sys.platform != "darwin" or os.environ.get("GITHUB_ACTIONS") != "true" or
            os.environ.get("RUNNER_ENVIRONMENT") != "github-hosted"):
        raise SystemExit("Requires a hosted macOS runner")
    from build_macos import metadata
    external = sys.argv[1:] == ["--external"]
    if external or sys.argv[1:] == ["--build"]:
        output = ROOT / "artifacts/finder"
        target = Path(__file__).resolve().with_name("MacPinServiceCase.targets")
        source = output / "bin/FlyPin.Save/release"
        cmd = ["dotnet", "publish" if external else "build", "prototypes/Save/FlyPin.Save.csproj", "-c", "Release",
               "--artifacts-path", output, "-p:NuGetAudit=false", f"-p:CustomAfterMicrosoftCommonTargets={target}"]
        if external:
            rid = {"x86_64": "osx-x64", "arm64": "osx-arm64"}[platform.machine()]
            source = output / "publish/FlyPin.Save/release"
            cmd.extend(["-r", rid, "--self-contained", "true", "-p:PublishSingleFile=true",
                        "-p:IncludeNativeLibrariesForSelfExtract=false", "-p:PublishTrimmed=false",
                        "-p:DebugType=None", "-p:DebugSymbols=false", "-o", source])
        build = subprocess.run(cmd, cwd=ROOT, text=True,
                               stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        print(build.stdout)
        if build.returncode:
            raise RuntimeError(f"Build exit={build.returncode} {build.stdout[-1800:]}")
    else:
        source = Path(sys.argv[1]).resolve(strict=True)
    if source.name != "release" or source.parent.name != "FlyPin.Save" or "Contents" in source.parts:
        raise SystemExit("Expected a fresh Release build directory")
    temp = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    ax = ctypes.CDLL("/System/Library/Frameworks/ApplicationServices.framework/ApplicationServices")
    ax.AXIsProcessTrusted.restype = ctypes.c_bool
    annotation("notice", f"AXIsProcessTrusted={ax.AXIsProcessTrusted()} (read-only check)")
    with tempfile.TemporaryDirectory(prefix="flypin-finder-", dir=temp) as directory:
        home = Path(directory)
        contents = home / "FlyPin.app/Contents"
        binary = contents / "MacOS"
        shutil.copytree(source, binary, ignore=shutil.ignore_patterns("env"))
        info = metadata("0.0.71")
        service, = info["NSServices"]
        if (service["NSRequiredContext"] != {"NSApplicationIdentifier": "com.apple.finder"} or
                service["NSMessage"] != "flypinPinImage" or service["NSPortName"] != info["CFBundleName"] or
                service["NSMenuItem"]["default"] != "用 FlyPin 置顶图片" or
                service["NSSendFileTypes"] != info["CFBundleDocumentTypes"][0]["LSItemContentTypes"] or
                "NSReturnTypes" in service):
            raise SystemExit("Invalid service declaration")
        (contents / "Info.plist").write_bytes(plistlib.dumps(info))
        if external:
            check_identity(contents.parent, rid)
        before = {p.relative_to(contents): (p.stat().st_size, p.stat().st_mtime_ns)
                  for p in contents.rglob("*") if p.is_file()}
        env = dict(os.environ, HOME=directory, CFFIXED_USER_HOME=directory, RUNNER_TEMP=str(temp),
                   FLYPIN_FINDER_EXTERNAL="1" if external else "0")
        if external:
            client_source = Path(__file__).resolve().with_name("MacPinClient.m")
            compile_client = subprocess.run(["xcrun", "clang", "-fobjc-arc", "-framework", "AppKit",
                                             "-framework", "ApplicationServices", client_source, "-o", home / "finder-client"],
                                            text=True, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            if compile_client.returncode:
                raise RuntimeError(f"Native client compile failed {compile_client.stdout[-1800:]}")
        args = [binary / info["CFBundleExecutable"]]
        logs = [home / "open.out", home / "open.err"]
        if external:
            # Use LaunchServices for a discoverable running bundle on Intel
            # as well as Apple Silicon. Do not seed or rebuild service caches.
            args = ["/usr/bin/open", "-W", "--stdout", logs[0], "--stderr", logs[1]]
            env["DOTNET_ROOT"] = str(Path(shutil.which("dotnet")).resolve().parent)
            for key in ("HOME", "CFFIXED_USER_HOME", "RUNNER_TEMP", "RUNNER_ENVIRONMENT",
                        "GITHUB_ACTIONS", "DOTNET_ROOT", "FLYPIN_FINDER_EXTERNAL"):
                args.extend(["--env", f"{key}={env[key]}"])
            args.append(contents.parent)

        def app_output():
            return "".join(p.read_text(errors="replace") for p in logs if p.is_file())

        detail = "damaged-file-dialog"
        try:
            if external:
                deadline = time.monotonic() + 55
                # LaunchServices may grant the test app no Accessibility
                # access. Keep Finder UI automation in the runner's process tree.
                app = subprocess.Popen(args, cwd=home, env=env, text=True, stdout=subprocess.PIPE,
                                       stderr=subprocess.STDOUT)
                try:
                    ready = home / "service-ready"
                    while not ready.is_file() and app.poll() is None and time.monotonic() < deadline - 38:
                        time.sleep(0.1)
                    client = None
                    try:
                        if not ready.is_file() or app.poll() is not None:
                            raise RuntimeError(f"LaunchServices app not ready {app_output()[-1200:]}")
                        client = subprocess.run([home / "finder-client", home / "Finder check.png"],
                                                cwd=home, env=env, text=True, stdout=subprocess.PIPE,
                                                stderr=subprocess.STDOUT, timeout=22)
                        detail = "External client " + " / ".join(client.stdout.strip().splitlines())
                        annotation("notice", detail)
                    finally:
                        status = home / "status.tmp"
                        status.write_text(str(client.returncode) if client else "1")
                        status.rename(home / "client-status")
                    output, _ = app.communicate(timeout=max(1, deadline - time.monotonic()))
                    result = subprocess.CompletedProcess(args, app.returncode, output)
                finally:
                    if app.poll() is None:
                        try:
                            app.wait(timeout=max(0, min(3, deadline - time.monotonic())))
                        except subprocess.TimeoutExpired:
                            app.kill()
                            app.wait()
            else:
                result = subprocess.run(args, cwd=home, env=env, text=True,
                                        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=55)
        except subprocess.TimeoutExpired as e:
            log = (e.stdout or b"").decode(errors="replace") + app_output()
            raise RuntimeError(f"Service timeout {log[-1800:]}") from e
        result.stdout += app_output()
        print(platform.machine(), result.stdout)
        prefix = "FINDER_EXTERNAL_PASS " if external else "FINDER_RECEIVER_PASS "
        if result.returncode or prefix not in result.stdout:
            if external:
                service_log()
            raise RuntimeError(f"Native receiver exit={result.returncode} {result.stdout[-1800:]}")
        if before != {p.relative_to(contents): (p.stat().st_size, p.stat().st_mtime_ns)
                      for p in contents.rglob("*") if p.is_file()}:
            raise SystemExit("Test bundle changed at runtime")
        if (home / "Library/Application Support/FlyPin/data/finder-pin-service").read_bytes() != b"0":
            raise SystemExit("Opt-out not persisted in isolated profile")
        marker = next(line for line in result.stdout.splitlines() if line.startswith(prefix))
        annotation("notice", f"{marker} {detail} isolated-profile bundle-unchanged")


if __name__ == "__main__":
    try:
        main()
    except (Exception, SystemExit) as e:
        annotation("error", f"{type(e).__name__} {e}")
        raise

"""Build a single local FlyPin desktop target at a pinned Git revision, without publishing."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import subprocess as sp
import sys

SCRIPTS = Path(__file__).resolve().parent
PROJECT = SCRIPTS.parent
TARGETS = ("win-x64", "linux-x64", "osx-arm64", "osx-x64")


def require(condition, error):
    if not condition:
        raise ValueError(error)


def git(*args):
    return sp.check_output(["git", *args], cwd=PROJECT, encoding="utf-8", errors="replace").strip()


def check_source(commit, dry):
    current = git("rev-parse", "--verify", "HEAD")
    require(re.fullmatch("[0-9a-f]{40}", current), "Expected a full Git commit")
    require(not commit or commit == current, f"Wrong source commit, checkout is {current}")
    if not dry:
        require(not git("status", "--porcelain", "--untracked-files=normal"),
                "Local source has changes. Commit them first or build from a separate clean checkout.")
    return current


def regular(path):
    info = path.lstat()
    return (stat.S_ISREG(info.st_mode) and info.st_size > 0 and
            not getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def entry(folder, name):
    path = folder / name
    require(regular(path), f"Missing, empty or linked file: {path}")
    with path.open("rb") as src:
        digest = hashlib.file_digest(src, "sha256").hexdigest()
    return dict(path=name, bytes=path.stat().st_size, sha256=digest)


def mac_input(args, filename, commit):
    kit = args.kit.absolute()
    require(kit.name == filename, f"Expected {filename}")
    if args.dry_run:
        return kit, (args.kit_sha256 or "0" * 64).lower()  # placeholder if no digest was supplied
    record = kit.parent / "input.json"
    require(regular(record) and record.stat().st_size <= 16384, "Transfer the matching input.json with the Mac kit")
    data = json.loads(record.read_bytes())
    require(data.get("schema") == 1 and data.get("commit") == commit and data.get("rid") == args.rid
            and data.get("version") == args.version,
            "The Mac kit must come from this commit and match version, and architecture")
    if args.sign_identity:
        require(data.get("team") == args.team, "The Mac kit was not prepared for this signing team")
    artifact = data["artifacts"][0]
    require(artifact.get("path") == filename and regular(kit) and kit.stat().st_size == artifact.get("bytes")
            and re.fullmatch("[0-9a-f]{64}", artifact["sha256"]), "Invalid Mac kit metadata")
    if args.kit_sha256:
        require(artifact["sha256"] == args.kit_sha256.lower(), "Mac kit digest differs from the build station record")
    # The native assembly step hashes the archive once before using it.
    return kit, artifact["sha256"]


def target(args, commit):
    rid, version = args.rid, args.version
    mac = rid.startswith("osx-")
    kit = mac and not args.kit
    require(mac or not (args.kit or args.team or args.kit_sha256), "Mac options require an osx target")
    if args.kit_sha256 is not None:
        require(args.kit and re.fullmatch("[0-9a-fA-F]{64}", args.kit_sha256),
                "--kit-sha256 needs a Mac kit and the build station SHA-256 digest")
    if args.team is not None:
        require(re.fullmatch("[A-Z0-9]{10}", args.team), "Expected a ten-character Developer ID team")
    if args.sign_identity is not None:
        require(rid == "win-x64" or (mac and args.kit), "Signing requires Windows or a Mac assembly kit")
        require(re.fullmatch("[0-9a-fA-F]{40}", args.sign_identity), "Expected a 40-digit certificate thumbprint")
    if args.kit:
        require(bool(args.team) == bool(args.sign_identity), "Mac signing requires --team and --sign-identity together")
    require(args.submit_to_apple == (args.notary_profile is not None),
            "Notarization requires --submit-to-apple and --notary-profile together")
    if args.submit_to_apple:
        require(mac and args.kit and args.team and args.sign_identity,
                "Apple submission requires signed Mac assembly with --kit, --team and --sign-identity")
        require(args.notary_profile.strip() and args.notary_profile.isprintable()
                and not args.notary_profile.startswith("-"), "Expected a Keychain profile name")
        require(args.dry_run or sys.platform == "darwin", "Submit only during assembly on the target Mac")
    require(not args.kit or not (args.gpl or args.wheel or args.ocr), "Mac kits already include the media assets")
    require(rid == "linux-x64" or not (args.zig or args.pipewire_include or args.pipewire_library or args.node_archives or args.appimage_runtime),
            "Linux overrides require --rid linux-x64")
    require(rid != "win-x64" or not (args.ocr or args.gpl or args.wheel), "For Windows use --runtime to locate env")
    require(args.kit or (args.cache and args.assets), "Specify --cache and --assets for the local build inputs")
    dest = args.output.resolve() / (("kit-" if kit else "") + rid)
    require(not dest.is_relative_to(PROJECT) or dest.is_relative_to(PROJECT / "artifacts"),
            "Choose an output root outside the source tree or under artifacts/")
    if not args.dry_run:
        require(not os.path.lexists(dest), f"Target already exists: {dest}")
    common = ["--rid", rid, "--version", version, "--output", str(dest)]
    if not args.kit:
        cache = str(args.cache.resolve())
        assets = str(args.assets.resolve())
        common += ["--cache", cache, "--assets", assets, "--dotnet", args.dotnet]
    if rid == "win-x64":
        require(args.dry_run or sys.platform == "win32", "Build Windows packages on Windows")
        command = ["pwsh", "-NoProfile", "-NonInteractive", "-File", str(SCRIPTS / "Build-DesktopWindows.ps1"),
                   "-OutputDirectory", str(dest), "-NodeArchives", assets, "-PackageCache", cache,
                   "-Runtime", str(args.runtime.resolve()), "-Version", version, "-DotNet", args.dotnet,
                   "-Python", sys.executable, "-Compiler", args.compiler, "-ManagedBundle",
                   "-StagingDirectory", str(PROJECT / "artifacts/candidate-staging")]
        if args.sign_identity:
            command += ["-SignThumbprint", args.sign_identity]
        names = [f"FlyPin-Desktop-{version}-Windows-x64-{tail}" for tail in ("installer.exe", "portable.zip")]
        names.append(f"FlyPin-Desktop-{version}-win-x64-managed.zip")
    elif mac:
        script = str(SCRIPTS / "build_desktop_macos.py")
        filename = f"FlyPin-build-inputs-{version}-{rid}.zip"
        if kit:
            command = [sys.executable, "-Bu", "-X", "utf8", script, "prepare", *common]
            if args.ocr:
                command += ["--ocr", str(args.ocr.resolve())]
            names = [filename]
        else:
            source, sha = mac_input(args, filename, commit)
            command = [sys.executable, "-Bu", "-X", "utf8", script, "assemble", *common, "--kit", str(source), "--sha256", sha]
            names = [f"FlyPin-{version}-{rid}.zip", f"FlyPin-{version}-{rid}.dmg",
                     f"FlyPin-Desktop-{version}-{rid}-managed.zip", "managed-files.sha256"]
        if args.team:
            command += ["--team", args.team]
        if args.sign_identity:
            command += ["--sign-identity", args.sign_identity]
        if args.submit_to_apple:
            command += ["--submit-to-apple", "--notary-profile", args.notary_profile]
    else:
        command = [sys.executable, "-Bu", "-X", "utf8", str(SCRIPTS / "build_desktop_linux.py"), *common]
        if args.ocr:
            command += ["--ocr", str(args.ocr.resolve())]
        names = [f"FlyPin-{version}-linux-x64.tar.gz", f"FlyPin-{version}-linux-x64.AppImage",
                 f"flypin_{version}-1_amd64.deb", f"flypin-{version}-1.x86_64.rpm",
                 f"FlyPin-Desktop-{version}-linux-x64-managed.tar.gz",
                 f"FlyPin-{version}-linux-x64-components.zip"]
    for field, flag in (("gpl", "--gpl"), ("wheel", "--wheel"), ("zig", "--zig"),
                        ("pipewire_include", "--pipewire-include"), ("pipewire_library", "--pipewire-library"),
                        ("node_archives", "--node-archives"),
                        ("appimage_runtime", "--runtime")):
        if path := getattr(args, field):
            command += [flag, str(path.resolve())]
    return command, dest, names, kit


def include_unsigned_assembler(folder, data):
    """Keep the exact offline entry point with a transferable, unbound kit."""
    rid, version, commit = data["rid"], data["version"], data["commit"]
    artifact, = data["artifacts"]
    digest = artifact["sha256"]
    source = SCRIPTS / "assemble_mac_kit.py"
    require(regular(source), "Missing offline Mac assembly script")
    script = source.read_bytes()
    with (folder / source.name).open("xb") as out:
        out.write(script)
    print("Mac kit", rid, "SHA-256", digest, flush=True)
    print("Offline assembly script SHA-256", hashlib.sha256(script).hexdigest(), flush=True)
    platform = "Apple Silicon" if rid == "osx-arm64" else "Intel"
    with (folder / "组装说明.md").open("x", encoding="utf-8", newline="\n") as out:
        out.write(f"""# FlyPin {version} · {platform} Mac 内部组装

请把整个目录复制到 {platform} Mac 的可写目录，并保留上级目录的写入权限。
需要 Python 3.11 或更新版本及 Xcode 命令行工具。此包仅含组装材料。

请对照构建机单独提供的记录核对源码提交、材料与脚本，再执行命令。

- 源码提交为 `{commit}`。
- 材料 ZIP 的 SHA-256 为 `{digest}`。
- 组装脚本的 SHA-256 为 `{hashlib.sha256(script).hexdigest()}`。

在本目录打开终端，执行

```sh
python3 -E -s -B assemble_mac_kit.py --commit {commit} --sha256 {digest}
```

完成后保留同级 `{rid}` 目录及其中的 candidate.json、ZIP、DMG 和校验文件。
如已存在同名目录，追加 `--output` 指定新的父目录。请分开登记 ZIP 和 DMG 的安装与实机证据。
本次组装不使用开发者证书，不提交公证，受管宿主没有绑定正式团队。遇到系统限制请记录提示，保留系统安全设置。
""")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--rid", required=True, choices=TARGETS)
    parser.add_argument("--version", required=True)
    parser.add_argument("--commit", help="Require this full commit (default: current clean HEAD)")
    parser.add_argument("--output", type=Path, required=True, help="Parent directory for per-architecture builds")
    parser.add_argument("--cache", type=Path, help="Local NuGet package cache")
    parser.add_argument("--assets", type=Path, help="Platform-specific runtime archives")
    parser.add_argument("--dotnet", default="dotnet")
    parser.add_argument("--compiler", default="makensis.exe", help="Windows NSIS compiler")
    parser.add_argument("--runtime", type=Path, default=PROJECT / "env", help="Windows env with OCR and FFmpeg")
    parser.add_argument("--ocr", type=Path, help="Override the Mac or Linux OCR source directory")
    parser.add_argument("--wheel", type=Path, help="Pinned Mac/Linux FFmpeg wheel")
    parser.add_argument("--gpl", type=Path, help="Mac/Linux FFmpeg GPLv3 text")
    parser.add_argument("--node-archives", type=Path, help="Linux Node archive directory")
    parser.add_argument("--zig", type=Path, help="Linux glibc 2.28 cross compiler")
    parser.add_argument("--pipewire-include", type=Path, help="Linux PipeWire/SPA include root")
    parser.add_argument("--pipewire-library", type=Path, help="Linux x64 libpipewire-0.3.so.0 from the build sysroot")
    parser.add_argument("--appimage-runtime", type=Path, help="Linux AppImage type 2 runtime")
    parser.add_argument("--kit", type=Path, help="Assemble on target Mac using the ZIP next to input.json")
    parser.add_argument("--kit-sha256", help="Compare input.json with the independently recorded Mac kit digest")
    parser.add_argument("--team", help="Mac host team pin during preparation, or team for signed assembly")
    parser.add_argument("--sign-identity", help="Opt in to Windows Authenticode or Mac Developer ID signing using a "
                        "local certificate thumbprint. Mac codesign requests a timestamp. No uploads by default.")
    parser.add_argument("--submit-to-apple", action="store_true",
                        help="Signed Mac assembly only. Explicitly upload signed products to Apple for notarization")
    parser.add_argument("--notary-profile", metavar="NAME",
                        help="Existing Keychain profile name for --submit-to-apple. Do not supply credentials")
    parser.add_argument("--dry-run", "--plan", action="store_true",
                        help="Print the plan without building, signing or uploading")
    args = parser.parse_args()
    require(re.fullmatch(r"(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}", args.version)
            and all(int(part) < 65535 for part in args.version.split(".")), "Use a numeric three-part desktop version")
    commit = check_source(args.commit, args.dry_run)
    command, folder, names, kit = target(args, commit)
    visible = command.copy()
    if args.submit_to_apple:
        visible[visible.index("--notary-profile") + 1] = "REDACTED"
    print(json.dumps(dict(commit=commit, target=args.rid, command=visible, products=names), ensure_ascii=False),
          flush=True)
    if args.dry_run:
        if args.rid != "win-x64":
            sp.run([*visible, "--dry-run"], cwd=PROJECT, check=True)
        return
    folder.parent.mkdir(parents=True, exist_ok=True)
    env = dict(os.environ, NUGET_CERT_REVOCATION_MODE="offline", DOTNET_CLI_TELEMETRY_OPTOUT="1",
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE="true")
    try:
        sp.run(command, cwd=PROJECT, env=env, check=True)
    except sp.CalledProcessError as error:
        # CalledProcessError normally prints the complete argv, including the Keychain profile.
        error.cmd = visible
        raise
    if args.submit_to_apple:
        # This is local evidence only. It is not a release asset or part of the candidate schema.
        require(regular(folder / "notarization.json"), "Missing Mac notarization evidence")
    data = dict(schema=1, commit=commit, version=args.version, rid=args.rid,
                artifacts=[entry(folder, name) for name in names])
    if kit:
        data["team"] = args.team
        if not args.team:
            include_unsigned_assembler(folder, data)
    if args.sign_identity:
        data["signingRequest"] = dict(kind="authenticode" if args.rid == "win-x64" else "developer-id",
                                      fingerprint=args.sign_identity.upper(), team=args.team)
    check_source(commit, False)
    report = folder / ("input.json" if kit else "candidate.json")
    with report.open("x", encoding="utf-8", newline="\n") as out:
        json.dump(data, out, ensure_ascii=False, indent=2)
        out.write("\n")
    print("Local build inventory", report)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, KeyError, IndexError, TypeError, sp.CalledProcessError) as error:
        sys.exit(f"Build not registered: {error}")

"""Use real 1.0.1 bytes and an internal desktop payload to exercise migration.

The 0.x distribution cannot perform an upgrade. This separate console fixture
enables the forward-version code path, with a private hive and injected exits.
Neither the old installer nor any installed FlyPin application is launched.
"""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import traceback
import uuid
import zipfile

from windows_edge_package import digest, isolated, require


def snapshot(root):
    return {p.relative_to(root).as_posix(): digest(p) for p in root.rglob("*") if p.is_file()}


def test(repo, report, installed):
    work = Path(os.environ["TEMP"]).resolve() / ("FlyPin-legacy101-" + uuid.uuid4().hex)
    work.mkdir()
    require(work.resolve() == work and "," not in str(work), "Local scratch directory required")
    (report / "scratch.txt").write_text(str(work), encoding="utf8")
    source = work / "incoming"
    root = work / "旧版 目录"
    root.mkdir()
    source.mkdir()
    log = report / "checks.txt"

    def record(line):
        with log.open("a", encoding="utf8") as fp:
            print(line, file=fp)

    old = repo / "artifacts/windows-1.0.1/FlyPin-1.0.1-Windows-x64-portable.zip"
    remove = repo / "artifacts/verification/installer-5dd96276f7c6427c8c4199defab2954b/安装 测试/Uninstall.exe"
    manifest = repo / "scripts/Legacy101.sha256"
    require(digest(old) == "b85a717af225bd37eca83ad2ecb1edeb12dfa2a2631e8c96beb3595931eb7bd0" and
            digest(manifest) == "8ae8c9f7650796cd848ed3c9fbf344051f031d5f40855d4d0394535c69a4554f",
            "Original archive or approved manifest changed")
    expected = {s[66:]: s[:64] for s in manifest.read_text(encoding="ascii").splitlines()}
    require(digest(remove) == expected["Uninstall.exe"], "Wrong uninstaller fixture")
    with zipfile.ZipFile(old) as archive:
        for entry in archive.infolist():
            require((root / entry.filename).resolve().is_relative_to(root), "Wrong ZIP path")
            archive.extract(entry, root)
    shutil.copyfile(remove, root / "Uninstall.exe")
    require(snapshot(root) == expected, "Wrong 1.0.1 tree")
    for name, data in [("data/settings.xml", b"<Preferences><CaptureKey>F1</CaptureKey></Preferences>"),
                       ("data/历史.png", b"synthetic-history"), ("temp/unsaved.webm", b"synthetic-recording")]:
        p = root / "env" / name
        p.parent.mkdir(exist_ok=True)
        p.write_bytes(data)
        expected["env/" + name] = digest(p)

    build = Path(installed["destination"])
    require(build.resolve(strict=True) == build and build.name == "安装 副本" and
            build.parent.name == "isolated-test" and build.parent.parent.parent == work.parent and
            re.fullmatch(r"FlyPin-restore101-win-w[0-9]{3}", build.parent.parent.name) and
            (build / ".flypin-desktop-install").read_bytes() == b"classic-isolated",
            "Expected an isolated installation of the internal candidate")
    payload = dict(installed["files"])
    require(len(payload) == 465 and "FlyPin.exe" in payload, "Unexpected candidate payload")
    for name in [*payload, "Uninstall.exe"]:
        dest = source / name
        require(dest.resolve().is_relative_to(source) and (build / name).resolve() == build / name,
                "Unexpected artifact path")
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(build / name, dest)
        if name in payload:
            require(digest(dest) == payload[name], "Different candidate file " + name)
    listing = work / "files.txt"
    names = sorted(payload, key=lambda n: (n != "FlyPin.exe", n.lower()))
    listing.write_text("".join(n.replace("/", "\\") + "|" + payload[n].upper() + "\n" for n in names),
                       encoding="utf8")
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    exe = work / "check.exe"
    env = {k: os.environ[k] for k in ("SystemRoot", "WINDIR", "TEMP", "TMP") if k in os.environ}
    cmd = [str(compiler), "/nologo", "/platform:x64", "/target:exe", "/main:WindowsLegacyUpgrade",
           "/define:DESKTOP_BUILD;CLASSIC_IDENTITY", "/define:LEGACY_UPGRADE", "/define:INSTALL_TEST",
           f"/resource:{manifest},legacy101", f"/resource:{listing},files", f"/out:{exe}",
           str(repo / "scripts/InstallTransaction.cs"), str(Path(__file__).with_name("WindowsLegacyUpgrade.cs"))]
    compiled = subprocess.run(cmd, env=env, cwd=work, capture_output=True, timeout=30)
    (report / "compiler.txt").write_bytes(compiled.stdout + compiled.stderr)
    compiled.check_returncode()

    def run(phase, code, stop=""):
        result = subprocess.run([exe, phase], cwd=work, env=dict(env, FLYPIN_TEST_EXIT_AFTER=stop),
                                capture_output=True, timeout=85, creationflags=subprocess.CREATE_NO_WINDOW)
        (report / (phase + ".txt")).write_bytes(result.stdout + result.stderr)
        require(result.returncode == code, f"{phase} returned {result.returncode}, expected {code}")

    for phase in ("wrong-path", "wrong-type", "extra", "isolated", "locked"):
        run(phase, 2 if phase == "isolated" else 1)
        require(not (root / ".flypin-install").exists() and not (root / ".flypin-desktop-install").exists(),
                "Rejected input started a transaction")
    require(snapshot(root) == expected, "Rejection damaged original tree")
    record("F12-01 wrong location/type, extra field, isolated mode and occupied 1.0.1 rejected, old files intact")

    run("interrupt", 86, r"env\licenses\NAudio-LICENSE.txt")
    require((root / ".flypin-install/pending").is_file() and not (root / "FlyPin.exe").exists() and
            not (root / "env/licenses/NAudio-LICENSE.txt").exists(), "Did not interrupt after first retirement")
    # The extra file prevents a new installation immediately after rollback.
    # The second retired file is held exclusively by this child throughout.
    with tempfile.NamedTemporaryFile(dir=root) as outside:
        run("rollback", 1)
        require(Path(outside.name).exists(), "Lost unrelated file")
    require(snapshot(root) == expected and not (root / ".flypin-install").exists(),
            "Recovery did not restore precisely the original package and synthetic data")
    record("F12-01 rollback after first retired file restored 15 original files plus settings, history and recording")

    run("commit", 86, ":commit")
    require((root / ".flypin-install/done").is_file(), "Did not interrupt after commit")
    stamp = (root / "FlyPin.exe").stat().st_ino
    run("resume", 0, "FlyPin.exe")
    require(stamp == (root / "FlyPin.exe").stat().st_ino and not (root / ".flypin-install").exists(),
            "Unexpected second transaction after commit")
    record("F12-01 committed migration resumed without a second replacement")
    payload["Uninstall.exe"] = digest(source / "Uninstall.exe")
    payload[".flypin-desktop-install"] = digest(source / ".flypin-desktop-install")
    payload.update({n: v for n, v in expected.items() if n.startswith(("env/data/", "env/temp/"))})
    require((root / ".flypin-desktop-install").read_bytes() == b"classic-registered" and snapshot(root) == payload,
            "Migrated files differ from candidate or retained data")
    (report / "migration.json").write_text(json.dumps({"fixture": "private HKCU, test helper",
        "input": expected, "output": payload, "candidate": installed["installer"],
        "helperSource": digest(repo / "scripts/InstallTransaction.cs")}, indent=2), encoding="utf8")
    record("F12-01/02 migrated 465 files, uninstaller and marker, kept all three user fixtures")
    record("PASS")


if __name__ == "__main__":
    isolated()
    package, label = sys.argv[1:]
    require(re.fullmatch(r"increment-\d+[a-z0-9]*-isolated-install", package) and
            re.fullmatch(r"increment-\d+[a-z0-9]*-legacy-upgrade", label), "Invalid evidence directory")
    repository = Path(__file__).resolve().parents[2]
    evidence = repository / "artifacts/verification/restore101"
    directory = evidence / label
    directory.mkdir()
    try:
        test(repository, directory, json.loads((evidence / package / "installed.json").read_bytes()))
    except Exception:
        (directory / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        raise

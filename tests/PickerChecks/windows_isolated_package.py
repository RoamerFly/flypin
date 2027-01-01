"""Stage a verified Windows desktop build in a new /NOREG directory.
Run on the private test desktop. This never invokes a registered installation.
"""
import ctypes
import json
import hashlib
import os
from pathlib import Path
import re
import subprocess
import sys
import traceback
import zipfile

from windows_edge_package import isolated, require, digest

# A changed installation script needs a new review before the probe can use it.
classic_inputs = {
    "scripts/FlyPin.nsi": "3ce2d3f49fbbc5aa4c54e83110e908b25e6a3a0c97216d296743089bf1eafc15",
    "scripts/DesktopLinks.nsh": "1c5fa8c1a2e0c596a37708ba6eb0f9b225b76e466cafa7b3aaa0bb93a840485c",
    "scripts/InstallTransaction.cs": "74556e041bfbff3d387666217b8a9ea50cdfc2fefe8bb621aad98a78dce1520e",
    "scripts/New-Installer.ps1": "a68fc0706c68028acedec12c6454d2d4e7b61d94b31882b7e904b4b3856cc402",
    "scripts/Build-DesktopWindows.ps1": "2446ef1e69438792683bd952593b254786c7dfa9e19fa61ed7759fac6024d065",
}

w47_inputs = {
    **classic_inputs,
    "scripts/FlyPin.nsi": "d7472e2326a66e7ad4b24be5e034bb748f0f2861ff7782a5d2b5470441306556",
    "scripts/InstallTransaction.cs": "a294dcc432f34ade54526c72b2ce0c6c355c2e4d616b8b844715c173d3687965",
    "scripts/New-Installer.ps1": "8e5d83c8b214f8e3d7c0876dbca5637b615d7387632e61b39d28e2f91cda09cd",
    "scripts/LegacyLinks.nsh": "af185e693a25f0c37f484cae0489aafcef8cab04c169affd882d4aaa05982bbd",
    "scripts/Legacy101.sha256": "8ae8c9f7650796cd848ed3c9fbf344051f031d5f40855d4d0394535c69a4554f",
}

installer_inputs = {
    **w47_inputs,
    "scripts/InstallTransaction.cs": "7511bd98ac487384c4e226f1dd6981b8c3e290eeba8a599585cf1a8794c538be",
}


previous_inputs = {
    "scripts/FlyPin.nsi": "1f0946c984888ebab46bdfa43f7177b59f7518abb94103bcd582b18581cbb7bc",
    "scripts/DesktopLinks.nsh": "1c5fa8c1a2e0c596a37708ba6eb0f9b225b76e466cafa7b3aaa0bb93a840485c",
    "scripts/InstallTransaction.cs": "5233c4324a668a8fc89dcfbbd753b65919c58a79759ecab4683eb2e1a0ffa5de",
    "scripts/New-Installer.ps1": "813e32a938939761821c6bdc9a6ae54b2648774bf694667e762a9963cad92d36"
}


def product_name(file):
    """Read ProductName from this setup binary without starting its installer."""
    info = ctypes.WinDLL("version")
    size = info.GetFileVersionInfoSizeW(str(file), None)
    require(size > 0, "Missing file information")
    data = ctypes.create_string_buffer(size)
    require(info.GetFileVersionInfoW(str(file), 0, size, data), "Unreadable product information")
    value = ctypes.c_void_p()
    length = ctypes.c_uint()

    def read(path):
        require(info.VerQueryValueW(data, path, ctypes.byref(value), ctypes.byref(length)) and value.value,
                "Missing setup metadata " + path)
        return value.value

    languages = read(r"\VarFileInfo\Translation")
    require(length.value >= 4, "Missing setup localization")
    lang, page = (ctypes.c_ushort * 2).from_address(languages)
    text = read(fr"\StringFileInfo\{lang:04x}{page:04x}\ProductName")
    return ctypes.wstring_at(text, length.value).rstrip("\0")


def run(label, name, identity="desktop"):
    isolated()
    require(identity in ("desktop", "classic"), "Unknown identity")
    expected = "FlyPin" if identity == "classic" else "FlyPin Desktop"
    marker = "classic-isolated" if identity == "classic" else "isolated"
    require(re.fullmatch(r"w[0-9]{3}", label) and re.fullmatch(r"increment-\d+[a-z0-9]*-isolated-install", name),
            "Expected a new local test directory")
    base = Path(__file__).resolve().parents[2] / "artifacts/verification/restore101"
    build = base / ("win-" + label)
    top = Path((build / "path.txt").read_text(encoding="utf-8-sig").strip())
    require(top.resolve(strict=True) == top == Path(os.environ["TEMP"]).resolve() / ("FlyPin-restore101-win-" + label),
            "Unexpected build root")
    inputs = json.loads((build / "installer-inputs.json").read_bytes())
    require(inputs in (installer_inputs, w47_inputs, classic_inputs) or (identity == "desktop" and inputs == previous_inputs),
            "Unreviewed setup")
    for key, sha in inputs.items():
        require(digest(top / "src" / key) == sha, "Installer script changed")
    delta = json.loads((build / "payload-delta.json").read_bytes())
    version = delta["version"]
    require(version == "0.0." + str(int(label[1:])) and delta["installer"]["matchesPortable"], "Version or installer mismatch")
    package = top / "packages"
    exe = package / f"FlyPin-Desktop-{version}-Windows-x64-installer.exe"
    archive = package / f"FlyPin-Desktop-{version}-Windows-x64-portable.zip"
    checksums = (build / "SHA256SUMS.txt").read_text(encoding="utf-8-sig").splitlines()
    for f in (exe, archive):
        require(f.resolve(strict=True) == f and digest(f) + "  " + f.name in checksums, "Package hash or path")
    require(product_name(exe) == expected, "Unexpected setup product name")
    report = base / name
    report.mkdir()
    try:
        scratch = top / "isolated-test"
        scratch.mkdir()
        require(scratch.resolve() == scratch, "No redirected folders")
        folder = scratch / "安装 副本"
        require(folder.resolve() == folder and not folder.exists() and '"' not in str(folder)
                and str(folder).isascii() is False, "A new scratch destination is required")
        env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR") if key in os.environ}
        env.update(PATH="", TEMP=str(scratch), TMP=str(scratch))
        # NSIS requires /D= as the last argument, without surrounding quotes.
        cmd = f'"{exe}" /S /NOREG /D={folder}'
        test = subprocess.run(cmd, executable=str(exe), cwd=scratch, env=env, timeout=120,
                              creationflags=subprocess.CREATE_NO_WINDOW)
        require(test.returncode == 0 and folder.resolve(strict=True) == folder and
                (folder / ".flypin-desktop-install").read_bytes() == marker.encode(), "Isolated installation not confirmed")
        require(product_name(folder / "FlyPin.exe") == "FlyPin", "Unexpected application product name")
        files = {}
        with zipfile.ZipFile(archive) as portable:
            for entry in portable.infolist():
                path = folder / entry.filename
                require(not entry.is_dir() and path.resolve(strict=True) == path and path.is_relative_to(folder),
                        "Unexpected package entry")
                with portable.open(entry) as fp:
                    value = hashlib.file_digest(fp, "sha256").hexdigest()
                require(value == digest(path), "Different installed " + entry.filename)
                files[entry.filename] = value
        actual = {p.relative_to(folder).as_posix() for p in folder.rglob("*") if p.is_file()}
        require(len(files) == delta["installer"]["payloadCount"] and
                actual == set(files) | {"Uninstall.exe", ".flypin-desktop-install"}, "Unexpected installed inventory")
        for name in ("data", "temp"):
            local = folder / "env" / name
            require(local.resolve(strict=True) == local and not any(local.iterdir()), "Expected empty local profile")
        result = {"installer": exe.name, "destination": str(folder), "flags": ["/S", "/NOREG"],
                  "registration": marker, "product": expected, "exitCode": test.returncode, "files": files}
        (report / "installed.json").write_text(json.dumps(result, indent=2), encoding="utf8")
        (report / "checks.txt").write_text(f"F12-01/02 {expected} /NOREG {marker} {version} in Chinese directory with spaces\n"
                                          f"All {len(files)} package entries identical to ZIP, empty env/data and env/temp\nPASS\n")
    except Exception:
        (report / "error.txt").write_text(traceback.format_exc(), encoding="utf8")
        raise


if __name__ == "__main__":
    run(*sys.argv[1:])

"""Inspect package paths and CLI options without running or extracting FlyPin."""
from pathlib import Path, PurePosixPath
import argparse
import hashlib
import json
import re
import tarfile
import zipfile

APP = "FlyPin.Save.dll"
MEDIA = "FlyPin.Recording.dll"
NEEDED = {APP: ["--capture", "--capture-copy", "--snap-boxes", "--snap-controls",
                "--live-window-worker", "--pin-file"],
          MEDIA: ["--windows", "--audio-devices", "--restore", "--region", "--pip", "--camera"]}
DIAGNOSTICS = {APP: ["--recovery-smoke", "--test-signal", "--smoke", "--probe-portal",
                     "--probe-window-cast", "--ocr-smoke", "--capture-smoke", "--conflict-smoke"],
               MEDIA: ["--windows-pattern", "FLYPIN_XVFB_TEST", "FLYPIN_XVFB_CAMERA",
                       "FLYPIN_TEST_SYNC_WINDOW"]}
DISALLOWED = {"settings.xml", "preferences.xml", "settings.json", "history.db", "checks.txt",
              "failure.txt", "error.txt", "classicdesktopcheck.cs"}

def require(ok, message):
    if not ok:
        print("::error title=package inspection::" + message.replace("%","%25").replace("\n","%0A"), flush=True)
        raise ValueError(message)

def scan(name, data, diagnostic=False):
    flags = lambda text: text.encode("utf-16-le") in data
    required = NEEDED[name]
    for text in required:
        require(flags(text), f"{name}: required command missing: {text}")
    for text in DIAGNOSTICS[name]:
        require(flags(text) == diagnostic, f"{name}: incorrect diagnostic switch state: {text}")
    if not diagnostic:
        require(not flags("test-end-encoder"), f"{name}: test-only encoder command in package")
        require(b"catalog.fixture.invalid" not in data and not flags("catalog.fixture.invalid"),
                f"{name}: test catalog in package")
        for symbol in (b"ClassicDesktopCheck", b"CheckClassicMasks", b"CheckClassicCanvas"):
            require(symbol not in data, f"test launcher found in {name}")
    return {"sha256": hashlib.sha256(data).hexdigest(), "required": len(required),
            "diagnosticOptions": len(DIAGNOSTICS[name]), "diagnostics": diagnostic}

def package(path):
    paths = set()
    found = {}
    def accept(name, read):
        p = PurePosixPath(name)
        base = p.name.lower()
        require(not p.is_absolute() and ".." not in p.parts and "\\" not in name, "invalid path")
        require(str(p) not in paths, f"duplicate package path {p}")
        paths.add(str(p))
        require(not re.search(r"(^|/)env/(data|temp|logs?|cache|history|screenshots?)/", str(p), re.I)
                and base not in DISALLOWED and not base.endswith((".log", ".sqlite", ".db-wal", ".pdb")),
                f"unexpected local data or test record: {p}")
        if p.name in NEEDED:
            require(p.name not in found, f"multiple {p.name} files")
            found[p.name] = scan(p.name, read())

    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as z:
            for entry in z.infolist():
                if not entry.is_dir():
                    accept(entry.filename, lambda: z.read(entry))
    else:
        with tarfile.open(path, "r|gz") as t:
            for item in t:
                if item.isfile():
                    accept(item.name, lambda: t.extractfile(item).read())
    require(found.keys() == NEEDED.keys(), f"incomplete app payload: {list(found)}")
    return {"package":path.name, "files":len(paths), "modules":found}

if __name__ == "__main__":
    parser=argparse.ArgumentParser()
    parser.add_argument("directory",type=Path)
    parser.add_argument("--output",type=Path,required=True)
    opts=parser.parse_args()
    files=sorted(p for p in opts.directory.glob("FlyPin-*") if
        p.name.endswith(("-portable.zip","-managed.zip","-osx-x64.zip","-osx-arm64.zip","-linux-x64.tar.gz","-linux-x64-managed.tar.gz")))
    require(files,"no package archives found")
    reports=[]
    for p in files:
        try:
            reports.append(package(p))
        except Exception as error:
            print(f"::error title={p.name}::{type(error).__name__} {str(error)[:310]}", flush=True)
            raise
    require(all(r["modules"] == reports[0]["modules"] for r in reports), "app bits differ across packages")
    opts.output.parent.mkdir(parents=True,exist_ok=True)
    opts.output.write_text(json.dumps(reports,indent=2,ensure_ascii=False)+"\n",encoding="utf-8")
    print("::notice title=distribution::PASS " + " ".join(f"{r['package']} ({r['files']})" for r in reports))

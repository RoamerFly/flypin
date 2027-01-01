"""Exercise one locked-file upgrade in a unique /NOREG scratch tree, never the registered program."""
from pathlib import Path
import argparse
import time
import ctypes as c
from ctypes import wintypes as w
from contextlib import contextmanager
import hashlib
import json
import os
import tempfile
import uuid
import zipfile

def require(test, error):
    if not test:
        raise RuntimeError(error)

def sha(file):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def package(ledger, revision, version):
    evidence = ledger / ("win-" + revision)
    folder = Path((evidence / "path.txt").read_text(encoding="utf-8-sig").strip()).resolve(strict=True)
    require(folder == Path(tempfile.gettempdir()).resolve() / ("FlyPin-restore101-win-" + revision), "unknown build root")
    exe = folder / "packages" / f"FlyPin-Desktop-{version}-Windows-x64-installer.exe"
    require(exe.resolve(strict=True) == exe, "unexpected installer link")
    require(sha(exe) + "  " + exe.name in (evidence / "SHA256SUMS.txt").read_text(encoding="utf-8-sig").splitlines(), "installer digest")
    proof = json.loads((evidence / "payload-delta.json").read_bytes())
    require(proof["installer"]["matchesPortable"] and proof["version"] == version, "no preflight")
    source = json.loads((evidence / "nsis-input.json").read_text(encoding="utf-8-sig"))
    require(source["Hash"].upper() == "91E873379A255A10C4288F22F9603C7B45527462B7A25199FB8843797D94CB94", "unknown /NOREG script")
    return exe

class Startup(c.Structure):
    _fields_ = [("cb", w.DWORD), ("reserved", w.LPWSTR), ("desktop", w.LPWSTR), ("title", w.LPWSTR),
                ("geometry", w.DWORD * 7), ("flags", w.DWORD), ("show", w.WORD), ("length", w.WORD),
                ("extra", c.c_void_p), ("stdin", w.HANDLE), ("stdout", w.HANDLE), ("stderr", w.HANDLE)]

class Process(c.Structure):
    _fields_ = [("process", w.HANDLE), ("thread", w.HANDLE), ("pid", w.DWORD), ("tid", w.DWORD)]

@contextmanager
def isolated_desktop():
    user = c.WinDLL("user32", use_last_error=True)
    user.CreateDesktopW.restype = w.HANDLE
    user.CloseDesktop.argtypes = [w.HANDLE]
    name = "FlyPinSetup-" + uuid.uuid4().hex
    desktop = user.CreateDesktopW(name, None, None, 0, 0x02000000, None)
    if not desktop:
        raise c.WinError(c.get_last_error())
    try:
        yield name
    finally:
        user.CloseDesktop(desktop)

def check_upgrade(ledger, previous, current, source_version, version):
    old = package(ledger, previous, source_version)
    new = package(ledger, current, version)
    evidence = ledger / ("win-" + current) / "locked-upgrade"
    evidence.mkdir()
    scratch = new.parent.parent / ("transaction-" + uuid.uuid4().hex)
    scratch.mkdir()
    root = scratch / "隔离 安装"
    require(scratch.resolve(strict=True) == scratch and not root.exists(), "not a fresh scratch directory")
    os.environ["TEMP"] = os.environ["TMP"] = str(scratch)
    kernel = c.WinDLL("kernel32", use_last_error=True)
    (evidence / "scratch.txt").write_text(str(scratch), encoding="utf-8")

    def note(value):
        with (evidence / "checks.txt").open("a",encoding="utf-8") as log:
            print(value, file=log)
        print(value, flush=True)

    def run(app, desktop, remove=False, locked=False, clear_fixture_cache=False):
        require(root.resolve() == root and root.parent == scratch and root.name == "隔离 安装", "untrusted destination")
        if root.exists():
            marker = root / ".flypin-desktop-install"
            if marker.exists():
                require(marker.read_bytes() == b"isolated", "not isolated")
            else:
                require(not remove and set(tree()) == {"env/data/历史/测试图.png","env/data/close-to-tray"},
                        "expected just the retained synthetic profile")
        require(app.resolve(strict=True) == app and (app == root / "Uninstall.exe" if remove else app in (old,new)), "wrong setup")
        # NSIS must receive the destination unquoted as the very last argument.
        # Normal NSIS removal relaunches from TEMP, which lets it delete the
        # original uninstaller. Forcing in-place uninstallation prevents that.
        suffix = "" if remove else f" /D={root}"
        if clear_fixture_cache:
            require(remove, "cache selection only during test removal")
            suffix = " /DELCACHE"
        command = c.create_unicode_buffer(f'"{app}" /S /NOREG{suffix}')
        si = Startup()
        si.cb = c.sizeof(si)
        si.desktop = desktop
        si.flags = 1
        pi = Process()
        if not kernel.CreateProcessW(str(app),command,None,None,False,0x08000000,None,str(scratch),c.byref(si),c.byref(pi)):
            raise c.WinError(c.get_last_error())
        try:
            require(kernel.WaitForSingleObject(w.HANDLE(pi.process),150000) == 0, "setup timed out")
            code = w.DWORD()
            require(kernel.GetExitCodeProcess(w.HANDLE(pi.process),c.byref(code)), "no exit status")
            require(code.value == int(locked), f"unexpected installer status {code.value}")
            if remove:
                deadline = time.monotonic() + 45
                while (app.exists() or (root / ".flypin-desktop-install").exists()) and time.monotonic() < deadline:
                    time.sleep(0.15)
                require(not app.exists(), "uninstaller still present")
            require(not (root / ".flypin-install.lock").exists() and not (root / ".flypin-install").exists(), "pending transaction")
            if not remove:
                require((root / ".flypin-desktop-install").read_bytes() == b"isolated", "registration mode")
        finally:
            kernel.CloseHandle(w.HANDLE(pi.thread))
            kernel.CloseHandle(w.HANDLE(pi.process))

    def tree():
        return {f.relative_to(root).as_posix():sha(f) for f in root.rglob("*") if f.is_file()}

    def same_as_zip():
        archive = new.with_name(new.name.replace("-installer.exe","-portable.zip"))
        installed = tree()
        with zipfile.ZipFile(archive) as z:
            n = 0
            for f in z.infolist():
                if f.is_dir():
                    continue
                with z.open(f) as stream:
                    require(installed[f.filename] == hashlib.file_digest(stream,"sha256").hexdigest(),f.filename)
                n += 1
        require(n > 400 and len(installed) == n + 4, "unexpected application or profile file")
        return n

    def only_generated_cache(desktop):
        # Do not run on another tree. Only the staged package and two generated
        # files may exist in this fresh scratch directory. Nothing is extracted.
        require(all(f.resolve(strict=True)==f and not f.stat().st_file_attributes & 0x400 for f in scratch.rglob("*")),
                "unexpected reparse point")
        sample = root / "env/data/历史/测试图.png"
        config = root / "env/data/close-to-tray"
        outside = scratch / "外部样本.png"
        digest = sha(ledger.parents[2] / "tests/fixtures/ocr/large-line.png")
        cache = root / "env/temp"
        require(sha(sample)==sha(outside)==digest and config.read_bytes()==b"0" and
                cache.is_dir() and not any(cache.iterdir()), "unexpected sample set")
        same_as_zip()
        dummy = cache / "临时片段.part"
        with dummy.open("xb") as f:
            f.write(b"generated cache fixture")
        require(list(cache.rglob("*"))==[dummy], "unknown temp data")
        run(root / "Uninstall.exe", desktop, remove=True, clear_fixture_cache=True)
        require(not cache.exists() and sha(sample)==sha(outside)==digest and config.read_bytes()==b"0" and
                set(tree())=={"env/data/历史/测试图.png","env/data/close-to-tray"}, "selective removal mismatch")
        note("PASS /NOREG /DELCACHE removed only generated cache and test program; preference, history and external image intact")
        note("PASS")
    with isolated_desktop() as desktop:
        run(old, desktop)
        sample = root / "env/data/历史/测试图.png"
        sample.parent.mkdir()
        sample.write_bytes((ledger.parents[2] / "tests/fixtures/ocr/large-line.png").read_bytes())
        config = root / "env/data/close-to-tray"
        config.write_bytes(b"0")
        outside = scratch / "外部样本.png"
        outside.write_bytes(sample.read_bytes())
        digest = sha(sample)
        before = tree()
        note(f"{source_version} /NOREG private desktop prepared, generated data only")
        # Allow reads for journalling and checksums. Refuse rename at the
        # replacement step so that the already moved launcher must be restored.
        kernel.CreateFileW.restype = w.HANDLE
        handle = kernel.CreateFileW(str(root/"FlyPin.Save.dll"),0x80000000,1,None,3,0,None)
        require(handle != w.HANDLE(-1).value, "could not hold the sample assembly")
        try:
            run(new,desktop,locked=True)
        finally:
            kernel.CloseHandle(w.HANDLE(handle))
        require(before == tree(), "rollback changed old tree")
        note(f"PASS locked assembly rejected, {len(before)} original files byte-identical, no pending journal")
        run(new,desktop)
        require(sha(sample) == digest and config.read_bytes()==b"0", "lost settings")
        n = same_as_zip()
        note(f"PASS released lock, {version} upgrade, {n} files match portable, sample and preference retained")
        run(root / "Uninstall.exe",desktop,remove=True)
        require(not (root/"FlyPin.exe").exists() and not (root/".flypin-desktop-install").exists(), "default removal")
        require(sha(sample)==sha(outside)==digest and config.read_bytes()==b"0", "default removal lost data")
        note("PASS standard /NOREG cleanup removed uninstaller and kept generated history, preference and external image")
        run(new,desktop)
        require(sha(sample)==sha(outside)==digest and config.read_bytes()==b"0", "reinstall lost data")
        require((root/"FlyPin.Save.dll").is_file() and (root/"FlyPin.exe").is_file(), "missing after reinstall")
        note("PASS /NOREG reinstall in retained profile, no application launched")
        only_generated_cache(desktop)

if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("previous","current","source_version","version"):
        parser.add_argument(name)
    args = parser.parse_args()
    require(os.name == "nt" and all(len(s)==7 and set(s)<=set("0123456789abcdef") for s in (args.previous,args.current)),
            "use two local Windows build revisions")
    require(all(s.startswith("0.0.") and s[4:].isdigit() for s in (args.source_version,args.version)),
            "only internal 0.0.x packages")
    check_upgrade(Path(__file__).resolve().parents[2]/"artifacts/verification/restore101", **vars(args))

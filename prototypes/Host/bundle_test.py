"""Assemble disposable portable integration archives. Never publishes anything."""
import hashlib
from pathlib import Path
import shutil
import sys
import tarfile
import tempfile
import zipfile

base = Path(sys.argv[1]).resolve()


def checked(path, expected):
    with open(path,"rb") as stream:
        if hashlib.file_digest(stream,"sha256").hexdigest() != expected:
            raise ValueError(f"Unexpected base package: {path}")


def bundle(win):
    rid = "win-x64" if win else "linux-x64"
    label = "Windows-x64.zip" if win else "linux-x64.tar.gz"
    output = base/("FlyPin-internal-"+label)
    if output.exists():
        raise FileExistsError(output)
    with tempfile.TemporaryDirectory(prefix="flypin-host-") as tmp:
        root=Path(tmp)/"FlyPin-portable"
        app=root/"FlyPin"
        host=root/"host"
        (root/"incoming").mkdir(parents=True)
        shutil.copytree(base/rid,host)
        for file in [host/"FlyPin.Host.dll",host/"FlyPin.Updates.dll",
                     host/("coreclr.dll" if win else "libcoreclr.so")]:
            if not file.is_file():
                raise ValueError(f"Missing host file: {file}")
        if win:
            original=Path("artifacts/verification/ocr-repair/FlyPin.zip")
            checked(original,"1109b0267ca05aff80be7a08896e4e56f57e0ae2a5307f5dea0f9563b6a43e9a")
            with zipfile.ZipFile(original) as archive:
                archive.extractall(app)
            shutil.copyfile(base/"legacy/Initial.exe",app/"FlyPin.exe")
            (root/"Start-FlyPin.cmd").write_bytes(b'@"%~dp0host\\FlyPin.Host.exe" --launch\r\n@if errorlevel 1 pause\r\n')
        else:
            original=Path("artifacts/linux-test-0.0.9/FlyPin-0.0.9-linux-x64.tar.gz")
            checked(original,"3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81")
            with tarfile.open(original) as archive:
                archive.extractall(tmp,filter="data")
            (Path(tmp)/"flypin").rename(app)
            for f in (base/"initial").iterdir():
                if f.is_file():
                    shutil.copyfile(f,app/f.name)
            launcher=root/"Start-FlyPin.sh"
            launcher.write_text('#!/bin/sh\nset -eu\ncd "$(dirname "$0")"\nexec ./host/FlyPin.Host --launch\n')
            for file in [app/"FlyPin.Save",host/"FlyPin.Host",launcher]:
                file.chmod(0o755)
        if any((app/"env/data").glob("*")) or any((app/"env/temp").glob("*")):
            raise ValueError("Package contains user data")
        # Compare the complete installed file set after a fresh extraction.
        archive=Path(tmp)/label
        if win:
            with zipfile.ZipFile(archive,"w",compression=zipfile.ZIP_DEFLATED,compresslevel=1) as z:
                for path in sorted(root.rglob("*")):
                    z.write(path,path.relative_to(tmp))
            with zipfile.ZipFile(archive) as z:
                z.extractall(Path(tmp)/"check")
        else:
            with tarfile.open(archive,"w:gz",compresslevel=1) as tar:
                tar.add(root,arcname=root.name)
            with tarfile.open(archive) as tar:
                tar.extractall(Path(tmp)/"check",filter="data")
        def inventory(folder):
            result={}
            for path in folder.rglob("*"):
                if path.is_file():
                    with path.open("rb") as stream:
                        result[path.relative_to(folder)]=hashlib.file_digest(stream,"sha256").hexdigest()
            return result
        recovered=Path(tmp)/"check"/root.name
        files=inventory(root)
        if inventory(recovered)!=files or not (recovered/"incoming").is_dir():
            raise ValueError("Incomplete portable archive")
        shutil.copyfile(archive,output)
        with output.open("rb") as stream:
            print("PASS",output.name,len(files),hashlib.file_digest(stream,"sha256").hexdigest(),flush=True)


for windows in (False,True):
    bundle(windows)

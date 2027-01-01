"""Check an existing local Windows desktop ZIP without launching, building or installing it."""
import argparse
import json
from pathlib import Path
import re
import sys
import tempfile
from zipfile import ZipFile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "prototypes" / "Save"))
from windows_payload import verify


def check(archive):
    match = re.fullmatch(r"FlyPin-Desktop-(\d+\.\d+\.\d+)-Windows-x64-portable\.zip", archive.name)
    if not match:
        raise ValueError("Use a trusted local Windows desktop portable ZIP")
    version = match.group(1)
    with tempfile.TemporaryDirectory(prefix="flypin-payload-") as temp:
        root = Path(temp)
        with ZipFile(archive) as package:
            package.extractall(root)
        verify(root, version)
        print("PASS complete ZIP", archive.name)

        def reject(name, expected, change=None):
            path = root / name
            original = path.read_bytes()
            if change is None:
                path.unlink()
            else:
                path.write_bytes(change(original))
            try:
                verify(root, version)
            except ValueError as error:
                if expected not in str(error):
                    raise
                print("PASS rejected", "changed" if change else "missing", name)
            else:
                raise AssertionError(f"Invalid payload accepted: {name}")
            finally:
                path.write_bytes(original)

        for name in ("env/recorder/NAudio.Wasapi.dll", "env/ocr/tesseract-core-lstm.wasm",
                     "System.Text.Json.dll", "env/recorder/System.Text.Json.dll"):
            reject(name, name)
        reject("env/recorder/FlyPin.Recording.runtimeconfig.json", "self-contained FlyPin.Recording",
               lambda _: b'{"runtimeOptions":{"tfm":"net10.0"}}')
        reject("env/recorder/NAudio.Core.dll", "Changed desktop component",
               lambda data: data[:-1] + bytes([data[-1] ^ 1]))

        def remove_entry(data):
            manifest = json.loads(data)
            manifest["files"].pop()
            return json.dumps(manifest).encode()

        reject("env/runtime-manifest.json", "runtime-manifest.json", remove_entry)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    check(parser.parse_args().archive)

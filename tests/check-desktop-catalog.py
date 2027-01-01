"""Build synthetic updates and a disposable signed catalog for the .NET reader."""
from base64 import b64encode
import hashlib
import io
import json
from pathlib import Path
import sys
import tarfile
import zipfile

from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import padding, rsa

project = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(project / "scripts"))
import desktop_catalog as dc


def rejected(call, reason):
    try:
        call()
    except ValueError:
        return
    raise AssertionError(f"Accepted {reason}")


def main(root):
    root.mkdir(parents=True, exist_ok=False)
    version, minimum, commit = "1.2.3", "1.0.0", "0123456789abcdef" * 2 + "01234567"
    notes = "离线合成清单 · 测试专用"
    names = {
        "win-x64": {"nsis": "FlyPin-Desktop-1.2.3-Windows-x64-installer.exe",
                    "zip": "FlyPin-Desktop-1.2.3-Windows-x64-portable.zip"},
        "linux-x64": {"AppImage": "FlyPin-1.2.3-linux-x64.AppImage", "deb": "flypin_1.2.3-1_amd64.deb",
                      "rpm": "flypin-1.2.3-1.x86_64.rpm", "tar.gz": "FlyPin-1.2.3-linux-x64.tar.gz"},
        **{rid: {kind: f"FlyPin-1.2.3-{rid}.{kind}" for kind in ("dmg", "zip")}
           for rid in ("osx-arm64", "osx-x64")},
    }
    windows = b"synthetic Windows payload\n" * 16
    linux = b"synthetic Linux payload\n" * 11
    expanded = {("win-x64", "zip"): len(windows), ("linux-x64", "tar.gz"): len(linux)}

    def payload():
        return dc.payload(root, version, minimum, commit, notes)

    for rid, formats in names.items():
        if rid == "osx-x64":
            rejected(payload, "missing osx-x64 target")
        folder = root / rid
        folder.mkdir()
        artifacts = []
        for kind, name in formats.items():
            path = folder / name
            if (rid, kind) == ("win-x64", "zip"):
                with zipfile.ZipFile(path, "x", zipfile.ZIP_DEFLATED) as archive:
                    archive.writestr("FlyPin.exe", windows)
            elif kind == "tar.gz":
                with tarfile.open(path, "x:gz") as archive:
                    item = tarfile.TarInfo("flypin/FlyPin.Save")
                    item.size, item.mode = len(linux), 0o755
                    archive.addfile(item, io.BytesIO(linux))
            else:
                path.write_bytes(("fixture " + name).encode())
            body = path.read_bytes()
            artifacts.append(dict(path=name, bytes=len(body), sha256=hashlib.sha256(body).hexdigest()))
        candidate = dict(schema=1, commit=commit, version=version, rid=rid, artifacts=artifacts)
        (folder / "candidate.json").write_text(json.dumps(candidate), encoding="utf-8")

    data = payload()
    entries = json.loads(data)["packages"]
    expected = {(rid, kind): name for rid, formats in names.items() for kind, name in formats.items()}
    if len(entries) != 10 or {(e["rid"], e["format"]): e["asset"] for e in entries} != expected:
        raise AssertionError("Unexpected desktop package names or formats")
    for entry in entries:
        key = entry["rid"], entry["format"]
        if key in expanded and entry["expandedBytes"] != expanded[key]:
            raise AssertionError(f"Wrong expandedBytes for {key}")

    key = rsa.generate_private_key(public_exponent=65537, key_size=2048)
    numbers = key.public_key().public_numbers()
    modulus = b64encode(numbers.n.to_bytes(256, "big"))
    exponent = b64encode(numbers.e.to_bytes(3, "big"))
    public = (b"<RSAKeyValue><Modulus>" + modulus + b"</Modulus><Exponent>" + exponent
              + b"</Exponent></RSAKeyValue>")
    signature = key.sign(data, padding.PKCS1v15(), hashes.SHA256())
    bad = signature[:-1] + bytes([signature[-1] ^ 1])
    rejected(lambda: dc.envelope(data, bad, public), "invalid signature")
    catalog = dc.envelope(data, signature, public)
    (root / "catalog.json").write_bytes(catalog)
    (root / "public.xml").write_bytes(public)
    print("PASS synthetic catalog: 4 targets, 10 packages, expanded sizes, missing target and bad signature")


if __name__ == "__main__":
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python -B tests/check-desktop-catalog.py NEW_DIRECTORY")
    main(Path(sys.argv[1]).absolute())

"""Build isolated, offline test inputs. The signing key never leaves this process."""
import base64
import hashlib
import json
from pathlib import Path
import shutil
import sys
import tarfile
import tempfile
import zipfile
from cryptography.hazmat.primitives import hashes
from cryptography.hazmat.primitives.asymmetric import padding, rsa

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"Updates"))
from portable_metadata import metadata

base = Path(sys.argv[1]).resolve()
dest = base/"fixtures"
dest.mkdir()
key = rsa.generate_private_key(public_exponent=65537,key_size=2048)
def b64(b):
    return base64.b64encode(b).decode("ascii")
def num(n):
    return b64(n.to_bytes((n.bit_length()+7)//8,"big"))

public = key.public_key().public_numbers()
(dest/"fixture.xml").write_text(f"<RSAKeyValue><Modulus>{num(public.n)}</Modulus><Exponent>{num(public.e)}</Exponent></RSAKeyValue>")
def sign(folder, archive, version):
    item = metadata(archive)
    data = dict(schema=2,product="FlyPin",channel="stable",version=version,minimumVersion="1.0.0",
                notes="Offline host integration",packages=[item])
    encoded = json.dumps(data).encode()
    signed = key.sign(encoded,padding.PKCS1v15(),hashes.SHA256())
    (folder/"catalog.json").write_text(json.dumps(dict(payload=b64(encoded),signature=b64(signed))))
    print(item,flush=True)

linux = dest/"linux"
linux.mkdir()
with tempfile.TemporaryDirectory(prefix="flypin-host-build-") as tmp:
    old = Path("artifacts/linux-test-0.0.9/FlyPin-0.0.9-linux-x64.tar.gz")
    with old.open("rb") as f:
        if hashlib.file_digest(f,"sha256").hexdigest()!="3ab7f7a528e30c9272df165d1864bac95f29512402fbd845e82b4e83bc24bf81":
            raise ValueError("unexpected Linux base")
        f.seek(0)
        with tarfile.open(fileobj=f) as tar:
            tar.extractall(tmp,filter="data")
    package = Path(tmp)/"flypin"
    for f in (base/"editor").iterdir():
        if f.is_file():
            shutil.copyfile(f,package/f.name)
    (package/"FlyPin.Save").chmod(0o755)
    archive=linux/"FlyPin-1.0.1-linux-x64.tar.gz"
    with tarfile.open(archive,"w:gz",compresslevel=1) as tar:
        tar.add(package,arcname="flypin")
    sign(linux,archive,"1.0.1")

windows = dest/"windows"
windows.mkdir()
archive=windows/"FlyPin-1.0.2-Windows-x64-portable.zip"
with zipfile.ZipFile("artifacts/verification/ocr-repair/FlyPin.zip") as original, zipfile.ZipFile(
        archive,"w",compression=zipfile.ZIP_DEFLATED,compresslevel=1) as new:
    for entry in original.infolist():
        if entry.filename=="FlyPin.exe":
            new.write(base/"legacy"/"FlyPin.exe",entry.filename)
        elif entry.is_dir():
            new.mkdir(entry.filename)
        else:
            with original.open(entry) as src,new.open(entry.filename,"w") as out:
                shutil.copyfileobj(src,out)
sign(windows,archive,"1.0.2")

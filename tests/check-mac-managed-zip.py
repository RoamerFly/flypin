"""Check the transfer of a small fresh managed Mac installation on a Unix filesystem."""
import hashlib
from pathlib import Path
import stat
import sys
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
sys.path.insert(0, str(ROOT / "prototypes/Save"))
from candidate_inventory import auxiliary
from mac_distribution import package_managed
from mac_signing import APP_TOOLS, HOST_TOOLS
from package_notices import require

with tempfile.TemporaryDirectory(prefix="FlyPin 管理 ") as temp:
    root = Path(temp) / "FlyPin-managed"
    (root / "incoming").mkdir(parents=True)
    for folder, tools in (("FlyPin.app/Contents/MacOS", APP_TOOLS), ("host", HOST_TOOLS)):
        for name in tools:
            target = root / folder / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(name.encode())
            target.chmod(0o755)
    archive, hashes = package_managed(root, "osx-arm64", "0.0.11")
    require({archive.name, hashes.name} == auxiliary("osx-arm64", "0.0.11"), "Candidate output mismatch")
    with ZipFile(archive) as package:
        require(package.getinfo("FlyPin-managed/incoming/").is_dir(), "Missing inbox")
        for line in hashes.read_text("utf-8").splitlines():
            checksum, name = line.split("  ", 1)
            require(package.getinfo(name).external_attr >> 16 & stat.S_IXUSR, "Mode lost")
            require(hashlib.sha256(package.read(name)).hexdigest() == checksum, "Bytes changed")
        require(len(package.infolist()) == 1 + len(APP_TOOLS) + len(HOST_TOOLS), "Unexpected contents")
    (root / "incoming/other.zip").write_bytes(b"not an installation file")
    try:
        package_managed(root, "osx-x64", "0.0.11")
    except ValueError as error:
        require("incoming" in str(error), "Unexpected failure")
    else:
        raise ValueError("Nonempty inbox was accepted")
    print("PASS managed archive, standalone host, Unix modes, inventory, empty inbox and exclusion of pending updates")

"""Prepare a schema 2 desktop catalog or bind a detached signature. Never signs or publishes."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import sys
import tarfile
import xml.etree.ElementTree as ET
import zipfile

from candidate_inventory import inventory, packages

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "prototypes/Updates"))
from portable_metadata import metadata

LIMIT = 256 * 1024


def version_tuple(value):
    if not re.fullmatch(r"(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}", value):
        raise ValueError("Expected X.Y.Z without leading zeros")
    parts = tuple(map(int, value.split(".")))
    if max(parts) >= 65535:
        raise ValueError("Version component too large")
    return parts


def encode(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf-8")


def payload(root: Path, version: str, minimum: str, commit: str, notes: str) -> bytes:
    """Exactly ten primary packages, always in PackageCatalog target order."""
    if version_tuple(minimum) > version_tuple(version):
        raise ValueError("The minimum installed version exceeds the target version")
    if not re.fullmatch("[0-9a-f]{40}", commit):
        raise ValueError("A full lowercase Git revision is required")
    if not notes.strip() or len(notes.encode("utf-16-le")) > 44000 or "\0" in notes:
        raise ValueError("Missing or oversized update notes")
    root = root.absolute()
    report = inventory(root, version, commit)
    missing = [f"{rid}/{fmt}" for rid, target in report["targets"].items() for fmt in target["missingFormats"]]
    if missing:
        raise ValueError("Missing candidate packages: " + ", ".join(missing))
    entries = []
    for rid, formats in packages(version).items():
        target = report["targets"][rid]
        files = {item["format"]: item for item in target["artifacts"] if item["format"]}
        for fmt, name in formats.items():
            item = files[fmt]
            if not 0 < item["bytes"] <= 2 * 1024**3:
                raise ValueError(f"Package length outside the client's supported range: {name}")
            row = dict(rid=rid, format=fmt, asset=name, length=item["bytes"], sha256=item["sha256"])
            if (rid, fmt) in (("win-x64", "zip"), ("linux-x64", "tar.gz")):
                details = metadata(root / target["directory"] / item["path"])
                if any(details[k] != v for k, v in row.items()):
                    raise ValueError(f"Portable input changed while reading: {name}")
                if not 0 < details["expandedBytes"] <= 4 * 1024**3:
                    raise ValueError(f"Invalid expanded size: {name}")
                row = details
            entries.append(row)
    return encode(dict(schema=2, product="FlyPin", channel="stable", version=version,
                       minimumVersion=minimum, notes=notes, packages=entries))


def envelope(data: bytes, signature: bytes, public_xml: bytes) -> bytes:
    """Accept only a signature for the exact payload bytes, using the client's public key."""
    from cryptography.exceptions import InvalidSignature
    from cryptography.hazmat.primitives import hashes
    from cryptography.hazmat.primitives.asymmetric import padding, rsa

    if not 0 < len(data) <= LIMIT or not 256 <= len(signature) <= 2048 or len(public_xml) > 8192:
        raise ValueError("Invalid input lengths")
    doc = ET.fromstring(public_xml)
    if doc.tag != "RSAKeyValue" or sorted(child.tag for child in doc) != ["Exponent", "Modulus"]:
        raise ValueError("Expected a public update key")

    def number(name):
        return int.from_bytes(base64.b64decode(doc.findtext(name).strip(), validate=True), "big")

    verifier = rsa.RSAPublicNumbers(number("Exponent"), number("Modulus")).public_key()
    if verifier.key_size < 2048:
        raise ValueError("Invalid update key size")
    try:
        verifier.verify(signature, data, padding.PKCS1v15(), hashes.SHA256())
    except InvalidSignature as exc:
        raise ValueError("Signature does not match the selected packages and notes") from exc
    encoded = encode(dict(payload=base64.b64encode(data).decode("ascii"),
                          signature=base64.b64encode(signature).decode("ascii")))
    if len(encoded) > LIMIT:
        raise ValueError("Signed catalog too large for FlyPin")
    return encoded


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True, help="Parent of the four candidate directories")
    parser.add_argument("--commit", required=True)
    parser.add_argument("--version", required=True)
    parser.add_argument("--minimum", required=True)
    parser.add_argument("--notes", type=Path, required=True, help="UTF-8 plain text")
    parser.add_argument("--signature", type=Path, help="Detached binary signature supplied by the signing job")
    parser.add_argument("--output", type=Path, required=True, help="New output file outside the candidate root")
    args = parser.parse_args()
    if args.output.resolve().is_relative_to(args.root.resolve()):
        parser.error("Keep the input packages unchanged; use a different output directory")
    if (args.output.name.lower() == "catalog.json") != (args.signature is not None):
        parser.error("Only an authenticated catalog can be named catalog.json; use catalog.payload for signing input")
    try:
        data = payload(args.root, args.version, args.minimum, args.commit,
                       args.notes.read_text(encoding="utf-8-sig"))
        if args.signature:
            data = envelope(data, args.signature.read_bytes(), (ROOT / "assets/update-public-key.xml").read_bytes())
        with args.output.open("xb") as output:
            output.write(data)
        print("Signed catalog" if args.signature else "Unsigned payload for offline signing",
              args.output, hashlib.sha256(data).hexdigest())
    except (OSError, ValueError, ET.ParseError, zipfile.BadZipFile, tarfile.TarError, ImportError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    main()

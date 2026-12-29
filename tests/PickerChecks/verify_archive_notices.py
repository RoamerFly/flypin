"""Check the actual test archives without installing, extracting, or using a package cache."""

import hashlib
import json
import sys
import tarfile
import zipfile
from pathlib import Path


def check_archive(path, rid, managed):
    index = {}
    docs = {}

    def add(name, stream):
        if name in index or name.startswith("/") or ".." in name.split("/"):
            raise ValueError(f"invalid archive entry: {name}")
        h = hashlib.sha256()
        size = 0
        keep = name.endswith((".deps.json", "/inventory.json"))
        payload = bytearray()
        with stream:
            while chunk := stream.read(1024 * 1024):
                h.update(chunk)
                size += len(chunk)
                if keep:
                    payload.extend(chunk)
        index[name] = (size, h.hexdigest())
        if keep:
            docs[name] = json.loads(payload)

    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as src:
            for entry in src.infolist():
                if not entry.is_dir():
                    add(entry.filename, src.open(entry))
    else:
        with tarfile.open(path, "r|gz") as src:
            for entry in src:
                if entry.isfile():
                    add(entry.name, src.extractfile(entry))

    def location(program):
        suffix = program + ".deps.json"
        name, = (p for p in docs if p.split("/")[-1] == suffix)
        return name[:-len(suffix)]

    def equal(left, right, label):
        if left != right:
            raise ValueError(f"{label}: {left} != {right}")

    def match(root, item):
        file = root + item["path"]
        size, digest = index[file]
        equal(digest, item["sha256"], file)
        if not size or size != item.get("bytes", size):
            raise ValueError(f"unexpected file length: {file}")

    app = location("FlyPin.Save")
    reports = {}
    targets = {"FlyPin.Save": app + "env/notices/", "FlyPin.Recording": app + "env/notices/recorder/"}
    if managed:
        targets["FlyPin.Host"] = location("FlyPin.Host") + "notices/"
    for program, notices in targets.items():
        base = location(program)
        deps = docs[base + program + ".deps.json"]
        target = deps["runtimeTarget"]["name"]
        equal(target.rsplit("/", 1)[-1], rid, program)
        inventory = docs[notices + "inventory.json"]
        equal(inventory["rid"], rid, notices)
        packages = inventory["packages"]
        expected = [k.removeprefix("runtimepack.") for k in deps["targets"][target]
                    if deps["libraries"][k]["type"] != "project"]
        declared = [p["package"] + "/" + p["version"] for p in packages]
        equal(sorted(expected), sorted(declared), program + " runtime dependency list")
        assets = materials = 0
        for package in packages:
            if not package["notices"] or not package["license"]:
                raise ValueError("missing offline license for " + package["package"])
            for item in package["files"]:
                match(base, item)
                assets += 1
            for item in package["notices"]:
                match(notices, item)
                materials += 1
        reports[program] = dict(dependencies=declared, binaries=assets, offline_documents=materials)
        if program != "FlyPin.Recording":
            for item in ("LICENSE", "COMMERCIAL.md", "TRADEMARKS.md", "THIRD_PARTY_NOTICES.md"):
                if not index[notices + "FlyPin/" + item][0]:
                    raise ValueError("missing project material " + item)

    catalog = docs[targets["FlyPin.Save"] + "inventory.json"]
    extras = ["ocr", "encoder"]
    if rid == "linux-x64":
        extras += ["clipboard"]
        match(app, catalog["portal_monitor"])
        if not index[app + catalog["portal_monitor"]["license"]][0]:
            raise ValueError("missing PipeWire notice")
    for kind in extras:
        data = catalog[kind]
        for item in data["files"]:
            match(app, item)
        licenses = ["env/licenses/OCR-LICENSE.txt", "env/licenses/Node-LICENSE.txt"] if kind == "ocr" else [data["license"]]
        for license_file in licenses:
            if not index[app + license_file][0]:
                raise ValueError("missing material " + license_file)
        reports[kind] = dict(files=len(data["files"]), licenses=licenses,
                             version=data["engine"] if kind == "ocr" else data["version"])
    return reports


if __name__ == "__main__":
    folder, version, rid = sys.argv[1:]
    output = Path("artifacts/parity")
    output.mkdir(parents=True, exist_ok=True)
    ext = ".tar.gz" if rid == "linux-x64" else ".zip"
    names = [f"FlyPin-{version}-{rid}{ext}", f"FlyPin-Desktop-{version}-{rid}-managed{ext}"]
    proof = {}
    for name in names:
        try:
            proof[name] = check_archive(Path(folder) / name, rid, "-managed." in name)
        except Exception as failure:
            print(f"::error title={rid} offline-notices::{str(failure)[:280]}")
            raise
    blob = json.dumps(proof, indent=2, ensure_ascii=False, sort_keys=True).encode("utf-8")
    (output / f"{rid}-notices.json").write_bytes(blob)
    n = sum(sum(p.get("offline_documents", 0) for p in report.values()) for report in proof.values())
    print(f"::notice title={rid} offline-notices::PASS 2 archives, {n} dependency notice entries, {hashlib.sha256(blob).hexdigest()}")

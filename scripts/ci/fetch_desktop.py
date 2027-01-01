"""Fetch only pinned desktop inputs for one GitHub-hosted runner."""
import argparse
import concurrent.futures
import hashlib
import json
from pathlib import Path
import shutil
import sys
import tarfile
import tempfile
import time
from urllib.parse import urlparse
from urllib.request import urlopen

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "prototypes/Save"))
from stage_ocr import NODE, CORE, digest
from linux_encoder import FILES, WHEEL
from build_macos import ENCODERS

TESS = "87416418657359cb625c412a48b6e1d6d41c29bd"
ENGINE = "52839d8632e336952ce1131145d169518e978cd144c642e41e4f03e2b4d2f77e"


def verify(path, expected):
    if not path.is_file() or path.is_symlink() or digest(path) != expected:
        raise ValueError("Unexpected contents for " + path.name)


def fetch(url, path, expected):
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists():
        verify(path, expected)
        return
    for attempt in range(3):
        try:
            with tempfile.TemporaryDirectory(dir=path.parent) as folder:
                part = Path(folder) / path.name
                with urlopen(url, timeout=75) as response, part.open("xb") as output:
                    if urlparse(response.url).scheme != "https":
                        raise ValueError("Expected HTTPS")
                    shutil.copyfileobj(response, output)
                verify(part, expected)
                part.rename(path)
                print("Verified", path.name, flush=True)
            return
        except OSError:
            if attempt == 2:
                raise
            time.sleep(2 ** attempt)


def encoder(rid, dest):
    expected = WHEEL if rid == "linux-x64" else ENCODERS[rid][2]
    with urlopen("https://pypi.org/pypi/imageio-ffmpeg/0.8.2/json", timeout=45) as response:
        files = json.load(response)["urls"]
    item, = [f for f in files if f["digests"]["sha256"] == expected]
    url, name = item["url"], item["filename"]
    if not url.startswith("https://files.pythonhosted.org/") or Path(name).name != name:
        raise ValueError("Unexpected PyPI URL or filename")
    fetch(url, dest / name, expected)


def engine(dest):
    archive = dest / "tesseract.js-core-6.1.1.tgz"
    fetch("https://registry.npmjs.org/tesseract.js-core/-/" + archive.name, archive, ENGINE)
    with tarfile.open(archive, "r:gz") as pkg:
        for name, expected in CORE.items():
            if name.startswith("models/"):
                continue
            item = pkg.getmember("package/" + name)
            if not item.isfile():
                raise ValueError("Expected a regular OCR asset")
            path = dest / "ocr" / name
            with pkg.extractfile(item) as stream:
                data = stream.read()
            if hashlib.sha256(data).hexdigest() != expected:
                raise ValueError("Unexpected OCR contents for " + name)
            path.write_bytes(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rid", choices=("linux-x64", "osx-x64", "osx-arm64", "win-x64"))
    parser.add_argument("dest", type=Path)
    parser.add_argument("--ocr-only", action="store_true", help="Stage OCR prerequisites without the video encoder")
    opts = parser.parse_args()
    rid, dest = opts.rid, opts.dest
    if rid == "win-x64" and not opts.ocr_only:
        parser.error("Windows requires --ocr-only and the pinned install-recording.ps1 archive")
    (dest / "ocr/models").mkdir(parents=True, exist_ok=True)
    if rid != "win-x64":
        gpl = "FFmpeg-GPL-3.txt"
        source = Path(__file__).parent / "licenses" / gpl
        verify(source, FILES["env/licenses/" + gpl])
        shutil.copyfile(source, dest / gpl)
    suffix, checksum = NODE[rid]
    archive = "node-v22.22.2-" + suffix
    with concurrent.futures.ThreadPoolExecutor(max_workers=5) as pool:
        tasks = [pool.submit(fetch, "https://nodejs.org/dist/v22.22.2/" + archive, dest / archive, checksum),
                 pool.submit(engine, dest)]
        if not opts.ocr_only:
            tasks.append(pool.submit(encoder, rid, dest))
        for name, expected in CORE.items():
            if name.startswith("models/"):
                url = f"https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/{TESS}/{Path(name).name}"
                tasks.append(pool.submit(fetch, url, dest / "ocr" / name, expected))
        for task in tasks:
            task.result()


if __name__ == "__main__":
    main()

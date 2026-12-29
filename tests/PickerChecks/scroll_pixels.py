"""Inspect page order and all pixels of FlyPin's two Skia PDF fixtures."""
from pathlib import Path
import re
import sys
import zlib

from PIL import Image


def stream(obj):
    head, raw = re.split(rb"\bstream\r?\n", obj, maxsplit=1)
    n = int(re.search(rb"/Length (\d+)", head)[1])
    assert raw[n:].strip() == b"endstream"
    return zlib.decompress(raw[:n]) if b"/FlateDecode" in head else raw[:n]


def verify(directory):
    messages = []
    for axis in ("vertical", "horizontal"):
        path = directory / (axis + "-3201.pdf")
        with Image.open(path.with_suffix(".png")) as source:
            whole = source.convert("RGB")
        across = axis == "horizontal"
        assert whole.size == ((3201, 96) if across else (96, 3201))
        data = path.read_bytes()
        assert data.startswith(b"%PDF-") and data.rstrip().endswith(b"%%EOF")
        objects = dict(re.findall(rb"(?ms)^(\d+) 0 obj\r?\n(.*?)\r?\nendobj", data))
        kids = re.search(rb"/Kids\s*\[([^]]+)\]", data)[1]
        pages = re.findall(rb"(\d+) 0 R", kids)
        assert len(pages) == 3
        for page_id, pos, span in zip(pages, (0,1600,3200), (1600,1600,1), strict=True):
            page = objects[page_id]
            size = tuple(map(int, re.search(rb"/MediaBox\s*\[0 0 (\d+) (\d+)\]", page).groups()))
            expected = whole.crop((pos,0,pos+span,96) if across else (0,pos,96,pos+span))
            assert expected.size == size, (path, page_id, size)
            key, ref = re.search(rb"/XObject\s*<<\s*/(X\d+) (\d+) 0 R", page).groups()
            content = stream(objects[re.search(rb"/Contents (\d+) 0 R", page)[1]])
            assert b"/" + key + b" Do" in content
            image = objects[ref]
            assert b"/DeviceRGB" in image and b"/BitsPerComponent 8" in image
            assert tuple(map(int, re.search(rb"/Width (\d+)\s*/Height (\d+)", image).groups())) == size
            assert stream(image) == expected.tobytes(), (path, pos, size)
            messages.append(f"{axis} {pos}:{pos+span} {size} exact RGB")
    result = "\n".join(messages) + "\nPASS\n"
    (directory / "decoded-pages.txt").write_text(result, encoding="utf-8")
    print(result)


if __name__ == "__main__":
    for folder in sys.argv[1:]:
        verify(Path(folder))

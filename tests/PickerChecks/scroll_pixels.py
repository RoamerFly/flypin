"""Inspect page order and all pixels of FlyPin's two Skia PDF fixtures."""
from pathlib import Path
import re
import sys
import zlib

def stream(obj):
    head, raw = re.split(rb"\bstream\r?\n", obj, maxsplit=1)
    n = int(re.search(rb"/Length (\d+)", head)[1])
    assert raw[n:].strip() == b"endstream"
    return zlib.decompress(raw[:n]) if b"/FlateDecode" in head else raw[:n]


def verify_join(directory, axis):
    """Validate the exported page tree independently of the FlyPin renderer."""
    if not __debug__:
        raise RuntimeError("PDF assertions must be enabled")
    across = axis == "horizontal"
    data = (directory / (axis + ".pdf")).read_bytes()
    assert data.startswith(b"%PDF-") and data.rstrip().endswith(b"%%EOF")
    objects = dict(re.findall(rb"(?ms)^(\d+) 0 obj\r?\n(.*?)\r?\nendobj", data))
    kids = re.search(rb"/Kids\s*\[([^]]+)\]", data)[1]
    pages = re.findall(rb"(\d+) 0 R", kids)
    assert len(pages) == 2
    for index, page_id in enumerate(pages):
        page = objects[page_id]
        span = (1600, 112)[index]
        size = (span, 100) if across else (100, span)
        assert tuple(map(int, re.search(rb"/MediaBox\s*\[0 0 (\d+) (\d+)\]", page).groups())) == size
        key, ref = re.search(rb"/XObject\s*<<\s*/(X\d+) (\d+) 0 R", page).groups()
        assert b"/" + key + b" Do" in stream(objects[re.search(rb"/Contents (\d+) 0 R", page)[1]])
        image = objects[ref]
        assert b"/DeviceRGB" in image and b"/BitsPerComponent 8" in image and b"/SMask" not in image
        assert tuple(map(int, re.search(rb"/Width (\d+)\s*/Height (\d+)", image).groups())) == size
        actual = stream(image)
        assert len(actual) == size[0]*size[1]*3
        # After moving the blue image up, it occupies the first 500 pixels.
        # White covers the 12 px gap, shorter blue edge and both clear holes.
        for pos in range(size[0]*size[1]):
            y, x = divmod(pos, size[0])
            d, cross = (x, y) if across else (y, x)
            d += 1600*index
            base = 0 if d < 512 else 512
            white = (d < 512 and (d >= 500 or cross >= 80)) or (10 <= d-base < 32 and 10 <= cross < 32)
            color = b"\xff\xff\xff" if white else b"\xff\0\0" if base else b"\0\0\xff"
            assert actual[pos*3:pos*3+3] == color, (axis,index,x,y,actual[pos*3:pos*3+3],color)
    return f"{axis} 1600 + 112, 171200 exact RGB pixels, white gaps and original order after return"


def verify(directory):
    from PIL import Image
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

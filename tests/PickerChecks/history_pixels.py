"""Check history PDF page order and marks without FlyPin's image reader."""
from pathlib import Path
import re
import sys

from scroll_pixels import stream


def verify(folder):
    data = (folder / "out" / "复核照片.pdf").read_bytes()
    assert data.startswith(b"%PDF-") and data.rstrip().endswith(b"%%EOF")
    objects = dict(re.findall(rb"(?ms)^(\d+) 0 obj\r?\n(.*?)\r?\nendobj", data))
    kids = re.search(rb"/Kids\s*\[([^]]+)\]", data)[1]
    pages = re.findall(rb"(\d+) 0 R", kids)
    assert len(set(pages)) == len(pages) == 3
    report = []
    for identifier, color in zip(pages, [b"\0\0\xff", b"\0\xff\0", b"\xff\0\0"], strict=True):
        page = objects[identifier]
        assert re.search(rb"/MediaBox\s*\[0 0 120 80\]", page)
        key, ref = re.search(rb"/XObject\s*<<\s*/(X\d+) (\d+) 0 R", page).groups()
        content = stream(objects[re.search(rb"/Contents (\d+) 0 R", page)[1]])
        assert b"/" + key + b" Do" in content
        image = objects[ref]
        assert b"/DeviceRGB" in image and b"/BitsPerComponent 8" in image
        assert re.search(rb"/Width 120\s*/Height 80\b", image)
        expected = b"".join(b"\0\0\0" if 20 <= x < 45 and 30 <= y < 50 else color
                            for y in range(80) for x in range(120))
        pixels = stream(image)
        assert pixels == expected, (identifier, color.hex(), len(pixels), pixels.count(b"\0\0\0"))
        report.append(f"Page {len(report)+1} #{color.hex()} 120 x 80 exact RGB, cover 25 x 20")
    result = "\n".join([*report, "PASS", ""])
    print(result)
    (folder / "decoded-history.txt").write_text(result, encoding="utf-8")


if __name__ == "__main__":
    verify(Path(sys.argv[1]))

"""Read the generated test-only PNGs and Skia print PDF without the application."""
from pathlib import Path
import re
import sys

from PIL import Image
from scroll_pixels import stream


def verify_pins(directory):
    root = directory / "pin-output"
    with Image.open(root / "original.png") as source:
        original = source.convert("RGBA")
    assert original.size == (400, 360)
    assert original.getpixel((72,56)) == (32,112,176,255)
    assert original.getpixel((120,264)) == (255,255,255,128)
    with Image.open(root / "view.png") as source:
        view = source.convert("RGBA")
    assert view.size == (160,80)
    assert view.getpixel((36,36)) == (0,0,0,64) and view.getpixel((130,16))[3] == 0
    assert all(abs(a-b) <= 1 for a,b in zip(view.getpixel((140,60)),(255,102,153,128)))
    with Image.open(root / "快存_160x80.png") as saved:
        assert view.size == saved.size and view.tobytes() == saved.convert("RGBA").tobytes()
    return "original 400x360; transformed view and quick 160x80 exactly equal; alpha 0/64/128/255"


def verify_letter(directory):
    data = (directory/"letter.pdf").read_bytes()
    assert data.startswith(b"%PDF-") and data.rstrip().endswith(b"%%EOF")
    objects = dict(re.findall(rb"(?ms)^(\d+) 0 obj\r?\n(.*?)\r?\nendobj", data))
    pages = re.findall(rb"(\d+) 0 R", re.search(rb"/Kids\s*\[([^]]+)\]", data)[1])
    assert len(pages) == 2
    for page_id, rgb in zip(pages, (b"\xff\0\0", b"\0\0\xff"), strict=True):
        page = objects[page_id]
        assert b"/MediaBox [0 0 612 792]" in page
        key, ref = re.search(rb"/XObject\s*<<\s*/(X\d+) (\d+) 0 R", page).groups()
        content = stream(objects[re.search(rb"/Contents (\d+) 0 R",page)[1]])
        assert b"1 0 0 -1 0 792 cm" in content and b"540 0 0 -720 36 756 cm" in content
        assert b"/" + key + b" Do" in content
        assert stream(objects[ref]) == rgb * (540*720)
    return "Letter 612x792 pt; two full red then blue panels 540x720 pt; 36 pt on all sides"


if __name__ == "__main__":
    action, folder = sys.argv[1:]
    directory = Path(folder)
    result = {"pin":verify_pins, "letter":verify_letter}[action](directory)
    (directory/f"decoded-{action}.txt").write_text(result+"\nPASS\n",encoding="utf8")
    print(result)

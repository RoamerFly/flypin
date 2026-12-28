"""Round-trip scroll frames through the real editor and independently render every PDF page."""
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw
import pypdfium2 as pdfium
import subprocess
import sys
import tempfile


def generate(root):
    width, height, length = 224, 266, 3337
    master = Image.new("RGB", (width, length), "#f7fafb")
    pen = ImageDraw.Draw(master)
    for y in range(length):
        pen.line((0, y, width, y), fill=((y*17)%251, (y*37)%223, (y*73)%241))
    for y in range(60, length - 40, 83):
        pen.text((48, y), f"Line {y}", fill="white")
    header = (0, 0, width, 22)
    footer = (0, length-18, width, length)
    pen.rectangle((0, 0, width, 21), fill="#175947")
    pen.rectangle((0, length-18, width, length), fill="#192f48")
    steps = [*range(0, length-height, 108), length-height]
    for axis in ("vertical", "horizontal"):
        folder = root / axis
        folder.mkdir()
        def save(image, name):
            if axis == "horizontal":
                image = image.transpose(Image.Transpose.TRANSPOSE)
            image.save(folder / name)
        save(master, "reference.png")
        positions = steps + steps[-2::-1]
        (folder / "positions.txt").write_text(f"{width} {height}\n" + "\n".join(map(str, positions)))
        for i, pos in enumerate(positions):
            image = master.crop((0, pos, width, pos + height))
            image.paste(master.crop(header), (0, 0))
            image.paste(master.crop(footer), (0, height-18))
            save(image, f"{i}.png")


def compare(image, target):
    assert image.size == target.size, (image.size, target.size)
    diff = ImageChops.difference(image.convert("RGB"), target.convert("RGB")).getbbox()
    assert diff is None, diff


def run(exe, root, output):
    try:
        subprocess.run([*exe, "--scroll-smoke", root, output], timeout=65, check=True)
    finally:
        if (output / "failure.txt").exists():
            print((output / "failure.txt").read_text(encoding="utf8"))
    for axis in ("vertical", "horizontal"):
        reference = Image.open(root / axis / "reference.png").convert("RGB")
        for mode in ("forward", "reverse", "trim"):
            target = Image.open(root / axis / "0.png") if mode == "trim" else reference
            compare(Image.open(output / f"{axis}-{mode}.png"), target)
        for mode in ("forward", "rotated"):
            target = reference if mode == "forward" else reference.transpose(Image.Transpose.ROTATE_270)
            horizontal = (axis == "horizontal") != (mode == "rotated")
            length = target.width if horizontal else target.height
            with pdfium.PdfDocument(output / f"{axis}-{mode}.pdf") as pdf:
                assert len(pdf) == (length+1599)//1600
                for index in range(len(pdf)):
                    start, end = 1600*index, min(length, 1600*(index+1))
                    rect = (start, 0, end, target.height) if horizontal else (0, start, target.width, end)
                    page = pdf[index]
                    raster = page.render(scale=1, no_smoothimage=True)
                    compare(raster.to_pil(), target.crop(rect))
                    raster.close()
                    page.close()
            print("PASS", axis, mode, target.size, "scroll + PDF pixels")


if __name__ == "__main__":
    exe = ["dotnet", sys.argv[1]] if sys.argv[1].endswith(".dll") else [sys.argv[1]]
    with tempfile.TemporaryDirectory(prefix="FlyPin Scroll ") as tmp:
        root = Path(tmp)
        if len(sys.argv) > 2:
            root = Path(sys.argv[2]).resolve()
        else:
            generate(root)
        run(exe, root, Path(tmp)/"output")

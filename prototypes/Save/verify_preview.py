"""Stress preview replacement, pin consistency and cancellation in an isolated editor."""

import os
import random
import sys
import tempfile
from pathlib import Path

from PIL import Image
from verify_place_undo import launch


def check(exe):
    with tempfile.TemporaryDirectory(prefix="FlyPin 预览 ") as temp:
        root = Path(temp)
        source, output = root / "样本.png", root / "输出"
        image = Image.frombytes(
            "RGB", (2048, 1152), random.Random(17).randbytes(2048 * 1152 * 3)
        )
        image.save(source, compress_level=1)
        code = launch([exe, "--preview-smoke", source, output])
        if code:
            error = output / "failure.txt"
            raise RuntimeError(
                error.read_text(encoding="utf8") if error.exists() else f"Exit {code}"
            )
        expected = image.transpose(Image.Transpose.ROTATE_270).transpose(Image.Transpose.FLIP_LEFT_RIGHT)
        for name, pixels in (("原始尺寸",image),("恢复视图",expected)):
            with Image.open(output / (name+".png")) as saved:
                assert saved.size == pixels.size and saved.convert("RGB").tobytes() == pixels.tobytes()
        (pin,) = (output / "env/data/pin-prototype").glob("*.png")
        for file in (output / "旋转.png", pin):
            with Image.open(file) as result:
                if (
                    result.size != expected.size
                    or result.convert("RGB").tobytes() != expected.tobytes()
                ):
                    raise ValueError(f"Stale or incorrect pixels in {file.name}")
        for ext in ("bmp", "tif", "jpg", "gif"):
            with Image.open(output / ("旋转." + ext)) as saved:
                saved.load()
                if saved.size != expected.size:
                    raise ValueError(f"Wrong size for {ext}")
                if (
                    ext in ("bmp", "tif")
                    and saved.convert("RGB").tobytes() != expected.tobytes()
                ):
                    raise ValueError(f"Wrong colors for {ext}")
        if not (output / "旋转.pdf").read_bytes().startswith(b"%PDF-"):
            raise ValueError("Missing large PDF")
        with Image.open(output / "替换.png") as result:
            if result.size != (103, 71) or result.convert("RGB").getcolors() != [
                (103 * 71, (60, 179, 113))
            ]:
                raise ValueError("Late pixels replaced the new image")
        print(
            "PASS 8 rapid switches, original, mirrored export and pinned pixels, stale work, close",
            (output / "metrics.txt").read_text(),
        )


def stress(exe):
    with tempfile.TemporaryDirectory(prefix="FlyPin 双窗口 ") as temp:
        root = Path(temp)
        output = root / "输出"
        output.mkdir()
        source = root / "小图.png"
        Image.new("RGB", (16, 16)).save(source)
        sizes = [(6400, 5000), (4000, 3000)]
        for i, size in enumerate(sizes):
            with Image.new("RGB", size, (21, 37, 177)) as sample:
                sample.putpixel((size[0]-1, size[1]-1), (255, 39, i))
                sample.save(output / f"{i}.png", compress_level=1)
        # Smoke mode creates its own empty directory, so keep inputs alongside it.
        target = output / "结果"
        code = launch([exe, "--memory-smoke", source, target])
        if (target / "metrics.txt").exists():
            metrics = (target / "metrics.txt").read_text()
            print(metrics)
            limit = os.getenv("DOTNET_GCHeapHardLimit")
            if limit and f"heap_limit={int(limit, 16)}" not in metrics.splitlines():
                raise RuntimeError("Requested managed heap limit was not observed")
        if code:
            error = target / "failure.txt"
            raise RuntimeError(error.read_text(encoding="utf8") if error.exists() else f"Exit {code}")
        for i, size in enumerate(sizes):
            with (target / f"out{i}.tif").open("rb") as stream, Image.open(stream) as result:
                if (
                    result.size != size
                    or result.getpixel((0, 0)) != (21, 37, 177, 255)
                    or result.getpixel((size[0] - 1, size[1] - 1)) != (255, 39, i, 255)
                ):
                    raise ValueError(f"Wrong TIFF dimensions or corner colors in window {i}")
        with Image.open(target / "latest.png") as latest:
            if latest.size != sizes[1] or latest.getpixel((3999, 2999))[:3] != (255, 39, 1):
                raise ValueError("Incorrect image after rapid changes")
        print("PASS dual TIFF, buffer release, 48 skipped opens, latest PNG and close")


if __name__ == "__main__":
    (stress if "--stress" in sys.argv else check)(Path(sys.argv[1]).resolve(strict=True))

"""Independently decode the six editor exports and verify rotation and alpha."""

import random
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageChops, ImageStat
from verify_place_undo import launch


def check(exe, picture, exact):
    with tempfile.TemporaryDirectory(prefix="FlyPin 格式 ") as folder:
        source = Path(folder) / "样本.png"
        output = Path(folder) / "输出"
        picture.save(source)
        code = launch([exe, "--formats-smoke", source, output])
        if code:
            error = output / "failure.txt"
            raise RuntimeError(
                error.read_text(encoding="utf8") if error.exists() else f"Exit {code}"
            )
        expected = picture.transpose(Image.Transpose.ROTATE_270)
        white = Image.new("RGB", expected.size, "white")
        white.paste(expected, mask=expected.getchannel("A"))
        for ext, kind in (
            ("png", "PNG"),
            ("bmp", "BMP"),
            ("tif", "TIFF"),
            ("gif", "GIF"),
            ("jpg", "JPEG"),
        ):
            with Image.open(output / ("旋转." + ext)) as decoded:
                decoded.load()
                suffix = {"tif":"tiff","jpg":"jpeg"}.get(ext,ext)
                with Image.open(output / ("quick." + suffix)) as quick:
                    quick.load()
                    assert quick.format == kind and quick.size == expected.size
                    if ext != "jpg":
                        assert quick.convert("RGBA").tobytes() == decoded.convert("RGBA").tobytes()
                if decoded.format != kind or decoded.size != expected.size:
                    raise ValueError(f"Wrong {kind} header or orientation")
                if (
                    ext in ("png", "tif")
                    and decoded.convert("RGBA").tobytes() != expected.tobytes()
                ):
                    raise ValueError(f"Incorrect transparency in {kind}")
                if ext == "bmp" and decoded.convert("RGB").tobytes() != white.tobytes():
                    raise ValueError("Incorrect BMP color, orientation or padding")
                if ext == "gif":
                    rgba = decoded.convert("RGBA")
                    alpha = expected.getchannel("A").point(
                        lambda a: 0 if a < 128 else 255
                    )
                    if alpha.tobytes() != rgba.getchannel("A").tobytes():
                        raise ValueError("Incorrect GIF mask")
                    diff = ImageChops.difference(white, rgba.convert("RGB"))
                    if alpha.getbbox():
                        error = max(ImageStat.Stat(diff, mask=alpha).mean)
                        if error > (0 if exact else 16):
                            raise ValueError(f"GIF color error {error}")
        with (
            Image.open(output / "质量1.jpg") as low,
            Image.open(output / "质量100.jpg") as high,
        ):
            if sum(low.quantization[0]) <= sum(high.quantization[0]):
                raise ValueError("JPEG quality did not update encoder")
        if not (output / "旋转.pdf").read_bytes().startswith(b"%PDF-"):
            raise ValueError("Missing PDF")
        print(
            "PASS six editor and five quick formats, dimensions, quality, palette, alpha and history",
            expected.size,
        )


if __name__ == "__main__":
    app = Path(sys.argv[1]).resolve(strict=True)
    rng = random.Random(42)
    check(app, Image.new("RGBA", (1, 1)), True)
    colors = [(i, 255 - i, (i * 31) % 256, 255) for i in range(255)] + [(0, 0, 0, 0)]
    sparse = Image.new("RGBA", (311, 199))
    sparse.putdata(rng.choices(colors, k=311 * 199))
    check(app, sparse, True)
    rich = Image.frombytes("RGB", (263, 197), rng.randbytes(263 * 197 * 3)).convert(
        "RGBA"
    )
    rich.paste((0, 0, 0, 0), (0, 0, 10, 21))
    rich.paste((255, 0, 0, 128), (11, 0, 21, 21))
    check(app, rich, False)

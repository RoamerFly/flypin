"""Check percent sizing and crop pixels. Use --x11 only in a private Xvfb session."""

import os
import random
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path

from PIL import Image
from verify_place_undo import launch


def native(command, output):
    if os.environ.get("FLYPIN_PRIVATE_XVFB") != "1" or os.getenv("WAYLAND_DISPLAY"):
        raise RuntimeError("Requires private Xvfb")
    with sp.Popen(command, env=dict(os.environ, FLYPIN_TEST_NATIVE_EDIT="1")) as app:
        try:
            points = output / "points"
            for _ in range(200):
                if points.exists() or app.poll() is not None:
                    break
                time.sleep(0.05)
            units, width, crop, save, bounds, flip_x, flip_y, original_view, edited_view = [
                tuple(map(int, line.split()))
                for line in points.read_text().splitlines()
            ]

            def send(*args):
                sp.run(["xdotool", *map(str, args)], check=True, timeout=5)
                time.sleep(0.25)

            def click(point):
                send("mousemove", *point, "click", "1")

            editor = sp.check_output(
                ["xdotool", "search", "--pid", str(app.pid), "--name", "保存图片"],
                timeout=4,
            ).splitlines()[0]
            send("windowfocus", int(editor))
            click(units)
            send("key", "End", "Return")
            click(width)
            send("key", "ctrl+a", "5", "0", "Tab")
            click(flip_x)
            click(flip_y)
            click(original_view)
            click(edited_view)
            click(crop)
            send("key", "Escape")
            click(crop)
            x, y, right, bottom = bounds
            mx, my = (x + right) / 2, (y + bottom) / 2
            scale = min((right - x) / 320, (bottom - y) / 160)

            def pos(dx, dy):
                return round(mx + dx * scale), round(my + dy * scale)

            send("mousemove", *pos(80, 40), "mousedown", "1")
            send("mousemove", *pos(-80, -40), "mouseup", "1")
            click(save)
            return app.wait(timeout=12)
        finally:
            if app.poll() is None:
                app.kill()


def explain_mac_pixels(name, actual, expected):
    """Locate the first changed byte without relaxing the equality check."""
    if sys.platform != "darwin":
        return
    if actual.size != expected.size:
        raise AssertionError(f"{name}: image {actual.size} differs from expected {expected.size}")
    actual = actual.convert("RGBA")
    expected = expected.convert("RGBA")
    if actual.tobytes() == expected.tobytes():
        return
    from PIL import ImageChops
    box = ImageChops.difference(actual, expected).getbbox(alpha_only=False)
    y = box[1]
    x = next(i for i in range(box[0], box[2]) if actual.getpixel((i, y)) != expected.getpixel((i, y)))
    swapped = Image.merge("RGBA", [expected.getchannel(c) for c in "BGRA"])
    raise AssertionError(f"{name} RGBA mismatch {(x, y)} actual={actual.getpixel((x, y))} "
                         f"expected={expected.getpixel((x, y))} bbox={box} "
                         f"exact_rb_swap={actual.tobytes() == swapped.tobytes()}")


def check(app, use_mouse):
    with tempfile.TemporaryDirectory(prefix="FlyPin 裁剪 ") as folder:
        source = Path(folder) / "原始.png"
        output = Path(folder) / "保存"
        image = Image.frombytes(
            "RGB", (320, 160), random.Random(2026).randbytes(320 * 160 * 3)
        )
        image = image.convert("RGBA")
        image.paste((0,0,0,0),(39,51,113,88))
        image.paste((255,0,0,128),(211,64,245,94))
        image.save(source)
        original = source.read_bytes()
        command = [app, "--editing-smoke", source, output]
        status = native(command, output) if use_mouse else launch(command)
        if status:
            error = output / "failure.txt"
            raise RuntimeError(
                error.read_text(encoding="utf8") if error.exists() else f"Exit {status}"
            )

        def compare(name, expected, suffix=".png"):
            with Image.open(output / (name + suffix)) as saved:
                if (
                    saved.size != expected.size
                    or saved.convert("RGBA").tobytes() != expected.tobytes()
                ):
                    explain_mac_pixels(name, saved, expected)
                    raise ValueError(
                        f"Pixel mismatch in {name} {saved.size} expected {expected.size}"
                    )

        if use_mouse:
            compare("native", image.rotate(180).crop((80, 40, 240, 120)))
            print("PASS native X11 percentage, Escape, reverse drag, save")
        else:
            compare("reset", image)
            compare("pin-original",image)
            import io
            import json
            from zipfile import ZipFile
            with ZipFile(output/"pin-layers.flypin") as z:
                assert set(z.namelist()) == {"review.xml","baseline.png","pin.json","original.png"}
                pin_source = Image.open(io.BytesIO(z.read("original.png"))).convert("RGBA")
                explain_mac_pixels("pin-layers original", pin_source, image)
                assert pin_source.tobytes() == image.tobytes()
                display = Image.open(io.BytesIO(z.read("baseline.png"))).convert("RGBA")
                assert display.size == (144,288)
                assert display.getpixel((18,38)) == (0,51,102,255)
                assert display.getpixel((100,220)) == image.getpixel((230,106))
                assert len(json.loads(z.read("pin.json"))["Marks"]) == 2
            with Image.open(output/"pin-view.png") as view:
                assert view.size == (72,144) and view.convert("RGB").getpixel((9,19)) == (0,51,102)
            print("PASS cancel, source and zoomed pin, editable cover move, undo, reopen and corrupt rejection")
            compare("vertical", image.transpose(Image.Transpose.FLIP_TOP_BOTTOM),".tif")
            for turn in range(4):
                mirror = Image.Transpose.FLIP_LEFT_RIGHT
                view = image.rotate(-90*turn,expand=True).transpose(mirror).crop((13,21,131,125))
                view = view.transpose(Image.Transpose.ROTATE_270).transpose(mirror).crop((5,3,83,87))
                compare(f"view-{turn}",view)
                compare(f"chat-{turn}",view)
                compare(f"original-{turn}",image)
                with Image.open(output / f"half-{turn}.png") as half:
                    assert half.size == (39,42)
                    compare(f"quick-{turn}",half.convert("RGBA"))
                compare(
                    f"crop-{turn}",
                    image.rotate(-90 * turn, expand=True).crop((18, 24, 97, 107)),
                )
            print(
                "PASS flips, rotation, nested crops, original toggle, chat, TIFF alpha, 50% quick and reset"
            )
        if source.read_bytes() != original:
            raise ValueError("Source changed")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True), "--x11" in sys.argv)

"""Exercise save conflict actions. Native mode requires a disposable Xvfb display."""

import io
import os
import subprocess as sp
import sys
import tempfile
import time
from pathlib import Path

from PIL import Image, ImageChops, ImageGrab
from verify_place_undo import launch


def native(args):
    if os.getenv("FLYPIN_PRIVATE_XVFB") != "1" or os.getenv("WAYLAND_DISPLAY"):
        raise RuntimeError("Requires isolated Xvfb")
    with sp.Popen(args, env=dict(os.environ, FLYPIN_TEST_CONFLICT_KEYS="1")) as app:

        def focus(title):
            for _ in range(100):
                tree = sp.check_output(
                    ["xwininfo", "-root", "-tree"], timeout=3
                ).decode()
                matches = [line for line in tree.splitlines() if title in line]
                if matches:
                    window = int(matches[0].split()[0], 16)
                    if b"IsViewable" not in sp.check_output(
                        ["xwininfo", "-id", str(window)], timeout=3
                    ):
                        time.sleep(0.08)
                        continue
                    sp.run(
                        ["xdotool", "windowfocus", str(window)], check=True, timeout=3
                    )
                    time.sleep(0.4)
                    return
                if app.poll() is not None:
                    break
                time.sleep(0.08)
            raise RuntimeError(f"Missing dialog {title} {tree[:900]}")

        def key(value):
            sp.run(["xdotool", "key", value], check=True, timeout=4)

        try:
            focus("保存图片 · 同名文件")
            before = ImageGrab.grab(xdisplay=os.environ["DISPLAY"]).convert("RGB")
            key("F1")
            focus("选择截图区域")
            key("Return")
            focus("已复制截图")
            data = sp.check_output(
                ["xclip", "-selection", "clipboard", "-t", "image/png", "-o"], timeout=8
            )
            with Image.open(io.BytesIO(data)) as png:
                if (
                    png.size != before.size
                    or ImageChops.difference(before, png.convert("RGB")).getbbox()
                ):
                    raise ValueError(
                        "Copied screenshot differs from visible confirmation"
                    )
            key("Escape")
            return app.wait(timeout=10)
        finally:
            if app.poll() is None:
                app.kill()


def check(exe, keyboard):
    with tempfile.TemporaryDirectory(prefix="FlyPin 冲突 ") as temp:
        root = Path(temp)
        sample, output = root / "原图.png", root / "保存"
        image = Image.new("RGB", (97, 61), "#2e68a0")
        image.save(sample)
        args = [exe, "--conflict-smoke", sample, output]
        status = native(args) if keyboard else launch(args)
        if status:
            failure = output / "failure.txt"
            raise RuntimeError(
                failure.read_text(encoding="utf8")
                if failure.exists()
                else f"Exit {status}"
            )
        if keyboard:
            if (output / "副本 测试.png").read_bytes() != b"original":
                raise ValueError("Escape modified original")
            print("PASS native F1, full dialog clipboard pixels and Escape")
            return
        if (output / "副本 测试 (2).png").read_bytes() != b"modified" or len(
            list(output.glob("*.png"))
        ) != 3:
            raise ValueError("Unexpected copy names or overwrite")
        for path in (output / "副本 测试.png", output / "副本 测试 (3).png"):
            with Image.open(path) as saved:
                if (
                    saved.size != image.size
                    or saved.convert("RGB").tobytes() != image.tobytes()
                ):
                    raise ValueError("Invalid image after overwrite or copy")
        print(
            "PASS quick error cancel, retry and editor state, conflict cancel, close, modified, read-only, locked, removed, keep both and replace"
        )


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True), "--x11" in sys.argv)

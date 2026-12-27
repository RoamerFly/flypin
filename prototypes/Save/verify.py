"""Launch the real desktop process against a generated four-quadrant PNG."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from PIL import Image


def run(dll, root):
    launch = ["dotnet", dll] if dll.suffix.lower() == ".dll" else [dll]
    source = root / "合成 样图.png"
    image = Image.new("RGBA", (640, 320))
    image.paste((240, 10, 20, 255), (0, 0, 320, 160))
    image.paste((25, 50, 225, 255), (320, 0, 640, 160))
    image.paste((32, 128, 255, 128), (0, 160, 320, 320))
    image.save(source)
    original = source.read_bytes()
    if "--external" in sys.argv:
        shared = root / "独立窗口"
        pref = shared / "env" / "data" / "global-f1"
        probe = shared / "enable"
        check = [*launch, "--external-smoke", source]
        try:
            subprocess.run([*check, probe], timeout=45, check=True)
            assert pref.read_bytes() == b"1"
            probe = shared / "foreground"
            subprocess.run([*check, probe], timeout=120, check=True)
            assert pref.read_bytes() == b"0"
        finally:
            if (probe / "external.txt").exists():
                print((probe / "external.txt").read_text(encoding="utf8"))
            if (probe / "failure.txt").exists():
                print((probe / "failure.txt").read_text(encoding="utf8"))
        subprocess.run([*check, shared / "disabled"], timeout=45, check=True)
        assert pref.read_bytes() == b"0"
        print("PASS native global F1 on/off across three process launches")
        with Image.open(probe / "foreground.png") as screen:
            assert screen.format == "PNG" and screen.width >= 640 and screen.height >= 360
            log = (probe / "external.txt").read_text(encoding="utf8")
            points = next(line.split()[3:] for line in log.splitlines() if line.startswith("Exposed target grid "))
            assert len(set(points)) >= 9
            for point in points:
                x,y = map(int,point)
                pixel = screen.getpixel((screen.width*x//10, screen.height*y//10))
                assert all(abs(a-b)<=24 for a,b in zip(pixel, (215,35,170))), pixel
            print("PASS saved native foreground pixels", screen.size)
        return
    result = root / "测试 结果"
    try:
        command = [*launch, "--smoke", source, result]
        if os.getenv("FLYPIN_TEST_QUESTIONS")=="1":
            from queue_fixture import run_queue
            run_queue(command)
        else:
            subprocess.run(command, timeout=58, check=True)
    finally:
        if (result / "failure.txt").exists():
            print((result / "failure.txt").read_text(encoding="utf8"))
    if os.getenv("FLYPIN_TEST_QUESTIONS")=="1":
        result_text = (result/"questions.txt").read_text(encoding="utf8")
        assert result_text.startswith("PASS two attachments")
        print(result_text)
        if os.getenv("FLYPIN_TEST_CONTEXT_MENU")=="1":
            print((result/"native-menu.txt").read_text(encoding="utf8"))
        moved = result/"移动后"/"env"/"data"
        assert not (result/"移动前").exists()
        for path in (moved/"导出 图片"/"迁移前.jpg", moved/"收藏"/"迁移后.jpg"):
            with Image.open(path) as saved:
                saved.load()
                assert saved.size == image.size and saved.format == "JPEG"
        assert len(list(moved.glob("image-save.xml.*.bak"))) == 1
        with Image.open(moved/"导出 图片"/"目录恢复后.jpg") as saved:
            saved.load()
            assert saved.size == image.size and saved.format == "JPEG"
        print("PASS unavailable last folder, disconnect while editing and retry after return")
        print("PASS relink missing folder, conflict, backup, deduplication and reopen")
        print("PASS relocated legacy profile, recent deduplication, favorites, JPEG before and after")
    if "--portal-recovery" in sys.argv:
        restored = root / "恢复"
        try:
            subprocess.run([*launch, "--portal-timeout-smoke", source, restored], timeout=30, check=True)
        finally:
            if (restored / "failure.txt").exists():
                print((restored / "failure.txt").read_text(encoding="utf8"))
        with Image.open(restored / "导出 目录" / "测试图片.png") as recovered:
            assert recovered.size == (320, 160)
            assert recovered.getpixel((240, 120)) == (240, 10, 20, 255)
        print("PASS saved original edit after native portal cancellation")
    if "--capture" in sys.argv:
        capture = root / "截图"
        try:
            subprocess.run([*launch, "--capture-smoke", source, capture], timeout=35, check=True)
        finally:
            if (capture / "failure.txt").exists():
                print((capture / "failure.txt").read_text(encoding="utf8"))
        for extension in ("png", "jpg"):
            with Image.open(capture / "导出 目录" / ("测试图片." + extension)) as saved:
                w, h = saved.size
                assert abs(2*w-h) <= 2 and w >= 30, saved.size
                expected = [(0,0,255), (255,0,0), (255,255,0), (0,255,0)]
                for i, rgb in enumerate(expected):
                    pixel = saved.convert("RGBA").getpixel((w*(1+2*(i%2))//4,h*(1+2*(i//2))//4))
                    assert pixel[3] == 255 and sum(abs(a-b) for a,b in zip(pixel,rgb)) < 115, pixel
        print("PASS desktop capture cancel reverse-crop rotate", (capture / "result.txt").read_text(encoding="utf8"))
    assert source.read_bytes() == original
    folder = result / "导出 目录"
    assert len(list(folder.iterdir())) == 2
    with Image.open(folder / "测试图片.png") as png:
        assert png.size == (160, 320) and png.format == "PNG"
        assert png.getpixel((120, 80)) == (240, 10, 20, 255)
        assert png.getpixel((120, 240)) == (25, 50, 225, 255)
        assert png.getpixel((40, 80))[3] == 128
        assert png.getpixel((40, 240))[3] == 0
    with Image.open(folder / "测试图片.jpg") as jpeg:
        assert jpeg.size == (160, 320) and jpeg.format == "JPEG"
        assert min(jpeg.getpixel((40, 240))) >= 250
    with Image.open(result / "window.png") as screen:
        assert screen.width >= 830 and screen.height >= 600
        assert len(screen.convert("RGB").getcolors(100000) or []) > 20
    print((result / "result.txt").read_text(encoding="utf8"))


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="FlyPin ") as directory:
        run(Path(sys.argv[1]).resolve(), Path(directory))

"""Generate synthetic inputs in a new test directory. Requires Pillow and a CJK font."""
import argparse
import hashlib
from pathlib import Path
from zipfile import ZipFile, ZipInfo

from PIL import Image, ImageDraw, ImageFont


def generate(out, font):
    face = ImageFont.truetype(font, 36)
    data = out / "legacy" / "env" / "data"
    (data / "history").mkdir(parents=True)
    text = "截图测试 FlyPin 2048"
    (out / "clipboard.txt").write_bytes((text + "\n第二行\t42").encode())
    page = Image.new("RGB", (640, 320), "white")
    draw = ImageDraw.Draw(page)
    draw.text((32, 30), text, font=face, fill="black")
    for i in range(8):
        for j in range(2):
            draw.rectangle((80*i, 120+100*j, 80*i+79, 219+100*j),
                           fill=(25*i, 155-100*j, 250-15*i))
    page.save(out / "baseline.png")
    draw.rectangle((320, 160, 351, 191), fill="#ff0033")
    page.save(out / "retake.png")
    overlay = Image.new("RGBA", (64, 32))
    ImageDraw.Draw(overlay).rectangle((16, 8, 47, 23), fill=(32, 128, 255, 128))
    overlay.save(out / "alpha.png")
    (data / "settings.xml").write_bytes(
        "<Preferences><Delay>5</Delay><PinOpacity>80</PinOpacity>"
        "<QuickFolder>env/data/输出 测试</QuickFolder></Preferences>".encode())
    (data / "capture-regions.txt").write_bytes(b"-640,0,640,320\n0,0,320,160\n")
    with ZipFile(data / "history" / "2026-01-01_00-00-00-000_00000001.flypin", "w") as archive:
        archive.writestr(ZipInfo("review.xml"), (
            "<ReviewInfo><Anchor><Area><X>0</X><Y>0</Y><Width>640</Width>"
            "<Height>320</Height></Area></Anchor><Note>截图测试 2048</Note>"
            "<Captured>2026-01-01T00:00:00Z</Captured></ReviewInfo>").encode())
        for image in ("baseline.png", "retake.png"):
            archive.writestr(ZipInfo(image), (out / image).read_bytes())
    sums = [hashlib.sha256(p.read_bytes()).hexdigest() + "  " + p.relative_to(out).as_posix()
            for p in sorted(out.rglob("*")) if p.is_file()]
    (out / "SHA256SUMS.txt").write_bytes(("\n".join(sums) + "\n").encode())


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("destination", type=Path)
    parser.add_argument("--font", default="C:/Windows/Fonts/msyh.ttc")
    args = parser.parse_args()
    args.destination.mkdir(parents=True, exist_ok=False)
    generate(args.destination, args.font)

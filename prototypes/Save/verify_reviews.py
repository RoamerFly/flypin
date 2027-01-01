"""Round-trip a legacy FlyPin document and verify rendered redactions independently."""
import argparse
import hashlib
import io
from pathlib import Path
import subprocess as sp
import sys
import tempfile
from zipfile import ZipFile, ZipInfo

from PIL import Image, ImageChops

FIXTURE = Path(__file__).resolve().parents[2]/"tests/fixtures/history-019.flypin"


def hashes(source):
    return {p.name: hashlib.sha256(p.read_bytes()).digest() for p in source.iterdir()}


def exercise(app, output, repeat_fixture, sample):
    with tempfile.TemporaryDirectory(prefix="flypin-历史 ") as tmp:
        source = Path(tmp)
        (source/"old.flypin").write_bytes(FIXTURE.read_bytes())
        with ZipFile(FIXTURE) as archive:
            baseline = archive.read("baseline.png")
            xml = archive.read("review.xml").decode()
        original = Image.open(io.BytesIO(baseline)).convert("RGBA")
        after = io.BytesIO()
        Image.new("RGB", original.size, "#cfde45").save(after, "PNG")
        marks = "".join(f"<Mark><Kind>{kind}</Kind><A><X>{x}</X><Y>30</Y></A>"
                        f"<B><X>{x+100}</X><Y>95</Y></B></Mark>"
                        for kind,x in (("cover",10),("highlight",120)))
        for kind,style,x in (("ignore",0,260), ("arrow",1,375), ("arrow",2,505)):
            marks += (f"<Mark><Kind>{kind}</Kind><A><X>{x}</X><Y>30</Y></A>"
                      f"<B><X>{x+98}</X><Y>95</Y></B><ArrowStyle>{style}</ArrowStyle></Mark>")
        with ZipFile(source/"z.FLYPIN","w") as z:
            review = xml.replace("<Note />","<Note>实验 2048</Note>").replace("</Marks>",marks+"</Marks>")
            for name, content in [("review.xml",review), ("baseline.png",baseline), ("retake.png",after.getvalue())]:
                entry = ZipInfo(name)
                entry.create_system = 3
                z.writestr(entry,content)
        if repeat_fixture:
            (source/"z.FLYPIN").write_bytes(repeat_fixture.read_bytes())
        with ZipFile(source/"unsupported.flypin","w") as z:
            z.writestr("review.xml",xml.replace(">box<",">unknown<"))
            z.writestr("baseline.png",baseline)
        with ZipFile(source/"invalid.flypin","w") as z:
            z.writestr("review.xml",'<!DOCTYPE x [<!ENTITY note "abc">]><ReviewInfo/>')
            z.writestr("baseline.png",baseline)
        (source/"bad.flypin").write_bytes(b"broken")
        if sample:
            (source/"pair.bin").write_bytes(sample.read_bytes())
        else:
            with ZipFile(source/"pair.bin","w") as z:
                z.writestr("review.xml","<ReviewInfo><Note>截图测试 2048</Note></ReviewInfo>")
                for name, changed in (("baseline.png",False),("retake.png",True)):
                    page = Image.new("RGB",(640,320),"white")
                    if changed:
                        page.paste("#ff0033",(320,160,352,192))
                    buf = io.BytesIO()
                    page.save(buf,"PNG")
                    z.writestr(name,buf.getvalue())
        for name, changed in (("quiet",False),("noisy",True)):
            page = Image.new("RGB",(43,21),"black")
            if changed:
                page.paste((19,0,0),(0,0,20,20))
                page.paste((0,20,0),(20,0,22,1))
                page.paste((0,0,20),(40,20,43,21))
            page.save(source/(name+".png"))
        for name, value in (("gray0", 0), ("gray1", 200)):
            Image.new("L",(20,20),value).save(source/(name+".png"))
        before = hashes(source)
        result = sp.run([app, "--review-smoke", source, output], timeout=65)
        assert before == hashes(source)
        if result.returncode:
            log = output/"failure.txt"
            raise RuntimeError(log.read_text() if log.exists() else result.returncode)
        assert (output/"reviews.txt").read_text().startswith("PASS")
        assert (output/"env/data/capture-regions-v2.txt").read_bytes() == b""
        assert (output/"env/data/region-limit.txt").read_text() == "3"
        assert (output/"env/data/history-limit.txt").read_text() == "0"
        assert (output/"ranges/capture-regions-v2.txt").read_bytes() == b""
        print("PASS region limits, migration, confirmation, concurrent scopes, DPI and monitor gaps")
        home = output/"profile/history"
        managed, = home.glob("*--自动截图.flypin")
        with ZipFile(managed) as z:
            with Image.open(io.BytesIO(z.read("baseline.png"))) as im:
                assert im.convert("RGB").getcolors() == [(3600,(255,165,0))]
        assert list(hashes(home).values()).count(before["z.FLYPIN"]) == 2
        assert (output/"profile/history-limit.txt").read_text() == "1"
        print("PASS legacy settings, malformed profiles, zero, concurrent limits, protected originals and newest color")
        records = list((output/"recapture").iterdir())
        assert len(records) == 2
        with ZipFile(source/"z.FLYPIN") as fixture:
            original_png = fixture.read("baseline.png")
        images = set()
        for path in records:
            with ZipFile(path) as saved:
                assert saved.testzip() is None
                paired = "retake.png" in saved.namelist()
                if paired:
                    assert saved.read("baseline.png") == original_png
                name = "retake.png" if paired else "baseline.png"
                with Image.open(io.BytesIO(saved.read(name))) as capture:
                    images.add(capture.size)
                    assert capture.convert("RGB").getcolors() == [(capture.width*capture.height,(29,106,141))]
        assert images == {(320,140),(640,280)}
        print("PASS new baseline, negative origin, exact-size rebind, preserved archive pixels and cancellation")
        copies = hashes(output/"env/data/history")
        assert len(copies) == 2 and set(copies.values()) == {before["z.FLYPIN"],before["old.flypin"]}
        print("PASS exact copies, concurrent and repeated import, cancelled and invalid imports")
        print("Source SHA256", before["old.flypin"].hex(), "Retake SHA256", before["z.FLYPIN"].hex())
        def load(name):
            with Image.open(output/(name+".png")) as image:
                return image.convert("RGBA")
        def different(a,b):
            return ImageChops.difference(a,b).convert("RGB").getbbox()
        assert load("source").tobytes() == original.tobytes()
        a, b = different(load("initial"), original), different(load("restored"), original)
        assert a and b and tuple(v + d for v,d in zip(a,(40,30,40,30))) == b, (a,b)
        for name in ("baseline","repeat"):
            region = load(name).crop((10,30,110,95))
            assert region.getcolors() == [(6500,(0,0,0,255))]
        dest = output/"exports"
        assert {p.name for p in dest.iterdir()} == {"z.png", "z (1).png", "old.png", "FlyPin.pdf", "FlyPin (1).pdf"}
        assert (dest/"z.png").read_text() == "occupied"
        assert load("exports/old").tobytes() == load("initial").tobytes()
        assert (dest/"FlyPin.pdf").read_text() == "occupied"
        sheet = load("exports/z (1)")
        with tempfile.TemporaryDirectory() as pages:
            if sys.platform == "darwin":
                # The Mac runner has PDFium for verify_scroll.py, but no Poppler.
                import pypdfium2 as pdfium
                with pdfium.PdfDocument(dest/"FlyPin (1).pdf") as document:
                    assert len(document) == 2
                    for index in range(len(document)):
                        page = document[index]
                        raster = page.render(scale=1, no_smoothimage=True)
                        try:
                            raster.to_pil().save(Path(pages)/f"test-{index}.png")
                        finally:
                            raster.close()
                            page.close()
            else:
                sp.run(["pdftoppm", "-r", "72", "-png", dest/"FlyPin (1).pdf", Path(pages)/"test"],
                       check=True, timeout=30)
            files = sorted(Path(pages).glob("*.png"))
            assert len(files) == 2
            for path, expected in zip(files, [sheet, load("initial")]):
                with Image.open(path) as page:
                    assert page.size == expected.size
                    if expected is sheet:
                        for x in (12,664):
                            assert page.convert("RGB").crop((x+12,64,x+108,125)).getcolors() == [(5856,(0,0,0))]
        print("PASS PDF page count, order, masks, collision, failed page and cancellation cleanup")
        assert sheet.width == 1316 and sheet.height > 342
        assert sheet.tobytes() == load("interactive").tobytes()
        assert sheet.crop((12,32,652,312)).tobytes() == load("baseline").tobytes()
        tint = sheet.crop((664,32,1304,312))
        assert tint.crop((10,30,110,95)).getcolors() == [(6500,(0,0,0,255))]
        assert tint.getpixel((300,60)) == load("repeat").getpixel((300,60))
        assert tint.getpixel((10,10)) != load("repeat").getpixel((10,10))
        with ZipFile(source/"pair.bin") as pair:
            raw = Image.open(io.BytesIO(pair.read("retake.png"))).convert("RGBA")
        marked = load("difference").crop((664,32,1304,352))
        assert different(marked, raw) == (320,160,360,200)
        assert load("gray-diff").getpixel((0,0)) == (255,140,0,255)
        assert load("ignored").crop((990,198,1010,218)).getcolors() == [(400,(255,0,51,255))]
        print("PASS tile thresholds, right/bottom edges, 32x32 difference, ignore, undo and interactive export")
        print("PASS confirmed batch move, reopen, conflict restore, protected PNG and comparison pixels")
        repeat = load("repeat")
        assert repeat.getpixel((0,0)) == (207,222,69,255)
        assert repeat.getpixel((155,65)) != repeat.getpixel((0,0))
        for x in (260,375,505):
            assert len(repeat.crop((x,30,x+98,95)).getcolors(65536)) > 1
        print("PASS immutable archives, baseline pixels, restored mark", a, b, "and both masks")


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Assertions required")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--repeat-fixture", type=Path,
                        help="Reuse the first run's two-image archive byte for byte across platforms")
    parser.add_argument("--pair",type=Path,help="Standard 640x320 .flypin from tests/platform/make_samples.py")
    options = parser.parse_args()
    exercise(options.app.resolve(strict=True), options.output.resolve(), options.repeat_fixture, options.pair)

"""Pass edited.flypin or hidden.flypin unchanged to the next desktop via --input."""
import argparse
import copy
import hashlib
import io
import json
import sys
import zipfile
from pathlib import Path

from PIL import Image, ImageDraw
from verify_place_undo import launch


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def fixture():
    image = Image.new("RGBA", (800, 480), "white")
    draw = ImageDraw.Draw(image)
    for x in range(30, 430, 7):
        draw.line((x, 160, x, 360), fill=(x % 256, 125, 200), width=3)
    draw.rectangle((690, 110, 730, 230), (255, 0, 0, 128))
    draw.rectangle((690, 300, 730, 420), (0, 0, 0, 0))
    return image


def read(path):
    with zipfile.ZipFile(path) as archive:
        def image(name):
            return Image.open(io.BytesIO(archive.read(name))).convert("RGBA")

        original = image("original.png")
        if sys.platform == "darwin":
            from verify_editing import explain_mac_pixels
            explain_mac_pixels(path.name + " original", original, fixture())
        assert original.size == (800, 480) and original.tobytes() == fixture().tobytes(), "Source pixels changed"
        view = image("baseline.png")
        assert view.size == (760, 450)
        state = json.loads(archive.read("pin.json"))
        if sys.platform == "darwin" and state["Hidden"]:
            explain_mac_pixels(path.name + " hidden", view, original.crop((20, 10, 780, 460)))
        assert (view.tobytes() == original.crop((20, 10, 780, 460)).tobytes()) == state["Hidden"]
        return state, view


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--input", type=Path)
    args = parser.parse_args()
    out = args.folder.resolve()
    out.mkdir(parents=True)
    src = args.input or out / "原图.png"
    if not args.input:
        fixture().save(src)
    out = out / "result"
    before = digest(src)
    status = launch([str(args.app.resolve()), "--pin-exchange-smoke", str(src.resolve()), str(out)])
    if status:
        failure = out / "failure.txt"
        raise RuntimeError(failure.read_text("utf-8") if failure.exists() else status)
    assert before == digest(src)
    received, view = read(out / "received.flypin")
    if args.input:
        assert read(src)[0] == received, "Layers changed during import"
    else:
        assert not received["Hidden"]
        assert received["Marks"][0]["Label"]["Text"] == "飞针校对"
    assert received["Zoom"] == 0.5
    marks = received["Marks"]
    assert [m["Tool"] for m in marks] == [11, 12, 12, 13, 8, 10, 5, 14, 2]
    assert marks[-1]["ArrowStyle"] == 2 and marks[5]["Factor"] == 3
    assert [m["Label"]["Text"] for m in marks[1:4]] == ["A", "B", "内部预览"]
    expected = copy.deepcopy(received)
    for mark in expected["Marks"]:
        for point in mark["Points"]:
            point["X"] += 4
            point["Y"] += 3
    text = expected["Marks"][0]["Label"]["Text"]
    assert text in ("飞针校对", "批注已改")
    expected["Marks"][0]["Label"]["Text"] = "批注已改" if text == "飞针校对" else "飞针校对"
    expected["Hidden"] = False
    edited, rendered = read(out / "edited.flypin")
    assert edited == expected and rendered.tobytes() != view.tobytes()
    rendered.save(out / "render.png")
    expected["Hidden"] = True
    assert read(out / "hidden.flypin")[0] == expected
    hashes = {p.name: digest(p) for p in out.glob("*.flypin")}
    hashes["input"] = before
    (out / "manifest.json").write_text(json.dumps(hashes, indent=2), encoding="utf-8")
    print("PASS", out.parent.name, "hidden", received["Hidden"], "layers", len(marks), before)


if __name__ == "__main__":
    main()

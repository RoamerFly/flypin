"""Read only images produced by FormatFilesCase under its isolated output directory."""
from pathlib import Path
import re
import sys
import zlib
from PIL import Image


def verify(directory):
    root = directory / "formats"
    if not (directory / "checks.txt").read_text(encoding="utf-8").endswith("PASS\n"):
        raise RuntimeError("Exports not complete")
    samples = {"alpha.png":"PNG", "rgba.tif":"TIFF", "still.gif":"GIF", "white.bmp":"BMP",
               "quality1.jpg":"JPEG", "quality90.jpg":"JPEG", "quality100.jpg":"JPEG"}
    if {f.name for f in root.iterdir()} != set(samples) | {"one.pdf","long.pdf"}:
        raise ValueError("Unexpected files")
    colors = {(100,100):(255,0,0), (800,100):(0,0,255), (100,1500):(0,255,0), (800,1500):(255,255,0)}
    logs = []
    quant = []
    for name, fmt in samples.items():
        with Image.open(root/name) as im:
            assert im.format == fmt and im.size == (900,1610) and getattr(im,"n_frames",1) == 1
            rgba = im.convert("RGBA")
            limit = 32 if name=="quality1.jpg" else 3 if fmt in ("JPEG","GIF") else 0
            for xy, rgb in colors.items():
                actual = rgba.getpixel(xy)
                assert actual[3] == 255 and max(abs(a-b) for a,b in zip(rgb,actual)) <= limit,(name,xy,actual)
            clear = rgba.getpixel((450,500))
            half = rgba.getpixel((400,750))
            if fmt in ("PNG","TIFF"):
                assert clear[3] == 0 and half == (255,0,0,128)
            else:
                assert clear[3] == 0 if fmt == "GIF" else min(clear)>=250
                assert max(abs(x-y) for x,y in zip(half,(255,127,127,255))) <= limit
            if fmt == "JPEG":
                quant.append(sum(im.quantization[0]))
            if fmt == "BMP":
                flat = rgba.convert("RGB").tobytes()
            logs.append(f"{name} {fmt} single frame 900x1610 corner order OK, empty={clear} half={half}")
    assert quant[0] > quant[1] > quant[2] > 0,quant
    logs.append(f"JPEG 1 / 90 / 100 luminance quantization totals {quant}")
    # This is scoped to the Skia RGB/Flate output in this fixture. Inspect the
    # embedded pixels, not an antialiased PDF viewer's one-pixel page edges.
    for name,heights in (("one.pdf",[1610]),("long.pdf",[1600,10])):
        data = (root/name).read_bytes()
        assert data.startswith(b"%PDF-") and data.rstrip().endswith(b"%%EOF")
        sizes = [int(h) for h in re.findall(rb"/MediaBox\s*\[0 0 900 (\d+)\]", data)]
        assert sizes == heights,(name,sizes)
        pages = []
        for match in re.finditer(rb"/Subtype /Image\s*/Width 900\s*/Height (\d+)\s*/ColorSpace /DeviceRGB\s*/BitsPerComponent 8\s*/Filter /FlateDecode\s*/Length (\d+)>>\s*stream\r?\n",data):
            n, length = map(int, match.groups())
            raw = zlib.decompress(data[match.end():match.end()+length])
            assert len(raw)==n*900*3 and n==heights[len(pages)]
            pages.append(raw)
        assert len(pages)==len(heights) and b"".join(pages)==flat
        merged = Image.frombytes("RGB",(900,1610),b"".join(pages))
        assert merged.getpixel((450,1599))==(255,0,255) and merged.getpixel((450,1600))==(0,255,255)
        logs.append(f"{name} 900x{heights}, embedded RGB equals BMP, rows 1599 and 1600 preserved")
    result="\n".join(logs)+"\nPASS\n"
    (directory/"decoded.txt").write_text(result,encoding="utf-8")
    return result


if __name__ == "__main__":
    print(verify(Path(sys.argv[1])))

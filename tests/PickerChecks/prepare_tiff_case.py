"""Prepare synthetic external TIFFs and two existing FlyPin fixtures for TiffCase.

python prepare_tiff_case.py TEMP_DIR PATH_TO_1_0_1_TIFF PATH_TO_CURRENT_TIFF
Set FLYPIN_TIFF_CASE to TEMP_DIR before launching the isolated DesktopCase.
"""
from pathlib import Path
import shutil
import struct
import sys
from PIL import Image

folder = Path(sys.argv[1])
folder.mkdir(parents=True, exist_ok=True)
valid, invalid = folder / "valid", folder / "invalid"
valid.mkdir()
invalid.mkdir()
if len(sys.argv) == 4:
    # Actual legacy and current desktop exports, provided locally.
    shutil.copyfile(sys.argv[2], valid / "legacy.tif")
    shutil.copyfile(sys.argv[3], valid / "current.tiff")
elif len(sys.argv) == 2:
    # Hosted runners get only generated data, never a workstation screenshot.
    # Mirror the 1.0.1 horizontal predictor and the exact 198-byte current IFD.
    Image.new("RGB", (185, 106), "#128a7e").save(valid / "legacy.tif",
        compression="tiff_lzw", tiffinfo={317: 2})
    w, h = 93, 42
    entries = [(256,4,1,w), (257,4,1,h), (258,3,4,182), (259,3,1,1), (262,3,1,2),
               (273,4,1,198), (277,3,1,4), (278,4,1,h), (279,4,1,4*w*h), (282,5,1,190),
               (283,5,1,190), (284,3,1,1), (296,3,1,2), (338,3,1,2)]
    header = struct.pack("<2sHIH", b"II",42,8,len(entries))
    header += b"".join(struct.pack("<HHII", *row) for row in entries)
    header += struct.pack("<I4HII",0,8,8,8,8,96,1)
    (valid/"current.tiff").write_bytes(header + bytes([10,40,190,255]) * w*h)
else:
    raise SystemExit("Expected a fresh directory and optionally two local TIFF exports")

size = (257, 143)
color = Image.new("RGB", size)
color.putdata([((x*5+y*79) % 256, (x*y*7+x) % 256, (x*63+y*19) % 256)
               for y in range(size[1]) for x in range(size[0])])
color.save(valid / "rgb.TIF", compression="raw")
color.save(valid / "lzw.tiff", compression="tiff_lzw")
color.save(valid / "deflate.tif", compression="tiff_adobe_deflate")
color.save(valid / "predictor.tiff", compression="tiff_adobe_deflate", tiffinfo={317: 2})
color.save(valid / "packed.tif", compression="packbits")
color.convert("L").save(valid / "gray.tif", compression="tiff_lzw")
color.convert("1").save(valid / "bilevel.tif", compression="packbits")
color.convert("P").save(valid / "palette.tiff", compression="tiff_lzw")
alpha = color.convert("RGBA")
alpha.putpixel((12, 23), (255, 0, 0, 128))
alpha.putpixel((15, 28), (0, 0, 0, 0))
alpha.save(valid / "alpha.tiff", compression="tiff_lzw")
color.save(valid / "rotated.tif", compression="raw", tiffinfo={274: 6})
color.save(valid / "multi.tif", save_all=True, append_images=[alpha], compression="tiff_lzw")

# One big-endian grayscale image, including inline SHORTs in the high half.
raw = color.convert("L").tobytes()
fields = [(256, 4, 257), (257, 4, 143), (258, 3, 8), (259, 3, 1), (262, 3, 1),
          (273, 4, 122), (277, 3, 1), (278, 4, 143), (279, 4, len(raw))]
entries = b"".join(struct.pack(">HHII", tag, typ, 1, value << 16 if typ == 3 else value)
                   for tag, typ, value in fields)
(valid / "big-endian.tiff").write_bytes(b"MM\0*\0\0\0\x08\0\x09" + entries + bytes(4) + raw)

for path in sorted(valid.iterdir()):
    with Image.open(path) as image:
        compression = image.tag_v2[259]
        strips = len(image.tag_v2[273])
        # GDI+ in 1.0.1 keeps the stored rows and ignores orientation tag 274.
        reference = color if path.name == "rotated.tif" else image
        reference.convert("RGBA").save(folder / (path.name + ".png"))
        print(path.name, image.size, compression, strips)
        if path.name == "legacy.tif":
            assert compression == 5 and image.tag_v2[317] == 2
        if path.name == "current.tiff":
            assert compression == 1 and path.stat().st_size == 198 + image.width * image.height * 4
        if path.name == "lzw.tiff":
            assert strips > 1


def patch(name, source, tag, change):
    data = bytearray((valid / source).read_bytes())
    assert data[:2] == b"II"
    directory, = struct.unpack_from("<I", data, 4)
    count, = struct.unpack_from("<H", data, directory)
    for i in range(count):
        field = directory + 2 + 12*i
        key, typ, length, offset = struct.unpack_from("<HHII", data, field)
        if key != tag:
            continue
        assert typ in (3, 4)
        size, fmt = (2, "<H") if typ == 3 else (4, "<I")
        at = field + 8 if size*length <= 4 else offset
        old, = struct.unpack_from(fmt, data, at)
        struct.pack_into(fmt, data, at, change(old))
        (invalid / (name + ".tif")).write_bytes(data)
        return
    raise RuntimeError(tag)


patch("oversize", "rgb.TIF", 256, lambda x: 32769)
patch("offset", "rgb.TIF", 273, lambda x: 2**32 - 4)
patch("bad-layout", "rgb.TIF", 279, lambda x: x - 1)
patch("bad-compression", "rgb.TIF", 259, lambda x: 999)
patch("lzw-truncated", "lzw.tiff", 279, lambda x: x - 2)
patch("deflate-truncated", "deflate.tif", 279, lambda x: x - 2)
patch("packed-truncated", "packed.tif", 279, lambda x: x - 1)
patch("expands-past-strip", "deflate.tif", 256, lambda x: x - 1)
(invalid / "truncated.tiff").write_bytes((valid / "current.tiff").read_bytes()[:-1])
(invalid / "short.tif").write_bytes(b"II\x2a\0\x08")

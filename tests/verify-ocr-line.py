"""Verify local OCR text and coordinate scale for an overlapping-row regression."""
import argparse
import json
import os
from pathlib import Path
import subprocess


def verify(env):
    node = env / "bin" / ("node.exe" if os.name == "nt" else "node")
    worker = env / "ocr/ocr.cjs"
    fixtures = Path(__file__).resolve().parent / "fixtures/ocr"
    source = fixtures / "large-line.png"
    enlarged = fixtures / "large-line-2x.png"
    for mode in ("", "rows", "words"):
        result = subprocess.run([node, worker, enlarged, "", source, mode], capture_output=True,
                                encoding="utf-8", check=True, timeout=45).stdout
        if not mode:
            text = result
        else:
            data = json.loads(result)
            boxes = data["boxes"]
            if not data["nativeSize"] or not boxes or (mode == "rows" and len(boxes) != 1):
                raise ValueError(result)
            for box in boxes:
                if not (0 <= box["x0"] < box["x1"] <= 480 and 0 <= box["y0"] < box["y1"] <= 120):
                    raise ValueError("Coordinates outside native image: " + result)
            if min(b["x0"] for b in boxes) > 40 or max(b["x1"] for b in boxes) < 310:
                raise ValueError("Incomplete text extent: " + result)
            text = "".join(b["text"] for b in boxes)
        if text.strip().replace(" ", "") != "截图验证":
            raise ValueError(result)
        print("PASS", mode or "text", result.strip())


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("env", type=Path)
    verify(parser.parse_args().env.resolve(strict=True))

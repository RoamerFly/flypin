"""Verify the actual exported cells, spans and edited selection independently of FlyPin."""
import csv
from pathlib import Path
import sys
import xml.etree.ElementTree as ET
from zipfile import ZipFile

TABLE = [["120", "350", "814"], ["720", "560", "948"]]
REPORT = [
    ["REGION", "SALES REPORT", "", "", ""],
    ["", "LOCAL", "", "EXPORT", ""],
    ["", "PLAN", "ACTUAL", "PLAN", "ACTUAL"],
    ["NORTH", "", "FIRST\nSECOND\nTHIRD", "TOTAL", ""],
    ["", "", "125", "250", "375"],
]
MERGES = {"A1:A3", "B1:E1", "B2:C2", "D2:E2", "A4:B5", "D4:E4"}
EDIT = "校对\n第一行\nA & B"


def read_tsv(path):
    with path.open(encoding="utf-8", newline="") as stream:
        return list(csv.reader(stream, delimiter="\t", strict=True))


def verify(path, expected, spans):
    with ZipFile(path) as book:
        assert book.testzip() is None
        root = ET.fromstring(book.read("xl/worksheets/sheet1.xml"))
        assert root.tag == "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}worksheet"
        for name in book.namelist():
            if name.endswith((".xml", ".rels")):
                ET.fromstring(book.read(name))
    ranges = [cell.attrib["ref"] for cell in root.findall(".//{*}mergeCell")]
    assert len(ranges) == len(spans) and set(ranges) == spans, ranges
    cells = root.findall(".//{*}sheetData/{*}row/{*}c")
    values = {c.attrib["r"]: c.findtext("{*}is/{*}t") for c in cells}
    wanted = {f"{chr(65 + x)}{y + 1}": text for y, row in enumerate(expected)
              for x, text in enumerate(row) if text}
    assert len(cells) == len(wanted) and values == wanted, (path, values)
    assert not root.findall(".//{*}f"), "Unexpected formula"
    print("PASS", path.name, len(cells), "cells", len(spans), "merged ranges")


def check(folder):
    assert (folder / "done.txt").read_text().startswith("PASS")
    assert read_tsv(folder / "table.tsv") == TABLE
    assert read_tsv(folder / "merged.tsv") == REPORT
    assert read_tsv(folder / "selected.tsv") == [[EDIT, "TOTAL", ""], ["125", "250", "375"]]
    verify(folder / "table.xlsx", TABLE, set())
    verify(folder / "merged.xlsx", REPORT, MERGES)
    edited = [row.copy() for row in REPORT]
    edited[3][2] = EDIT
    verify(folder / "edited.xlsx", edited, MERGES)
    verify(folder / "retry/occupied.xlsx", edited, MERGES)
    assert {p.name for p in (folder/"retry").iterdir()} == {"occupied.xlsx"}


if __name__ == "__main__":
    if not __debug__ or len(sys.argv) < 2:
        sys.exit("Pass at least one --table-smoke output folder with assertions enabled")
    for directory in sys.argv[1:]:
        check(Path(directory))

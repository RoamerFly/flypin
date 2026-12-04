"""Read exported XLSX with openpyxl and cross-check its raw merge and cell markup."""
import csv
import json
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
from zipfile import ZipFile

from openpyxl import load_workbook
from openpyxl.cell.cell import MergedCell


directory = Path(sys.argv[1])
expected = [
    ["REGION", "SALES REPORT", "", "", ""],
    ["", "LOCAL", "", "EXPORT", ""],
    ["", "PLAN", "ACTUAL", "PLAN", "ACTUAL"],
    ["北区\nNORTH", "", "FIRST\nSECOND\nTHIRD", "TOTAL", ""],
    ["", "", "125", "250", "375"],
]
expected_merges = {"A1:A3", "A4:B5", "B1:E1", "B2:C2", "D2:E2", "D4:E4"}
workbook = load_workbook(directory / "merged.xlsx")
sheet = workbook["识别结果"]
assert (sheet.max_row, sheet.max_column) == (5, 5)
assert {str(span) for span in sheet.merged_cells.ranges} == expected_merges
assert [[cell.value or "" for cell in row] for row in sheet["A1:E5"]] == expected
assert isinstance(sheet["B5"], MergedCell) and sheet["B5"].value is None
assert isinstance(sheet["E1"], MergedCell) and sheet["E1"].value is None
assert sheet["A4"].alignment.wrap_text and sheet["C4"].alignment.wrap_text
assert sheet.row_dimensions[4].height >= 45
assert all(dim.width >= 13 for dim in sheet.column_dimensions.values())
covered = {
    cell.coordinate for row in sheet["A1:E5"] for cell in row if isinstance(cell, MergedCell)
}
with ZipFile(directory / "merged.xlsx") as archive:
    xml = ET.fromstring(archive.read("xl/worksheets/sheet1.xml"))
    ns = {"s": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
    cells = xml.findall(".//s:c", ns)
    assert not covered.intersection(cell.attrib["r"] for cell in cells)
    assert len(cells) == 25 - len(covered)

with (directory / "merged.csv").open(encoding="utf-8-sig", newline="") as stream:
    assert list(csv.reader(stream)) == expected

receipt = {
    "reader": "openpyxl and ElementTree",
    "values": expected,
    "excel_merge_ranges": sorted(expected_merges),
    "covered_cells_without_duplicate_values": sorted(covered),
    "multiline": {"A4": sheet["A4"].value, "C4": sheet["C4"].value},
    "excel_row_4_height": sheet.row_dimensions[4].height,
    "csv_values": "verified",
}
(directory / "workbook-check.json").write_text(
    json.dumps(receipt, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
)
print("PASS: independently read all 25 positions, six Excel merges, their anchors, row height, text wrapping, and CSV values.")

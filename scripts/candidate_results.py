"""Compare candidate matrix fields only. Evidence content still requires human review."""
import csv
from pathlib import Path
import re


TARGETS = {
    "Windows x64": ("win-x64", ("NSIS", "ZIP")),
    "macOS arm64": ("osx-arm64", ("DMG", "ZIP")),
    "macOS x64": ("osx-x64", ("DMG", "ZIP")),
    "Linux x64 X11": ("linux-x64", ("AppImage", "deb", "rpm", "tar.gz")),
    "Linux x64 Wayland": ("linux-x64", ("AppImage", "deb", "rpm", "tar.gz")),
}
EVIDENCE = ("系统与桌面", "设备", "子用例", "预期", "实测", "证据路径", "负责人", "复测结论")
FIELDS = {"编号", "目标", "交付形态", "状态", "提交", "产物SHA256", *EVIDENCE}
PLACEHOLDERS = {"", "-", "--", "待填", "待补", "待测", "未测", "跳过", "阻塞", "未提供", "n/a", "todo"}


def summarize(matrix: Path, inventory: dict) -> dict:
    """A complete result only describes reported passes with matching identifiers and filled fields."""
    # X11 and Wayland require separate observations of the very same Linux packages.
    expected = {(target, fmt, f"F{n:02}"): (rid, fmt if fmt == "AppImage" else fmt.lower())
                for target, (rid, formats) in TARGETS.items() for fmt in formats for n in range(1, 13)}
    digests = {(rid, a["format"]): a["sha256"].lower()
               for rid, target in inventory["targets"].items()
               for a in target["artifacts"] if a["format"] is not None}
    commit = inventory["commit"].lower()
    counts = dict.fromkeys(("未测", "通过", "失败", "阻塞"), 0)
    entries = {key: [] for key in expected}
    rows = 0
    try:
        with matrix.open(encoding="utf-8-sig", newline="") as stream:
            reader = csv.DictReader(stream, strict=True, restval="")
            if not reader.fieldnames or len(reader.fieldnames) != len(FIELDS) or set(reader.fieldnames) != FIELDS:
                raise ValueError("Expected the 14 distinct columns of 三端验收矩阵.csv")
            for raw in reader:
                if None in raw:
                    raise ValueError(f"Extra CSV fields on line {reader.line_num}")
                row = {field: value.strip() for field, value in raw.items()}
                key = (row["目标"], row["交付形态"], row["编号"])
                entries.setdefault(key, []).append((reader.line_num, row))
                rows += 1
                if row["状态"] in counts:
                    counts[row["状态"]] += 1
    except csv.Error as exc:
        raise ValueError(f"Invalid matrix CSV: {exc}") from exc

    gaps = []
    for key, records in entries.items():
        target, fmt, feature = key
        reasons = []
        if key not in expected:
            reasons.append("未知的目标、交付形态或功能编号")
        if not records:
            reasons.append("缺行")
        if len(records) > 1:
            reasons.append("重复行")
        digest = digests.get(expected.get(key))
        for line, row in records:
            status = row["状态"]
            prefix = f"行 {line} " if len(records) > 1 else ""
            if status != "通过":
                reasons.append(prefix + (status if status in counts else "状态无效"))
            if (status == "通过" or row["提交"]) and row["提交"].lower() != commit:
                reasons.append(prefix + "提交缺失或与候选提交不符")
            if key in expected:
                if digest is None:
                    reasons.append(prefix + "缺少对应候选包")
                elif (status == "通过" or row["产物SHA256"]) and row["产物SHA256"].lower() != digest:
                    reasons.append(prefix + "产物 SHA256 缺失或与候选包不符")
            if status == "通过":
                empty = [name for name in EVIDENCE if row[name].lower() in PLACEHOLDERS]
                if empty:
                    reasons.append(prefix + "缺少" + "、".join(empty))
                if "子用例" not in empty and key in expected:
                    cases = set(re.findall(r"F[0-9]{2}-[ABC]", row["子用例"]))
                    if cases != {feature + "-" + suffix for suffix in "ABC"}:
                        reasons.append(prefix + "子用例与本组 A、B、C 不符")
        if reasons:
            gaps.append({"target": target, "format": fmt, "feature": feature,
                         "lines": [line for line, _ in records], "reasons": reasons})

    return {"scope": "matrix_fields_only", "complete": not gaps, "expectedRows": len(expected),
            "rows": rows, "counts": counts, "gaps": gaps, "evidenceReview": "manual_required",
            "note": "仅核对矩阵字段与候选提交和包摘要。证据文件内容待人工核查，未验证实测结果、签名或发行条件。"}

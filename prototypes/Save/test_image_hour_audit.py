"""Verify rejection of corrupt evidence using in-memory copies of a completed run."""
from pathlib import Path
import re
import sys

from audit_image_hour import audit, load_log


def check(path):
    lines = load_log(path)
    audit(lines)
    cases = (
        ("ACCEPT connection=", r"next=\d+", "next=0", "Accepted connections"),
        ("SOAK replies=12 ", r"connections=\d+", "connections=0", "connection count"),
        ("SOAK replies=24 ", r"seconds=\S+", "seconds=1.00", "clock"),
        ("IMAGE turn=12 ", r"previews=\d+", "previews=13", "attachment sample"),
        ("IMAGE turn=24 ", r"gen2=\d+", "gen2=-1", "client metrics"),
        ("IMAGE turn=36 ", r"submit_max_ms=\S+", "submit_max_ms=nan", "client metrics"),
        ("SERVER request=1 stage=received ", r"ms=\d+", "ms=-1", "server clock"),
        ("SERVER request=1 stage=sent ", r"ms=\d+", "ms=1500", "response delay"),
        ("CLIENT request=1 stage=delta ", "stage=delta", "stage=missing", "streamed client"),
        ("SERVER request=17 stage=disconnected ", "disconnected", "sent", "server sequence"),
        ("CLOSED ", "live_tiles=0", "live_tiles=1", "retained attachments"),
        ("CLOSED ", "previews=0", "previews=1", "retained attachments"),
    )
    for prefix, match, replacement, reason in cases:
        changed = lines.copy()
        index = next(i for i, line in enumerate(lines) if line.startswith(prefix))
        changed[index] = re.sub(match, replacement, lines[index])
        try:
            audit(changed)
        except ValueError as error:
            if reason not in str(error):
                raise
        else:
            raise AssertionError(f"Accepted invalid evidence: {changed[index]}")
    print("PASS rejected", len(cases), "corrupt log variants")


if __name__ == "__main__":
    check(Path(sys.argv[1]))

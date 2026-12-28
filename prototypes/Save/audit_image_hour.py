"""Recheck a complete --hour --keep-alive --heap-mib 128 console log."""
import argparse
import math
import re
from pathlib import Path

from verify_image_queue import check_timings, check_transport


def audit(lines):
    def rows(name):
        return [line for line in lines if line.startswith(name + " ")]

    def fields(row):
        tokens = row.split()[1:]
        result = dict(item.split("=", 1) for item in tokens)
        if len(result) != len(tokens):
            raise ValueError(f"Repeated field in {row}")
        return result

    def single(name):
        matches = rows(name)
        if len(matches) != 1:
            raise ValueError(f"Expected one {name} record, got {len(matches)}")
        return matches[0]

    if single("PASS 1200") != (
        "PASS 1200 image replies, 2-turn history, exact retry, queued draft, stop and close disconnects"
    ):
        raise ValueError("Missing complete image queue verdict")
    verdict = re.fullmatch(r"PASS one-hour image session seconds=(\d+\.\d+)", single("PASS one-hour"))
    if not verdict:
        raise ValueError("Invalid duration verdict")
    elapsed = float(verdict[1])
    report = re.fullmatch(r"TRANSPORT HTTP/1\.1 requests=1202 connections=(\d+)", single("TRANSPORT"))
    if not report or not math.isfinite(elapsed) or elapsed < 3600:
        raise ValueError("Invalid hour duration or transport")
    connections = int(report[1])
    if not 1 <= connections < 1202 or len(rows("ACCEPT")) != connections:
        raise ValueError("Inconsistent connection reuse")
    accepts = list(map(fields, rows("ACCEPT")))
    starts = [int(event["next"]) for event in accepts]
    network_starts = [int(fields(line)["request"]) for line in rows("NET")
                      if " stage=ConnectionEstablished " in line]
    if ([int(event["connection"]) for event in accepts] != list(range(1, connections + 1))
            or starts != sorted(set(starts)) or starts != network_starts or starts[0] != 1 or 18 not in starts):
        raise ValueError("Accepted connections disagree with client or cancelled retry")
    expected = list(range(12, 1201, 12))
    samples = list(map(fields, rows("IMAGE")))
    progress = list(map(fields, rows("SOAK")))
    if [int(s["turn"]) for s in samples] != expected or [int(s["replies"]) for s in progress] != expected:
        raise ValueError("Missing, duplicated or unordered checkpoints")
    seconds = [float(s["seconds"]) for s in progress]
    if (not all(math.isfinite(t) for t in seconds) or seconds[-1] != elapsed or
            any(end - start < 35.99 for start, end in zip([0.] + seconds, seconds))):
        raise ValueError("Inconsistent clock")
    previous_ms = previous_gen2 = 0
    for sample, point in zip(samples, progress, strict=True):
        turn = int(sample["turn"])
        # The interrupted 17th request is retried on a new connection.
        request = turn + int(turn >= 17)
        if int(point["connections"]) != sum(start <= request for start in starts):
            raise ValueError(f"Inconsistent connection count at turn {turn}")
        ms, gen2 = int(sample["ms"]), int(sample["gen2"])
        median, maximum = float(sample["submit_median_ms"]), float(sample["submit_max_ms"])
        if not (previous_ms < ms and previous_gen2 <= gen2 and 0 <= median <= maximum < math.inf):
            raise ValueError(f"Invalid client metrics at turn {turn}")
        if not (0 < int(sample["heap"]) and 0 < int(sample["rss"]) and
                2 <= int(sample["live_tiles"]) <= turn and 0 <= int(sample["previews"]) <= turn):
            raise ValueError(f"Invalid memory or attachment sample at turn {turn}")
        previous_ms, previous_gen2 = ms, gen2
    if any(int(s["limit"]) != 128 * 1024**2 for s in samples) or int(samples[-1]["gen2"]) < 1:
        raise ValueError("Missing heap limit or full collection")
    closed = fields(single("CLOSED"))
    if min(int(closed["heap"]), int(closed["rss"])) <= 0:
        raise ValueError("Invalid closed memory sample")
    if int(closed["live_tiles"]) or int(closed["previews"]):
        raise ValueError("Window retained attachments")
    cancelled = {17, 1202}
    stages = {}
    for row in rows("SERVER"):
        data = fields(row)
        stages.setdefault(int(data["request"]), []).append((data["stage"], int(data["ms"])))
    if set(stages) != set(range(1, 1203)):
        raise ValueError("Missing server requests")
    for number, records in stages.items():
        events, timings = map(list, zip(*records))
        if timings[0] < 0 or timings != sorted(timings):
            raise ValueError(f"Invalid server clock on request {number}")
        tail = ["partial", "disconnected"] if number in cancelled else ["sent"]
        if events != ["headers", "received", "validated"] + tail:
            raise ValueError(f"Incorrect server sequence {number}: {events}")
        # Each complete reply is deliberately delayed twice by 1.5 seconds.
        if number not in cancelled and timings[-1] - timings[-2] < 2999:
            raise ValueError(f"Missing streamed response delay on request {number}")
    if sum(" stage=delta " in row for row in rows("CLIENT")) != 1202:
        raise ValueError("Missing streamed client event")
    check_timings(rows("CLIENT"), 1202, cancelled, False)
    check_transport(rows("NET"), 1202, connections, False)
    print("Sampled peak live tiles/previews:", max(int(s["live_tiles"]) for s in samples),
          max(int(s["previews"]) for s in samples), "closed: 0 0")
    for key in ("rss", "heap"):
        values = [int(s[key]) / 1024**2 for s in samples]
        print(f"{key} MiB: first={values[0]:.1f} sampled_max={max(values):.1f} "
              f"last={values[-1]:.1f} closed={int(closed[key])/1024**2:.1f}")
    print(f"PASS audited 1200 replies, 100 samples, {connections} connections, {elapsed:.2f}s")


def load_log(path):
    raw = path.read_bytes()
    encoding = "utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig"
    return raw.decode(encoding).splitlines()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", type=Path)
    args = parser.parse_args()
    audit(load_log(args.log))

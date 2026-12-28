"""Probe the packaged worker on a logged-in Mac. Run in both permission states."""
import argparse
from pathlib import Path
import signal
import struct
import subprocess as sp
import sys
import tempfile
from verify_live_mac import start, timeout


def probe(app, fixture, denied):
    with start(fixture) as source:
        header = tuple(map(int, source.stdout.readline().split()))
        assert len(header) == 9, header
        window, bounds, button = header[0], header[1:5], header[5:9]
        assert window > 0 and button[2] > 0 and button[3] > 0, header
        request = struct.pack("<qI4i", window, source.pid, *bounds)

        def collect():
            result = sp.run([app, "--snap-controls"], input=request, capture_output=True, timeout=4)
            return result.returncode, list(struct.iter_unpack("<4i", result.stdout))

        status, controls = collect()
        if denied:
            assert (status, controls) == (5, []), (status, controls)
            print("PASS accessibility untrusted, no controls")
            return
        assert status == 0 and button in controls, (status, button, controls)
        source.stdin.write(b"m")
        source.stdin.flush()
        assert source.stdout.readline() == b"moved\n"
        assert collect() == (3, []), "Moved window accepted"
        print("PASS AppKit button", button, "and stale window rejection")


if __name__ == "__main__":
    if sys.platform != "darwin" or not __debug__:
        sys.exit("Requires macOS and enabled assertions")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("app", type=Path, help="Path to the FlyPin.Save executable")
    parser.add_argument("--denied", action="store_true", help="Expect accessibility permission to be off")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as directory:
        fixture = Path(directory) / "target"
        src = Path(__file__).resolve().parents[2] / "tests/platform/mac_snap.m"
        sp.run(["xcrun", "clang", "-fobjc-arc", "-framework", "Cocoa", src, "-o", fixture],
               check=True, timeout=90)
        signal.signal(signal.SIGALRM, timeout)
        signal.alarm(20)
        try:
            probe(args.app.resolve(strict=True), fixture, args.denied)
        finally:
            signal.alarm(0)

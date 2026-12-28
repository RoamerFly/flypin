"""Verify PR_SET_PDEATHSIG without relying on device or pipe teardown."""
import os
import select
import signal
import subprocess as sp
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path


def check(guard):
    parent = str(os.getpid())
    for wrong in ("0", parent + "1", parent + "x"):
        if sp.run([guard, wrong, "/bin/true"], timeout=3).returncode != 125:
            raise RuntimeError("Unexpected parent accepted")
    # Linux tracks the creating thread, even while the process remains alive.
    # Keep all pipes open until the wait completes.
    with ThreadPoolExecutor(max_workers=1) as owner:
        child = owner.submit(sp.Popen, [guard, parent, "/bin/sh", "-c",
                                'printf "ready\\n"; exec /bin/sleep 30'],
                             stdin=sp.DEVNULL, stdout=sp.PIPE).result()
        try:
            if (not select.select([child.stdout], [], [], 3)[0]
                    or child.stdout.readline() != b"ready\n" or child.poll() is not None):
                raise RuntimeError("Guard did not launch its child")
            owner.shutdown(wait=True)
            if child.wait(timeout=3) != -signal.SIGKILL:
                raise RuntimeError("Expected SIGKILL when owner thread exited")
        finally:
            if child.poll() is None:
                child.kill()
                child.wait()
            child.stdout.close()
    print("PASS parent mismatch rejected and owner thread death delivered SIGKILL")


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))

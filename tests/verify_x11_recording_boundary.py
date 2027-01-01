"""Verify packaged capture gates without connecting to a display or audio device."""

import os
import shutil
import subprocess as sp
import sys
import tempfile
from pathlib import Path


def verify(recorder):
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        installed = root / "env/recorder"
        shutil.copytree(recorder.parent, installed)
        session = root / "recording"
        exe = installed / recorder.name
        environment = dict(
            os.environ, DISPLAY=":800.0", XDG_SESSION_TYPE="x11", PATH=""
        )
        for name in ("WAYLAND_DISPLAY", "FLYPIN_XVFB_TEST", "FLYPIN_XVFB_CAMERA"):
            environment.pop(name, None)

        def reject(reason, *args, **variables):
            result = sp.run(
                [exe, session, "False", *args],
                cwd=root,
                env=dict(environment, **variables),
                input=b"quit\n",
                capture_output=True,
                timeout=8,
                check=False,
            )
            assert result.returncode == 2 and not session.exists(), (reason, result)
            print("PASS refused", reason)

        reject("missing encoder", "--x11")
        (root / "env/bin").mkdir()
        shutil.copy2(shutil.which("ffmpeg"), root / "env/bin/ffmpeg")
        crop = ["--region", "0", "0", "192", "110"]
        feed = ["--portal-window", str(Path(tmp).parent/"flypin-window-test"/"v")]
        reject("portal arbitrary path", "--portal-window", str(root/"v"), *crop)
        reject("portal with desktop grab", *feed, "--x11", *crop)
        reject("portal with offline restoration", *feed, "--restore", *crop)
        reject("portal remote audio", *feed, "--mix", *crop, WAYLAND_DISPLAY="wayland-1",
               PULSE_SERVER="tcp:example.invalid")
        reject("portal implicit camera", *feed, "--pip", "1", *crop, FLYPIN_XVFB_CAMERA="1")
        reject("portal unselected camera", *feed, "--pip", "0", "--camera", "/dev/video0", *crop)
        reject("portal test camera without fixture", *feed, "--pip", "0", "--camera", "fixture", *crop,
               FLYPIN_XVFB_CAMERA="1")
        reject("portal without dimensions", *feed)
        reject("portal with unexpected offset", *feed, "--region", "1", "0", "192", "110")
        reject("missing explicit X11 selection")
        reject("Wayland session", "--x11", XDG_SESSION_TYPE="wayland")
        reject("XWayland display", "--x11", WAYLAND_DISPLAY="wayland-1")
        reject("network display", "--x11", DISPLAY="remote:0")
        reject(
            "remote audio server", "--x11", "--mix", PULSE_SERVER="tcp:example.invalid"
        )
        reject(
            "unselected default camera",
            "--x11",
            "--pip",
            "0",
            "--camera",
            "/dev/video0",
        )
        reject(
            "test video in desktop mode",
            "--x11",
            "--pip",
            "0",
            "--camera",
            "fixture",
            FLYPIN_XVFB_CAMERA="1",
        )
        reject("offline restoration combined with live capture", "--x11", "--restore")
        result = sp.run(
            [exe, session, "False", "--x11"],
            cwd=root,
            env=environment,
            input=b"quit\n",
            capture_output=True,
            timeout=8,
            check=True,
        )
        assert result.stdout.strip() == b"READY 0 0 0"
        assert not list(session.glob("*.mkv"))
        print("PASS local X11 preparation without starting device capture")


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve())

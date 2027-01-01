"""Exercise an interrupted WSL Xvfb session on the Windows recovery helper."""

import hashlib
import math
import os
import shutil
import subprocess as sp
import sys
import tempfile
import time
import uuid
from array import array
from contextlib import ExitStack, contextmanager
from pathlib import Path

base = Path("artifacts/verification/recovery").resolve()


@contextmanager
def audio_session(root):
    # All services and clients use a disposable runtime and a private bus.
    runtime = root / "run"
    runtime.mkdir(mode=0o700)
    os.environ.update(
        XDG_RUNTIME_DIR=str(runtime),
        HOME=str(root),
        XDG_CONFIG_HOME=str(root / "config"),
        PULSE_SERVER="unix:" + str(runtime / "pulse/native"),
    )
    for name in (
        "PULSE_SINK",
        "PULSE_SOURCE",
        "PIPEWIRE_REMOTE",
        "WAYLAND_DISPLAY",
        "FLYPIN_XVFB_TEST",
    ):
        os.environ.pop(name, None)
    if not shutil.which("pipewire") and Path("artifacts/box-path").exists():
        # Local WSL can use the same temporary packages as the isolated toolbar tests.
        packages = Path(Path("artifacts/box-path").read_text().strip()) / "audio"
        assert packages.parent.parent == Path("artifacts").resolve()
        for package in packages.glob("*.deb"):
            sp.run(["dpkg-deb", "-x", package, root], check=True)
        lib = root / "usr/lib/x86_64-linux-gnu"
        os.environ.update(
            PATH=str(root / "usr/bin") + ":" + os.environ["PATH"],
            LD_LIBRARY_PATH=str(lib) + ":" + str(root / "usr/lib"),
            XDG_DATA_DIRS=str(root / "usr/share") + ":/usr/local/share:/usr/share",
            XDG_CONFIG_DIRS=str(root / "etc/xdg") + ":/etc/xdg",
            PIPEWIRE_MODULE_DIR=str(lib / "pipewire-0.3"),
            WIREPLUMBER_MODULE_DIR=str(lib / "wireplumber-0.4"),
            WIREPLUMBER_CONFIG_DIR=str(root / "usr/share/wireplumber"),
            WIREPLUMBER_DATA_DIR=str(root / "usr/share/wireplumber"),
            PIPEWIRE_CONFIG_DIR=str(root / "usr/share/pipewire"),
        )
    with ExitStack() as services:
        for service in ("pipewire", "wireplumber", "pipewire-pulse"):
            process = services.enter_context(sp.Popen([service]))
            services.callback(process.terminate)
        for _ in range(60):
            if (
                sp.run(
                    ["pactl", "info"], check=False, stdout=sp.DEVNULL, stderr=sp.DEVNULL
                ).returncode
                == 0
            ):
                break
            time.sleep(0.1)
        else:
            raise TimeoutError("Private Pulse server unavailable")
        for name in ("flypin_test", "flypin_mic"):
            sp.run(
                [
                    "pactl",
                    "load-module",
                    "module-null-sink",
                    "sink_name=" + name,
                    "rate=48000",
                ],
                check=True,
            )
        time.sleep(0.8)
        sp.run(
            [
                "pactl",
                "load-module",
                "module-remap-source",
                "master=flypin_mic.monitor",
                "source_name=flypin_capture",
            ],
            check=True,
        )
        time.sleep(0.6)
        sp.run(["pactl", "set-default-source", "flypin_capture"], check=True)
        sp.run(["pactl", "set-default-sink", "flypin_test"], check=True)
        yield


def capture(dest, audio=False):
    assert os.environ.get("FLYPIN_XVFB_TEST") == "1"
    with tempfile.TemporaryDirectory() as t, ExitStack() as stack:
        backend = base / "linux-x64/env/recorder/FlyPin.Recording"
        options = []

        def segment(duration):
            time.sleep(duration)

        if audio:
            stack.enter_context(audio_session(Path(t)))
            os.environ["XDG_SESSION_TYPE"] = "x11"
            sys.path.insert(0, str(Path("prototypes/Save").resolve()))
            from concurrent.futures import ThreadPoolExecutor

            from verify_toolbar_audio import tone

            def play(duration):
                time.sleep(0.45)
                with ThreadPoolExecutor(2) as pool:
                    mic = pool.submit(tone, 1200, "flypin_mic")
                    tone(800, "flypin_test")
                    mic.result()
                time.sleep(duration - 1)

            segment = play
            target = Path(t) / "app/env"
            shutil.copytree(backend.parent, target / "recorder")
            (target / "bin").mkdir()
            shutil.copy2(shutil.which("ffmpeg"), target / "bin/ffmpeg")
            backend = target / "recorder/FlyPin.Recording"
            options = ["--x11", "--mix"]
        src = Path(t) / (".FlyPin-" + uuid.uuid4().hex)
        p = sp.Popen(
            [backend, src, "False", *options],
            stdin=sp.PIPE,
            stdout=sp.PIPE,
            text=True,
        )

        def step(command, expected):
            if command:
                print(command, file=p.stdin, flush=True)
            resp = p.stdout.readline().strip()
            print(resp)
            assert resp.startswith(expected)

        try:
            step(None, "READY")
            sp.check_call(["xsetroot", "-solid", "black"])
            step("start", "RECORDING")
            segment(2)
            step("pause", "PAUSED")
            sp.check_call(["xsetroot", "-solid", "white"])
            step("start", "RECORDING")
            segment(2.5)
        finally:
            p.kill()
            p.wait()
        time.sleep(1)
        print([x.name for x in src.iterdir()])
        shutil.copytree(src, dest / src.name)


def verify(folder, audio=False):
    (src,) = folder.glob(".FlyPin-*")

    def hashes():
        return {
            x.name: hashlib.sha256(x.read_bytes()).hexdigest() for x in src.iterdir()
        }

    original = hashes()
    ff = shutil.which("ffmpeg")

    def frames(x):
        return sp.check_output(
            [
                ff,
                "-v",
                "error",
                "-i",
                x,
                "-fps_mode",
                "passthrough",
                "-vf",
                "scale=1:1,format=gray",
                "-f",
                "rawvideo",
                "-",
            ]
        )

    black = frames(next(src.glob("clip*.mkv")))
    white = frames(next(src.glob("pending*.mkv")))
    assert max(black) < 25 and min(white) > 225
    with tempfile.TemporaryDirectory() as t:
        app = Path(t) / "测试 软件"
        shutil.copytree(base / "win-x64", app)
        (app / "env/bin").mkdir(exist_ok=True, parents=True)
        shutil.copy2(ff, app / "env/bin/ffmpeg.exe")
        sp.run(
            [app / "FlyPin.Save.exe", "--recovery-smoke", folder],
            env=dict(os.environ, PATH="", FLYPIN_RESTORE_TEST="1"),
            timeout=45,
            check=True,
        )
    (result,) = folder.glob("FlyPin_*.mp4")
    out = frames(result)
    print(len(black), len(white), len(out), result)
    assert (
        len(out) == len(black) + len(white)
        and max(out[: len(black)]) < 25
        and min(out[len(black) :]) > 225
        and hashes() == original
    )
    if audio:
        pcm = array(
            "h",
            sp.check_output(
                [
                    ff,
                    "-v",
                    "error",
                    "-xerror",
                    "-i",
                    result,
                    "-vn",
                    "-ac",
                    "1",
                    "-ar",
                    "48000",
                    "-f",
                    "s16le",
                    "-",
                ]
            ),
        )
        assert abs(len(pcm) - len(out) * 4000) <= 1024
        for index, samples in enumerate(
            (pcm[: len(black) * 4000], pcm[len(black) * 4000 :])
        ):
            starts = []
            for hz in (800, 1200):

                def level(section, hz=hz):
                    return round(
                        2
                        * math.hypot(
                            *(
                                sum(
                                    x * f(2 * math.pi * hz * i / 48000)
                                    for i, x in enumerate(section)
                                )
                                for f in (math.sin, math.cos)
                            )
                        )
                        / len(section)
                    )

                levels = [
                    level(samples[i : i + 4800])
                    for i in range(0, len(samples) - 4799, 4800)
                ]
                print(index, hz, levels)
                assert (
                    3 <= sum(value > 2500 for value in levels) <= 6
                    and max(levels[-3:]) < 100
                )
                starts.append(next(i for i, value in enumerate(levels) if value > 2500))
            assert abs(starts[0] - starts[1]) <= 1, starts
        print("PASS dual tones in both segments", len(pcm), "samples")
    print("PASS transfer", hashlib.sha256(result.read_bytes()).hexdigest())


if __name__ == "__main__":
    mixed = "--mix" in sys.argv[2:]
    if os.name == "nt":
        with tempfile.TemporaryDirectory(dir=base) as directory:
            folder = Path(directory)
            sp.run(
                [
                    "wsl.exe",
                    "-d",
                    sys.argv[1],
                    "--exec",
                    "dbus-run-session",
                    "--",
                    "xvfb-run",
                    "-a",
                    "-s",
                    "-screen 0 640x480x24 -noreset -nolisten tcp",
                    "env",
                    "FLYPIN_XVFB_TEST=1",
                    "timeout",
                    "30",
                    "python3",
                    "-Bu",
                    "tests/verify_recording_transfer.py",
                    folder.name,
                    *(["--mix"] if mixed else []),
                ],
                check=True,
                timeout=60,
            )
            verify(folder, mixed)
    else:
        capture(base / sys.argv[1], mixed)

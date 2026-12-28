"""Exercise the relocated win-x64 bundle with no host tools, real inputs or network."""

import argparse
import hashlib
import math
import os
import shutil
import subprocess as sp
import tempfile
import time
from array import array
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

MARKER = b"[ZoneTransfer]\r\nZoneId=3\r\n"


def marker(path):
    return Path(str(path) + ":Zone.Identifier")


def snapshot(folder, marked=False):
    files = {}
    for path in folder.rglob("*"):
        if path.is_file():
            if marked and marker(path).read_bytes() != MARKER:
                raise RuntimeError(f"Download marker changed: {path}")
            with path.open("rb") as stream:
                files[path.relative_to(folder)] = hashlib.file_digest(
                    stream, "sha256"
                ).digest()
    return files


def verify_media(encoder, movie, env, root, frames=None):
    def decode(*options):
        return sp.check_output(
            [
                encoder,
                "-nostdin",
                "-v",
                "error",
                "-xerror",
                "-i",
                movie,
                *options,
                "pipe:1",
            ],
            env=env,
            cwd=root,
            timeout=25,
        )

    rgb = decode(
        "-an",
        "-vf",
        "scale=1:1",
        "-fps_mode",
        "passthrough",
        "-pix_fmt",
        "rgb24",
        "-f",
        "rawvideo",
    )
    if frames is None:
        frames = len(rgb) // 3
    if (
        frames < 36
        or len(rgb) != 3 * frames
        or any(
            g < 85 or r > 50 or b > 50
            for r, g, b in zip(rgb[::3], rgb[1::3], rgb[2::3], strict=True)
        )
    ):
        raise RuntimeError("Frame count or test pattern changed")
    samples = array("h", decode("-vn", "-ac", "1", "-ar", "48000", "-f", "s16le"))
    if abs(len(samples) / 48000 - frames / 12) > 0.2:
        raise RuntimeError("Audio duration differs from video")
    for frequency in (800, 1200):
        for offset in (24000, len(samples) - 48000):
            clip = samples[offset : offset + 24000]
            phase = 2 * math.pi * frequency / 48000
            amplitude = math.hypot(
                *(
                    sum(v * wave(i * phase) for i, v in enumerate(clip))
                    for wave in (math.sin, math.cos)
                )
            ) / len(clip)
            if amplitude < 100:
                raise RuntimeError(f"Missing {frequency} Hz test tone at {offset}")
    return frames


def run_toolbar(app, env, root, missing=None, *, exe_name="FlyPin.Save.exe"):
    import uuid

    import win32con
    import win32event
    import win32process
    import win32service

    name = "FlyPin-" + uuid.uuid4().hex
    info = win32process.STARTUPINFO()
    info.lpDesktop = name
    sample = Path(__file__).resolve().parents[2] / "assets/flypin.png"
    output = root / ("录制 工具条" if missing is None else "缺少 " + missing)
    exe = app / exe_name
    args = [exe, "--win-record-smoke", sample, output]
    desk = win32service.CreateDesktop(name, 0, win32con.MAXIMUM_ALLOWED, None)
    try:
        process, _, _, _ = win32process.CreateProcess(
            str(exe), sp.list2cmdline(args), None, None, False, 0, env, str(root), info
        )
        if win32event.WaitForSingleObject(process, 75000) != 0:
            win32process.TerminateProcess(process, 1)
            win32event.WaitForSingleObject(process, 5000)
            raise TimeoutError("Recording toolbar did not exit")
        code = win32process.GetExitCodeProcess(process)
        failure = output / "failure.txt"
        if missing in ("FlyPin.Recording.exe", "ffmpeg.exe"):
            repair = (output / "repair.txt").read_text(encoding="utf8")
            if (
                code
                or missing not in repair
                or list(output.glob(".FlyPin-*"))
                or list(output.glob("*.mp4"))
            ):
                raise RuntimeError(f"Unexpected repair prompt: {repair}")
            print(f"PASS editor repair message: {repair}")
            return None
        if missing is not None:
            expected = f"录音组件缺失，请修复 env/recorder/{missing} 或选择不录声音。"
            if (
                code != 1
                or expected not in failure.read_text(encoding="utf8")
                or list(output.glob("*.mp4"))
                or list(output.glob(".FlyPin-*"))
            ):
                raise RuntimeError(f"Unexpected handling of missing {missing}: {code}")
            print(f"PASS editor reports missing {missing} without starting a recording")
            return None
        if code:
            raise RuntimeError(
                failure.read_text(encoding="utf8")
                if failure.exists()
                else f"Desktop exit {code}"
            )
    finally:
        desk.CloseDesktop()
    (movie,) = output.glob("FlyPin_*.mp4")
    return movie


def check(folder, downloaded=False, desktop=False):
    with tempfile.TemporaryDirectory(prefix="FlyPin 离线 ") as temp:
        root = Path(temp)
        app = root / "便携 程序"
        if downloaded:
            expected = snapshot(folder)
            archive = Path(shutil.make_archive(str(root / "下载"), "zip", folder))
            marker(archive).write_bytes(MARKER)
            shutil.unpack_archive(archive, app)
            # Simulate Windows ZIP extraction with inherited Internet Zone markers.
            for relative in expected:
                marker(app / relative).write_bytes(MARKER)
            if snapshot(app, marked=True) != expected:
                raise RuntimeError("ZIP round trip changed files")
        else:
            shutil.copytree(folder, app)
        project = root / "本地 录制"
        project.mkdir()
        env = {
            k: v
            for k, v in os.environ.items()
            if not k.upper().startswith(("DOTNET_", "FLYPIN_", "COMPLUS_"))
        }
        env.update(
            PATH="", DOTNET_MULTILEVEL_LOOKUP="0", DOTNET_ROOT=str(root / "absent")
        )
        exe = Path("env/recorder/FlyPin.Recording.exe")
        tool = Path("env/bin/ffmpeg.exe")
        args = [
            project,
            "True",
            "--windows-pattern",
            "--mix",
            "--region",
            "0",
            "0",
            "320",
            "160",
        ]
        hidden = (app / tool).rename(app / "encoder.tmp")
        missing = sp.run(
            [app / exe, *args],
            cwd=root,
            env=env,
            timeout=10,
            stdin=sp.DEVNULL,
            check=False,
        )
        if missing.returncode != 2 or list(project.iterdir()):
            raise RuntimeError(
                f"Unexpected missing encoder behavior: {missing.returncode}"
            )
        hidden.rename(app / tool)
        print("PASS missing bundled encoder rejected")
        app = app.rename(root / "移动后 图片")
        encoder = app / tool
        flags = sp.check_output(
            [encoder, "-hide_banner", "-h", "filter=setpts"],
            env=env,
            cwd=root,
            timeout=10,
        )
        args[1] = str(b"strip_fps" in flags)
        with (
            ThreadPoolExecutor(1) as worker,
            sp.Popen(
                [app / exe, *args],
                stdin=sp.PIPE,
                stdout=sp.PIPE,
                text=True,
                env=env,
                cwd=root,
            ) as proc,
        ):

            def expect(prefix, command=None):
                if command:
                    proc.stdin.write(command + "\n")
                    proc.stdin.flush()
                result = worker.submit(proc.stdout.readline).result(timeout=25).strip()
                if not result.startswith(prefix):
                    raise RuntimeError(f"Expected {prefix}, got {result!r}")
                print(result)
                return result

            try:
                expect("READY 0 0")
                for take in (1, 2):
                    expect("RECORDING", "start")
                    time.sleep(1.6)
                    line = expect(f"PAUSED {take} ", "pause")
                frames = int(line.split()[-1])
                expect(f"EXPORTED {frames}", "export")
                proc.stdin.write("quit\n")
                proc.stdin.flush()
                if proc.wait(timeout=8) != 0:
                    raise RuntimeError("Recorder exit failed")
            finally:
                if proc.poll() is None:
                    proc.kill()

        verify_media(encoder, project / "output.mp4", env, root, frames)
        if desktop:
            for component in (
                app / exe,
                encoder,
                (app / exe).parent / "NAudio.Core.dll",
                (app / exe).parent / "NAudio.Wasapi.dll",
            ):
                backup = component.rename(root / component.name)
                try:
                    run_toolbar(app, env, root, component.name)
                finally:
                    backup.rename(component)
            movie = run_toolbar(app, env, root)
            count = verify_media(encoder, movie, env, root)
            print(
                f"PASS isolated desktop toolbar, pause/resume, {count} frames and both mixed tones"
            )
        if downloaded:
            if snapshot(app, marked=True) != expected:
                raise RuntimeError("Recording modified downloaded files")
            print(f"PASS ZIP round trip, {len(expected)} marked files unchanged")
        print(f"PASS offline move, two segments, {frames} frames and both mixed tones")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument(
        "--downloaded",
        action="store_true",
        help="test ZIP extraction and simulated Internet markers on NTFS",
    )
    parser.add_argument(
        "--desktop",
        action="store_true",
        help="exercise the editor toolbar on a private desktop (requires pywin32)",
    )
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("Requires Windows")
    check(options.folder.resolve(strict=True), options.downloaded, options.desktop)

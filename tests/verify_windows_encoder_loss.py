"""Terminate only the private test encoder and recover its mixed audio from the editor."""
from array import array
from concurrent.futures import ThreadPoolExecutor
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

from verify_recording_matrix import env, hashes, install_encoder
from verify_windows_audio import levels


def stop_test_encoder(proc, tool, session):
    partial, = session.glob("*.part.mkv")
    # Match both the exact temporary executable and its direct parent.
    check = """
        $ErrorActionPreference='Stop'
        $child = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$env:FP_PARENT" |
            Where-Object { $_.ExecutablePath -eq $env:FP_ENCODER -and $_.CommandLine.Contains($env:FP_PARTIAL) })
        if ($child.Count -ne 1) { throw 'Test encoder not uniquely identified' }
        $process = Get-Process -Id $child[0].ProcessId
        if ($process.Path -ne $env:FP_ENCODER) { throw 'Unexpected process' }
        Stop-Process -InputObject $process -Force
    """
    sp.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", check],
           env=dict(os.environ, FP_PARENT=str(proc.pid), FP_ENCODER=str(tool), FP_PARTIAL=partial.name), check=True, timeout=20)
    return partial


def verify(editor, recording):
    with tempfile.TemporaryDirectory(prefix="FlyPin-loss-") as tmp:
        app = Path(tmp) / "录屏 原型"
        shutil.copytree(editor, app, ignore=shutil.ignore_patterns("env"))
        shutil.copytree(recording, app / "env/recorder")
        exe = app / "env/recorder/FlyPin.Recording.exe"
        tool = install_encoder(app)
        root = Path(tmp) / "混录 恢复"
        session = root / (".FlyPin-" + "d" * 32)
        session.mkdir(parents=True)
        args = [exe, session, "False", "--windows-pattern", "--mix", "--region", "0", "0", "320", "160"]
        with ThreadPoolExecutor(1) as reader, sp.Popen(args, stdin=sp.PIPE, stdout=sp.PIPE,
                                                       env=env, text=True) as proc:
            def expect(state, command=None):
                if command:
                    print(command, file=proc.stdin, flush=True)
                line = reader.submit(proc.stdout.readline).result(18).strip()
                print(line, flush=True)
                assert line.split()[0] == state, (line, state)
                return line.split()

            try:
                expect("READY")
                expect("RECORDING", "start")
                time.sleep(1.6)
                sealed = int(expect("PAUSED", "pause")[2])
                expect("RECORDING", "start")
                time.sleep(2.5)
                stop_test_encoder(proc, tool, session)
                # Keep stdin open. The recorder must report the loss without a pause.
                expect("INTERRUPTED")
                assert proc.wait(timeout=5) == 4
            finally:
                if proc.poll() is None:
                    proc.kill()

        original = hashes(session)
        partial, = session.glob("*.part.mkv")
        def frames(path):
            return len(sp.check_output([tool, "-nostdin", "-v", "error", "-i", path,
                                        "-vf", "scale=1:1,format=gray", "-fps_mode", "passthrough",
                                        "-f", "rawvideo", "-"], timeout=20))
        pending = frames(partial)
        assert min(sealed, pending) >= 12
        sp.run([app / "FlyPin.Save.exe", "--recovery-smoke", root], env=env, timeout=55, check=True)
        movie, = root.glob("FlyPin_恢复_*.mp4")
        assert hashes(session) == original and set(root.iterdir()) == {session, movie}
        assert frames(movie) == sealed + pending
        pcm = array("h", sp.check_output([tool, "-nostdin", "-v", "error", "-xerror", "-i", movie,
                                         "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"], timeout=25))
        assert abs(len(pcm) - 4000 * (sealed + pending)) <= 1024
        tones = [levels(pcm, start / 12 + .5) for start in (0, sealed)]
        assert all(min(pair) > 3000 for pair in tones), tones
        print("PASS encoder loss, original intact, sealed and recovered frames", sealed, pending,
              "audio samples", len(pcm), "levels", tones)


if __name__ == "__main__":
    if sys.platform != "win32" or not __debug__:
        sys.exit("Run Windows Python with assertions enabled")
    verify(Path(sys.argv[1]), Path(sys.argv[2]))

"""Run the portable profile migration and rollback checks in a disposable desktop."""

import os
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path

from PIL import Image


def launch(args):
    if os.name != "nt":
        env = os.environ.copy()
        home = env.pop("FLYPIN_EDITOR_TEST_HOME", None)
        if home:
            env["HOME"] = home
        return subprocess.run(args, check=False, timeout=75, env=env).returncode
    import win32con
    import win32event
    import win32process
    import win32service

    info = win32process.STARTUPINFO()
    info.lpDesktop = "FlyPin-" + uuid.uuid4().hex
    desk = win32service.CreateDesktop(info.lpDesktop, 0, win32con.MAXIMUM_ALLOWED, None)
    try:
        process, _, _, _ = win32process.CreateProcess(
            str(args[0]),
            subprocess.list2cmdline(args),
            None,
            None,
            False,
            0,
            None,
            None,
            info,
        )
        if win32event.WaitForSingleObject(process, 75000):
            win32process.TerminateProcess(process, 1)
            win32event.WaitForSingleObject(process, 5000)
            raise TimeoutError("Migration checks did not exit")
        return win32process.GetExitCodeProcess(process)
    finally:
        desk.CloseDesktop()


def check(exe):
    with tempfile.TemporaryDirectory(prefix="FlyPin 迁移 ") as folder:
        source = Path(folder) / "合成.png"
        result = Path(folder) / "测试结果"
        Image.new("RGB", (123, 87), "#1b567c").save(source)
        status = launch([exe, "--places-smoke", source, result])
        if status:
            error = result / "failure.txt"
            raise RuntimeError(
                error.read_text(encoding="utf8") if error.exists() else f"Exit {status}"
            )
        rollback = result / "撤销测试"
        backups = list(rollback.glob("image-save.xml.*.bak"))
        if (
            len(backups) != 2
            or backups[0].read_bytes() != backups[1].read_bytes()
            or list(rollback.glob("*.tmp"))
        ):
            raise RuntimeError(
                "Original bytes changed or temporary profile left behind"
            )
        data = result / "移动后/env/data"
        for name in (
            "导出 图片/迁移前.jpg",
            "收藏/迁移后.jpg",
            "导出 图片/目录恢复后.jpg",
        ):
            with Image.open(data / name) as saved:
                if (
                    saved.size != (123, 87)
                    or saved.format != "JPEG"
                    or any(
                        abs(a - b) > 3
                        for a, b in zip(
                            saved.convert("RGB").getpixel((50, 40)),
                            (27, 86, 124),
                            strict=True,
                        )
                    )
                ):
                    raise RuntimeError(f"Unexpected export {name}")
        print(
            "PASS moved legacy paths, JPEG exports, exact undo, concurrent edit and favorite change"
        )


if __name__ == "__main__":
    check(Path(sys.argv[1]).resolve(strict=True))

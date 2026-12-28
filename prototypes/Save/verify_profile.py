"""Exercise data location and restart in disposable copies of a desktop build."""
import os
import shutil
import subprocess
import sys
import tempfile
from unittest.mock import patch
from pathlib import Path

from PIL import Image


def verify(exe):
    if os.name != "nt" and os.geteuid() == 0:
        raise RuntimeError("Use an unprivileged account")
    with tempfile.TemporaryDirectory(prefix="FlyPin 目录 ") as tmp:
        # macOS exposes /var/folders via a symlink to /private/var/folders.
        # The apphost resolves its executable before computing the portable
        # profile. Keep the exact path assertions, using the same physical root.
        root = Path(tmp).resolve(strict=True) if sys.platform == "darwin" else Path(tmp)
        app = root / "只读 应用"
        shutil.copytree(exe.parent, app)
        local = app / "env" / "data"
        if local.exists():
            raise RuntimeError("Expected clean publish output")
        source = root / "样本.png"
        Image.new("RGB", (32, 25), "#136855").save(source)
        home = root / "用户"
        home.mkdir()
        data = root / "数据 空间"
        external = data / "FlyPin" / "data"
        env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(data))

        def check(name, expected, kind, write=False, previous=None):
            output = root / name
            settings = dict(env, FLYPIN_TEST_PROFILE=str(expected),
                            FLYPIN_TEST_PROFILE_WRITE=str(int(write)))
            args = [app / exe.name, "--profile-smoke", source, output]
            if os.name == "nt":
                from verify_place_undo import launch
                with patch.dict(os.environ, settings):
                    code = launch(args)
            else:
                code = subprocess.run(args, cwd=root, env=settings, timeout=25, check=False).returncode
            if code:
                error = output / "failure.txt"
                raise RuntimeError(error.read_text() if error.exists() else code)
            notice, folder, fmt = (output / "profile.txt").read_text().splitlines()
            if kind not in notice or (previous and (folder != str(previous) or fmt != ".jpg")):
                raise RuntimeError(f"{name}: {notice}, {folder}, {fmt}")
            if write:
                if (expected / "pause-fullscreen").read_text() != "1":
                    raise RuntimeError("Setting did not persist")
                with Image.open(output / "sample.jpg") as image:
                    if image.size != (32, 25):
                        raise RuntimeError("Wrong output image")
            if list(expected.glob(".write-*")):
                raise RuntimeError("Leftover write probe")
            print("PASS", name)
            return output

        if sys.platform == "darwin":
            portable = app
            app = root / "飞钉.app" / "Contents" / "MacOS"
            shutil.copytree(portable, app)
            bundle_data = home / "Library/Application Support/FlyPin/data"
            saved = check("应用包外部保存", bundle_data, "用户目录", write=True)
            check("应用包重启", bundle_data, "用户目录", previous=saved)
            if (app / "env/data").exists():
                raise RuntimeError("Created mutable data inside the application bundle")
            app = portable
        elif sys.platform == "linux":
            local.parent.mkdir(exist_ok=True)
            local.parent.chmod(0o555)
            try:
                saved = check("外部保存", external, "用户目录", write=True)
                check("重启恢复", external, "用户目录", previous=saved)
                if local.exists() or external.stat().st_mode & 0o077:
                    raise RuntimeError("Unexpected write or profile directory permissions")
                external.chmod(0o555)
                try:
                    check("外部只读", external, "不可写", previous=saved)
                finally:
                    external.chmod(0o700)
                env["XDG_DATA_HOME"] = "relative"
                check("相对路径回退", home / ".local/share/FlyPin/data", "用户目录", write=True)
                env["XDG_DATA_HOME"] = str(data)
            finally:
                local.parent.chmod(0o755)
        saved = check("便携保存", local, "portable", write=True)
        check("便携重启", local, "portable", previous=saved)
        if os.name == "nt":
            if external.exists():
                raise RuntimeError("Unexpected external Windows data")
            return
        before = (local / "image-save.xml").read_bytes()
        local.chmod(0o555)
        try:
            check("便携只读保留", local, "不可写", previous=saved)
            if (local / "image-save.xml").read_bytes() != before:
                raise RuntimeError("Changed read-only history")
        finally:
            local.chmod(0o700)


if __name__ == "__main__":
    verify(Path(sys.argv[1]).resolve(strict=True))

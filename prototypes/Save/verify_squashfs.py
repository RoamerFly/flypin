"""Mount two Linux desktop builds as ordinary users and test real read-only launches."""
import argparse
import errno
import hashlib
import os
import subprocess
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path

from PIL import Image


@contextmanager
def mounted(image, point):
    point.mkdir()
    subprocess.run(["squashfuse", "-o", "ro", image, point], check=True, timeout=20)
    try:
        if not os.path.ismount(point) or not os.statvfs(point).f_flag & os.ST_RDONLY:
            raise RuntimeError("Expected a separate read-only mount")
        try:
            (point / "env" / "data").mkdir()
        except OSError as error:
            if error.errno != errno.EROFS:
                raise
        else:
            raise RuntimeError("Mount unexpectedly writable")
        yield point / "FlyPin.Save"
    finally:
        subprocess.run(["fusermount3", "-u", point], check=True, timeout=20)
        if os.path.ismount(point):
            raise RuntimeError("Mount still active")


def activation(first, second, root, env):
    host = subprocess.Popen([first], cwd=root, env=env)
    try:
        time.sleep(2)
        if host.poll() is not None:
            raise RuntimeError("Main editor failed to start")
        # The first call confirms the primary is listening on this desktop.
        for child in (first, second):
            try:
                subprocess.run([child], cwd=root, env=env, check=True, timeout=8)
            except subprocess.TimeoutExpired as exc:
                raise RuntimeError(f"Duplicate editor stayed open at {child.parent.name}") from exc
            if host.poll() is not None:
                raise RuntimeError("Activation lost primary editor")
        print("PASS single instance across simultaneous mount paths")
        separate = dict(env, XDG_DATA_HOME=str(root / "独立资料"))
        other = subprocess.Popen([second], cwd=root, env=separate)
        try:
            time.sleep(2)
            if other.poll() is not None:
                raise RuntimeError("Different profiles incorrectly shared the same editor")
            subprocess.run([second], cwd=root, env=separate, check=True, timeout=8)
            if other.poll() is not None or host.poll() is not None:
                raise RuntimeError("An independent editor exited")
            print("PASS different profiles retain separate activation owners")
        finally:
            stop(other)
    finally:
        stop(host)


def stop(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()


def verify(old, new):
    if os.geteuid() == 0:
        raise RuntimeError("Use an unprivileged user")
    with tempfile.TemporaryDirectory(prefix="FlyPin 映像 ") as directory:
        root = Path(directory)
        images = []
        for index, build in enumerate((old, new)):
            if not (build / "FlyPin.Save").is_file() or (build / "env/data").exists():
                raise RuntimeError("Use clean self-contained builds")
            image = root / f"{index}.squashfs"
            subprocess.run(["mksquashfs", build, image, "-noappend", "-processors", "2",
                            "-comp", "zstd", "-no-progress", "-quiet"], check=True, timeout=120)
            with image.open("rb") as stream:
                print(image.name, hashlib.file_digest(stream, "sha256").hexdigest())
            images.append(image)
        home = root / "用户"
        home.mkdir()
        data = home / "数据"
        profile = data / "FlyPin/data"
        env = dict(os.environ, HOME=str(home), XDG_DATA_HOME=str(data),
                   FLYPIN_TEST_PROFILE=str(profile))
        source = root / "输入.png"
        Image.new("RGB", (32, 25), "#136855").save(source)

        def check(index, name, previous=None, write=True):
            output = root / name
            with mounted(images[index], root / ("挂载 " + name)) as exe:
                settings = dict(env, FLYPIN_TEST_PROFILE_WRITE=str(int(write)))
                result = subprocess.run([exe, "--profile-smoke", source, output],
                                        cwd=root, env=settings, timeout=35, check=False)
                if result.returncode:
                    error = output / "failure.txt"
                    raise RuntimeError(error.read_text() if error.exists() else result.returncode)
                notice, folder, fmt = (output / "profile.txt").read_text().splitlines()
                if "用户目录" not in notice or (previous and (folder != str(previous) or fmt != ".jpg")):
                    raise RuntimeError(f"Profile not restored at {name}: {notice} {folder} {fmt}")
                if (profile / "pause-fullscreen").read_text() != "1":
                    raise RuntimeError("Switch not persisted")
                if write:
                    with Image.open(output / "sample.jpg") as result_image:
                        if result_image.size != (32, 25) or result_image.format != "JPEG":
                            raise RuntimeError("Broken export")
                print("PASS EROFS", name)
            return output

        first = check(0, "旧版保存")
        updated = check(1, "新版读取再保存", first)
        before = (profile / "image-save.xml").read_bytes()
        check(0, "旧版回读", updated, False)
        check(1, "新版再读", updated, False)
        if before != (profile / "image-save.xml").read_bytes():
            raise RuntimeError("Read-only round trip changed history")
        with mounted(images[1], root / "挂载 A") as a, mounted(images[1], root / "挂载 B") as b:
            activation(a, b, root, env)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("old", type=Path)
    parser.add_argument("new", type=Path)
    args = parser.parse_args()
    verify(args.old.resolve(strict=True), args.new.resolve(strict=True))

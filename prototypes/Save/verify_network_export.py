"""Private X11 integration test using an ephemeral loopback SFTP export.

Run on Linux with user FUSE mounts, sshfs 3, rclone serve sftp, OpenSSH,
Xvfb, XTest, xwininfo, xauth, D-Bus, Pillow and a self-contained FlyPin build.
Only a fresh fixture directory is shared. No host SSH configuration is needed.
"""

import os
import signal
import socket
import subprocess as sp
import time
import xml.etree.ElementTree as ET
from pathlib import Path

import office_x11 as ui
from PIL import Image

if not __debug__:
    raise SystemExit("Enable assertions")
home = ui.launch()
env = dict(os.environ, HOME=str(home), XDG_CACHE_HOME=str(home / "cache"))
env.pop("SSH_AUTH_SOCK", None)


def run(*cmd):
    sp.run(cmd, check=True, timeout=10, env=env)


root = home / "server"
folder = root / "exports"
folder.mkdir(parents=True)
mount = home / "volume"
mount.mkdir()
share = mount / "exports"
for key in ("client", "host"):
    run("ssh-keygen", "-q", "-t", "ed25519", "-N", "", "-f", home / key)
with socket.socket() as sock:
    sock.bind(("127.0.0.1", 0))
    port = sock.getsockname()[1]
(home / "known").write_text(f"[127.0.0.1]:{port} " + (home / "host.pub").read_text())


def start(remote="/"):
    server = sp.Popen(
        [
            "rclone",
            "serve",
            "sftp",
            root,
            "--addr",
            f"127.0.0.1:{port}",
            "--user",
            "tester",
            "--key",
            home / "host",
            "--authorized-keys",
            home / "client.pub",
            "--config",
            "/dev/null",
            "--dir-cache-time",
            "0s",
            "--vfs-cache-mode",
            "off",
            "--vfs-write-back",
            "0s",
        ],
        env=env,
    )
    try:
        time.sleep(0.6)
        assert server.poll() is None
        run(
            "sshfs",
            f"tester@127.0.0.1:{remote}",
            mount,
            "-p",
            str(port),
            "-F",
            "/dev/null",
            "-o",
            f"IdentityFile={home}/client,IdentitiesOnly=yes,UserKnownHostsFile={home}/known,StrictHostKeyChecking=yes,BatchMode=yes,ServerAliveInterval=2,ServerAliveCountMax=2,dir_cache=no,direct_io,sshfs_sync,attr_timeout=0,entry_timeout=0,negative_timeout=0,max_write=8192",
        )
        assert os.path.ismount(mount) and share.is_dir()
        return server
    except BaseException:
        stop(server)
        raise


def stop(server):
    if server.poll() is None:
        server.kill()
    server.wait(timeout=5)
    if os.path.ismount(mount):
        run("fusermount3", "-u", mount)


sample = home / "input.png"
image = Image.frombytes("RGB", (1640, 1024), os.urandom(1640 * 1024 * 3))
image.save(sample)
config = Path("env/data/image-save.xml")
original = f"<ImageSaveHistory><LastFolder>{share}</LastFolder><LastFormat>.png</LastFormat></ImageSaveHistory>".encode()
config.write_bytes(original)


def until(check, timeout=8):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if found := check():
            return found
        time.sleep(0.001)
    raise TimeoutError(list(folder.iterdir()))


server = start()
try:
    with sp.Popen(["./FlyPin.Save", sample]) as app:
        try:
            editor, w, h, x, y = ui.window("保存图片")
            ui.flush(1.3)
            ui.x.XSetInputFocus(ui.d, editor, 2, 0)

            def save():
                ui.move(x + w - 150, y + h - 42)
                ui.button(1, 1)
                ui.xt.XTestFakeButtonEvent(ui.d, 1, 0, 0)
                ui.flush(0)

            server.send_signal(signal.SIGSTOP)
            save()
            time.sleep(3.6)
            server.send_signal(signal.SIGCONT)
            time.sleep(0.8)
            assert not list(folder.iterdir()) and config.read_bytes() == original
            print("PASS late network probe did not start an export")
            foreign = folder / ".flypin-00000000000000000000000000000000.tmp"
            foreign.write_bytes(b"another window")
            primary = folder
            alternate = root / "alternate" / "exports"
            alternate.mkdir(parents=True)
            for attempt in range(3):
                existing = set(folder.iterdir())
                save()
                temp = until(
                    lambda existing=existing, folder=folder: next(
                        (
                            f
                            for f in folder.glob(".flypin-*.tmp")
                            if f not in existing and f.stat().st_size > 0
                        ),
                        None,
                    )
                )
                server.send_signal(signal.SIGSTOP)
                time.sleep(0.3)
                assert 0 < temp.stat().st_size < sample.stat().st_size * 0.95
                server.kill()
                server.wait(timeout=5)
                time.sleep(1.5)
                assert (
                    not list(folder.glob("*.png"))
                    and config.read_bytes() == original
                    and app.poll() is None
                )
                print("PASS disconnected mid-write", attempt + 1, temp.stat().st_size)
                stop(server)
                assert not share.exists()
                save()
                ui.flush(0.7)
                assert not share.exists() and config.read_bytes() == original
                if not attempt:
                    changed = temp
                    changed.write_bytes(b"changed by another client")
                    folder = alternate
                    server = start("/alternate")
                else:
                    if attempt == 1:
                        # Same mountpoint, same basename and identical image prefix,
                        # but the next export targets a different remote directory.
                        duplicate = primary / temp.name
                        prefix = temp.read_bytes()
                        duplicate.write_bytes(prefix)
                        folder = primary
                    server = start()
            save()
            saved = until(lambda: next(folder.glob("*.png"), None), 14)
            until(lambda: config.read_bytes() != original)
            assert ET.parse(config).findtext("LastFolder") == str(share)
            with Image.open(saved) as reopened:
                assert reopened.convert("RGB").tobytes() == image.tobytes()
            assert not temp.exists(), temp
            assert duplicate.exists() and duplicate.read_bytes() == prefix, (
                "deleted matching file on a different share"
            )
            assert set(folder.iterdir()) == {saved, changed, foreign, duplicate}
            print("PASS matching file on replacement SSHFS share preserved")
            assert (
                changed.read_bytes() == b"changed by another client"
                and foreign.read_bytes() == b"another window"
            )
            print(
                "PASS recovered exact pixels, removed matching partial, preserved modified and unrelated files"
            )
        finally:
            app.terminate()
finally:
    stop(server)

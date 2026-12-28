"""Exercise a second application's paste on a disposable X11 or nested Weston session."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

import gi

gi.require_version("Gdk", "3.0")
gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, Gtk


def check(app, sample):
    with tempfile.TemporaryDirectory() as root:
        folder = Path(root) / "识别 测试"
        env = dict(os.environ, FLYPIN_TEST_OCR_CLIPBOARD="1", FLYPIN_TEST_OCR_RECEIVER="1")
        with subprocess.Popen([app, "--ocr-smoke", sample, folder], env=env) as client:
            try:
                deadline = time.monotonic() + 60
                while not (folder / "ready").is_file():
                    if client.poll() is not None or time.monotonic() > deadline:
                        raise RuntimeError("Editor failed before clipboard handoff")
                    time.sleep(0.05)
                window = Gtk.Window(title="FlyPin OCR paste check")
                entry = Gtk.Entry()
                window.add(entry)
                window.show_all()
                window.present()
                entry.grab_focus()
                try:
                    board = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
                    requested = False
                    deadline = time.monotonic() + 6
                    while entry.get_text() != "已校对 FlyPin 6172":
                        while Gtk.events_pending():
                            Gtk.main_iteration_do(False)
                        if time.monotonic() > deadline:
                            raise RuntimeError(f"Paste failed, requested={requested}, size={len(entry.get_text())}, "
                                               f"text target={board.wait_is_text_available()}, "
                                               f"clipboard matches={board.wait_for_text() == '已校对 FlyPin 6172'}")
                        # GTK pastes asynchronously. A second request can insert the same text twice.
                        focused = not os.getenv("WAYLAND_DISPLAY") or window.is_active()
                        if not requested and focused and board.wait_for_text() == "已校对 FlyPin 6172":
                            entry.paste_clipboard()
                            requested = True
                        time.sleep(0.04)
                finally:
                    window.destroy()
                (folder / "received").touch()
                if client.wait(timeout=75):
                    raise RuntimeError("Editor smoke test failed")
                print("PASS GTK paste", sample.name, (folder / "ocr.txt").read_text())
            finally:
                if client.poll() is None:
                    client.kill()
                if (folder / "failure.txt").is_file():
                    print((folder / "failure.txt").read_text(), file=sys.stderr)


if __name__ == "__main__":
    if os.getenv("FLYPIN_PRIVATE_DESKTOP") != "1":
        raise SystemExit("Use only on a disposable desktop with FLYPIN_PRIVATE_DESKTOP=1")
    print("GTK", Gdk.Display.get_default().__gtype__.name)
    for size in ("baseline", 12, 24, 42):
        image = Path(__file__).resolve().parents[2] / f"tests/fixtures/ocr/{size}.png"
        if not image.is_file():
            raise FileNotFoundError(image)
        check(Path(sys.argv[1]).resolve(strict=True), image)

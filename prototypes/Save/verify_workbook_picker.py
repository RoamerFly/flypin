"""Drive the native Excel chooser on a private X11 desktop."""
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import time

import office_x11 as ui
import verify_ocr_table as tables

if not __debug__:
    sys.exit("Assertions are required")
if len(sys.argv) == 2:
    os.environ["FLYPIN_PICKER_BUILD"] = str(Path(sys.argv[1]).resolve())
os.environ.update(GDK_BACKEND="x11", FLYPIN_TEST_WORKBOOK_PICKER="1")
home = ui.launch()
import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk, Gdk

runtime = Path(os.environ["FLYPIN_PICKER_BUILD"])/"env"
shutil.copytree(runtime/"ocr", "env/ocr")
Path("env/bin").mkdir()
shutil.copy2(runtime/"bin/node", "env/bin/node")
samples = Path(__file__).resolve().parents[2]/"tests/fixtures/ocr"
out = home/"result"
data = out/"env/data"
target = data/"报表 2026"
first = target/"first.xlsx"
history = data/"workbook-folder.txt"


def dialog():
    handle, *_ = ui.window("导出表格")
    ui.x.XSetInputFocus(ui.d, handle, 2, 0)
    ui.flush(.4)


def press(*names):
    codes = [ui.x.XKeysymToKeycode(ui.d, ui.x.XStringToKeysym(n.encode())) for n in names]
    assert all(codes)
    for code in codes:
        ui.xt.XTestFakeKeyEvent(ui.d, code, 1, 0)
    for code in reversed(codes):
        ui.xt.XTestFakeKeyEvent(ui.d, code, 0, 0)
    ui.flush(.1)
    for _ in range(45):
        while Gtk.events_pending():
            Gtk.main_iteration_do(False)
        time.sleep(.01)


with sp.Popen(["./FlyPin.Save", "--table-smoke", samples, out]) as app:
    try:
        dialog()
        target.mkdir(parents=True)
        press("Escape")
        dialog()
        assert not history.exists()
        assert set(home.rglob("*.xlsx")) == {out/"table.xlsx", out/"merged.xlsx"}
        clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
        clipboard.set_text(str(first), -1)
        press("Control_L", "a")
        press("Control_L", "v")
        press("Return")
        dialog()
        assert first.is_file() and history.read_text() == "env/data/报表 2026"
        press("Return")
        dialog()
        assert (target/"FlyPin.xlsx").is_file()
        press("Return")
        dialog()
        denied = home/"blocked"
        denied.mkdir(mode=0o555)
        try:
            for destination in (denied/"blocked.xlsx", home/"recovered.xlsx"):
                clipboard.set_text(str(destination), -1)
                press("Control_L", "a")
                press("Control_L", "v")
                press("Return")
                if destination.parent == denied:
                    dialog()
                    assert not list(denied.iterdir())
                    assert history.read_text() == "env/data/另一目录"
            assert app.wait(timeout=15) == 0
        finally:
            denied.chmod(0o700)
        tables.check(out)
        edited = [row.copy() for row in tables.REPORT]
        edited[3][2] = tables.EDIT
        for path in (first, target/"FlyPin.xlsx", data/"另一目录/FlyPin.xlsx", home/"recovered.xlsx"):
            tables.verify(path, edited, tables.MERGES)
        print("PASS cancelled picker, reused portable folder, denied write and preserved edits on retry")
    finally:
        if app.poll() is None:
            app.kill()
        if (out/"failure.txt").exists():
            print((out/"failure.txt").read_text())

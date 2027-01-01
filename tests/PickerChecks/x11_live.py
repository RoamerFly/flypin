"""Drive GTK sources independently from the XComposite pin and its reader."""
from pathlib import Path
import os
import subprocess as sp
import time


def main():
    assert os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
    assert Path.cwd() == Path.home() / "FlyPin" and Path.home().parent == Path(os.environ["RUNNER_TEMP"])
    assert "xvfb-run." in os.environ["XAUTHORITY"] and not os.getenv("WAYLAND_DISPLAY")
    import gi
    gi.require_version("Gtk", "3.0")
    gi.require_version("GdkX11", "3.0")
    from gi.repository import Gtk, GLib, Gdk, GdkPixbuf, GdkX11

    for name, offset, output in [("left", 0, "screen"), ("right", 1024, "none")]:
        sp.run(["xrandr", "--setmonitor", name, f"1024/271x768/203+{offset}+0", output], check=True)

    def settle(seconds):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            while GLib.MainContext.default().iteration(False):
                pass
            time.sleep(.01)

    def paint(widget, colour):
        bmp = GdkPixbuf.Pixbuf.new(GdkPixbuf.Colorspace.RGB, False, 8, 480, 300)
        bmp.fill(colour)
        if colour != 0xff00ffff:
            bmp.new_subpixbuf(88, 50, 24, 90).fill(0x00ff00ff)
        widget.set_from_pixbuf(bmp)

    keys = []

    def window(x, y, colour):
        win = Gtk.Window(title="FlyPin GTK live source")
        win.set_decorated(False)
        win.connect("key-press-event", lambda widget, event: keys.append((widget.get_window().get_xid(), Gdk.keyval_name(event.keyval))))
        win.move(x, y)
        image = Gtk.Image()
        paint(image, colour)
        win.add(image)
        win.show_all()
        win.present()
        return win

    def active(target, key=None):
        settle(.45)
        xid = target.get_window().get_xid()
        actual = int(sp.check_output(["xdotool", "getactivewindow"], timeout=3))
        print("foreground expected", xid, "actual", actual)
        assert actual == xid
        if key:
            keys.clear()
            sp.run(["xdotool", "key", key], timeout=3, check=True)
            settle(.15)
            assert keys == [(xid, key)], keys

    log = Path(os.environ["FLYPIN_DUAL_OUTPUT"]) / "live.txt"
    req = Path("request")
    win = cover = None
    end = time.monotonic() + 75
    with log.open("w") as stream:
        app = sp.Popen(["./FlyPin.Save"], stdout=stream, stderr=sp.STDOUT)
    try:
        while app.poll() is None:
            assert time.monotonic() < end, "host timeout"
            settle(.025)
            if not req.exists():
                continue
            command, *args = req.read_text().split()
            req.unlink()
            if command == "ready":
                if cover:
                    cover.destroy()
                    cover = None
                if win:
                    win.destroy()
                win = window(1200, 180, 0xff7733ff)
            elif command == "move":
                win.move(1350, 270)
                paint(win.get_child(), 0x136fd5ff)
            elif command == "cover":
                cover = window(1400, 340, 0xff00ffff)
                if os.getenv("FLYPIN_LIVE_FOCUS") == "1":
                    active(cover)
            elif command == "active":
                active(win, "F7")
            elif command == "stale":
                win.destroy()
                win = window(1350, 270, 0xff7733ff)
                settle(.15)
                cover.present()
                active(cover)
            elif command == "guard":
                active(cover, "F8")
            elif command == "repaint":
                paint(win.get_child(), 0xff7733ff)
            elif command == "key":
                sp.run(["xdotool", "windowfocus", "--sync", args[0], "key", "f"], timeout=4, check=True)
            elif command == "minimize":
                win.iconify()
            elif command == "replace":
                previous = win.get_window().get_xid()
                win.destroy()
                win = window(1350, 270, 0xff7733ff)
                assert win.get_window().get_xid() != previous
            elif command == "after":
                paint(win.get_child(), 0x136fd5ff)
            else:
                raise ValueError(command)
            settle(.4)
            if command == "minimize":
                assert win.get_window().get_state() & Gdk.WindowState.ICONIFIED
            else:
                assert tuple(win.get_position()) == ((1200, 180) if command == "ready" else (1350, 270))
            result = f"{os.getpid()} {win.get_window().get_xid()}"
            print(command, result)
            Path("reply.tmp").write_text(result)
            Path("reply.tmp").replace("reply")
        data = log.read_text()
        if app.returncode or "X11 LIVE PASS" not in data:
            raise RuntimeError("live run failed " + str(app.returncode))
    finally:
        if app.poll() is None:
            app.terminate()
        app.wait(timeout=4)
        data = log.read_text()
        print(data)
        if app.returncode:
            print("::error title=X11 F04-34::" + data.replace("\n", " / ")[-1400:])


if __name__ == "__main__":
    main()

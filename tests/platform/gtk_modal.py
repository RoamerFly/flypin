"""Check nested GTK event loops on an isolated display, without reading user data."""
import os
import sys
import gi
gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gtk, Gdk, GLib


def check_dialog(parent, title, during):
    dialog = Gtk.MessageDialog(transient_for=parent, modal=True, text=title,
                               buttons=Gtk.ButtonsType.OK)
    failures = []
    visited = []

    def interact():
        try:
            assert dialog.get_mapped() and dialog.get_modal()
            assert dialog.get_transient_for() is parent
            during(dialog)
            visited.append(True)
        except Exception as exc:
            failures.append(exc)
        finally:
            dialog.response(Gtk.ResponseType.OK)
        return False

    GLib.timeout_add(200, interact)
    try:
        assert dialog.run() == Gtk.ResponseType.OK
    finally:
        dialog.destroy()
    if failures:
        raise failures[0]
    assert visited == [True]


def exercise(backend):
    display = Gdk.Display.get_default()
    assert backend in display.__class__.__name__, type(display)
    question = Gtk.Window(title="截图问答")
    question.set_default_size(420, 120)
    field = Gtk.Entry()
    question.add(field)
    question.show_all()
    field.grab_focus()
    field.set_text("对比 ")
    field.set_position(-1)
    context = Gtk.IMContextSimple()
    context.set_client_window(field.get_window())
    context.connect("commit", lambda _, text: field.set_position(
        field.insert_text(text, field.get_position())))
    context.emit("commit", "两张截图")
    assert field.get_text() == "对比 两张截图"
    entries = []
    menu = Gtk.Menu()
    item = Gtk.MenuItem(label="再次截图")
    menu.append(item)
    menu.show_all()

    def action(error):
        def select(_):
            assert error.get_mapped() and question.get_mapped()
            entries.append(field.get_text())
        check_dialog(error, "选择截图区域", select)
        assert error.get_mapped()
        entries.append("returned")

    def while_error(error):
        handler = item.connect("activate", lambda _: action(error))
        try:
            item.activate()
        finally:
            item.disconnect(handler)
        assert entries == ["对比 两张截图", "returned"]

    check_dialog(question, "保存目录不可写", while_error)
    assert question.get_mapped() and question.get_sensitive()
    field.grab_focus()
    context.emit("commit", "的差异")
    assert field.get_text() == "对比 两张截图的差异"
    assert question.get_focus() is field
    context.set_client_window(None)
    menu.destroy()
    question.destroy()
    print("P06 PASS", backend, "nested dialogs, menu activation, simulated IM commit and retained draft")


if __name__ == "__main__":
    if not os.getenv("FLYPIN_UI_FIXTURE"):
        sys.exit("Use an isolated test display")
    exercise(sys.argv[1])

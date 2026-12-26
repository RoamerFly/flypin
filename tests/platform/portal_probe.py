"""Exercise portal negotiation up to the consent prompt on disposable CI desktops."""
import os
import uuid
import time
from gi.repository import Gio, GLib

BUS = "org.freedesktop.portal.Desktop"
ROOT = "/org/freedesktop/portal/desktop"
PREFIX = "org.freedesktop.portal."
V = GLib.Variant


class SessionUnavailable(RuntimeError):
    pass


def token():
    return "flypin_" + uuid.uuid4().hex


def call(path, interface, method, args=None):
    return bus.call_sync(BUS, path, interface, method, args, None,
                         Gio.DBusCallFlags.NONE, 15000, None).unpack()


def request(interface, method, signature, args, options, cancel=False):
    handle = token()
    options["handle_token"] = V("s", handle)
    sender = bus.get_unique_name()[1:].replace(".", "_")
    path = ROOT + "/request/" + sender + "/" + handle
    loop = GLib.MainLoop()
    replies = []

    def response(conn, name, obj, iface, signal, params):
        replies.append(params.unpack())
        loop.quit()

    sub = bus.signal_subscribe(BUS, PREFIX + "Request", "Response", path, None,
                               Gio.DBusSignalFlags.NONE, response)
    try:
        result, = call(ROOT, PREFIX + interface, method, V(signature, (*args, options)))
        assert result == path
        timer = GLib.timeout_source_new(900 if cancel else 12000)
        timer.set_callback(lambda *_: loop.quit())
        timer.attach()
        loop.run()
        timer.destroy()
        if not replies:
            call(path, PREFIX + "Request", "Close")
            if not cancel:
                raise TimeoutError(method)
            print(method, "client cancelled outstanding request")
            return
        code, values = replies[0]
        print(method, "response", code)
        if method == "CreateSession" and code == 2:
            raise SessionUnavailable("Portal could not create session")
        if code != 0:
            raise RuntimeError(f"{method} refused or unavailable ({code})")
        return values
    finally:
        bus.signal_unsubscribe(sub)


def screencast():
    # A desktop backend can restart after Request.Close. Retry only setup,
    # never a user cancellation, source selection or authorization prompt.
    for attempt in range(3):
        try:
            created = request("ScreenCast", "CreateSession", "(a{sv})", (),
                              {"session_handle_token": V("s", token())})
            break
        except SessionUnavailable:
            if attempt == 2:
                raise
            print("CreateSession unavailable, retrying setup")
            time.sleep(0.5 * (attempt + 1))
    path = created["session_handle"]
    try:
        request("ScreenCast", "SelectSources", "(oa{sv})", (path,), {"types": V("u", 1)})
        request("ScreenCast", "Start", "(osa{sv})", (path, ""), {}, cancel=True)
    finally:
        try:
            call(path, PREFIX + "Session", "Close")
        except GLib.Error as error:
            if "UnknownMethod" not in error.message:
                raise


if __name__ == "__main__":
    if os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("WAYLAND_DISPLAY") != "wayland-flypin":
        raise SystemExit("Run in the isolated CI session only")
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
    xml, = call(ROOT, "org.freedesktop.DBus.Introspectable", "Introspect")
    interfaces = {item.name for item in Gio.DBusNodeInfo.new_for_xml(xml).interfaces}
    for name in ("Screenshot", "ScreenCast", "GlobalShortcuts", "RemoteDesktop"):
        print(name, PREFIX + name in interfaces)
    if PREFIX + "GlobalShortcuts" in interfaces:
        session = request("GlobalShortcuts", "CreateSession", "(a{sv})", (),
                          {"session_handle_token": V("s", token())})["session_handle"]
        try:
            shortcuts = request("GlobalShortcuts", "ListShortcuts", "(oa{sv})", (session,), {})
            assert "shortcuts" in shortcuts
            print("P01 PASS shortcut session and listing; binding untested")
        finally:
            call(session, PREFIX + "Session", "Close")
    else:
        print("P01 BLOCKED GlobalShortcuts interface unavailable")
    for attempt in range(2):
        screencast()
    print("P02 PASS repeated ScreenCast negotiation; no stream acquisition asserted")

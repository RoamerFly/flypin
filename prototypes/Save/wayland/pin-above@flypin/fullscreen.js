// GNOME 50. A passive, app-owned Wayland panel stays above the fullscreen
// source. Only selector commands are bound and only until it closes.
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';

const path = '/org/flypin/Fullscreen';
const iface = 'org.flypin.Fullscreen';
const xml = `<node><interface name="${iface}">
    <method name="Begin"><arg type="b" direction="in"/><arg type="b" direction="out"/></method>
    <method name="BeginSnap"><arg type="b" direction="in"/><arg type="b" direction="out"/></method>
    <method name="CopyPng"><arg type="ay" direction="in"/><arg type="b" direction="out"/></method>
    <method name="WatchPause"><arg type="b" direction="out"/></method>
    <signal name="Pause"><arg type="u"/></signal>
    <signal name="Change"><arg type="u"/></signal>
</interface></node>`;

export class FullscreenLayer {
    constructor() {
        if (typeof Meta.Window.prototype.set_type !== 'function') return;
        this.clients = new Set();
        this.shortcuts = new Map();
        this.object = Gio.DBusExportedObject.wrapJSObject(xml, this);
        this.object.export(Gio.DBus.session, path);
        global.display.connectObject('window-created', (_, w) => {
            for (const client of this.clients) client.watch(w);
        }, 'notify::focus-window', () => this.refresh(), this);
        Main.layoutManager.connectObject('monitors-changed', () => this.refresh(), this);
        this.refresh();
    }

    refresh() {
        const source = global.display.focus_window;
        if (source !== this.source) {
            this.source?.disconnectObject(this);
            this.source = source;
            source?.connectObject('notify::fullscreen', () => this.refresh(), this);
        }
        if (this.copy && this.target(this.copy.pid) !== this.copy.source) this.copy = null;
        for (const client of this.clients) client.update();
        for (const [name, watch] of this.shortcuts) {
            const active = this.fullscreenFor(watch.pid);
            if (watch.active === active) continue;
            watch.active = active;
            this.pauseState(name, active ? 1 : 0);
        }
    }

    target(pid) {
        const w = this.source;
        return global.display.get_n_monitors() === 1 && w && w.get_pid() > 0 &&
            w.get_pid() !== pid && w.is_fullscreen() && w.showing_on_its_workspace() ? w : null;
    }

    // A private connection identifies one selector. Accept one explicit
    // Return result from that exact connection, never read the clipboard.
    CopyPngAsync([data], call) {
        const grant = this.copy;
        let ok = false;
        if (grant && grant.name === call.get_sender()) {
            this.copy = null;
            const signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (this.target(grant.pid) === grant.source && GLib.get_monotonic_time() <= grant.until &&
                data?.length > 8 && data.length <= 32 * 1024 * 1024 &&
                signature.every((v, index) => data[index] === v)) {
                try {
                    St.Clipboard.get_default().set_content(St.ClipboardType.CLIPBOARD,
                        'image/png', new GLib.Bytes(data));
                    ok = true;
                } catch (e) {
                    console.warn('FlyPin clipboard write failed');
                }
            }
        }
        call.return_value(new GLib.Variant('(b)', [ok]));
    }

    // No key grab and no titles, IDs or screen content leave the shell.
    // The sender's private bus connection owns just one boolean subscription.
    fullscreenFor(pid) {
        const w = this.source;
        return !!w && w.get_pid() > 0 && w.get_pid() !== pid &&
            w.is_fullscreen() && w.showing_on_its_workspace();
    }

    pauseState(name, state) {
        Gio.DBus.session.emit_signal(name, path, iface, 'Pause', new GLib.Variant('(u)', [state]));
    }

    WatchPauseAsync(_args, call) {
        const name = call.get_sender();
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [name]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 400, null, (bus, result) => {
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    if (!this.object || !pid) throw new Error();
                    if (!this.shortcuts.has(name)) {
                        const owner = Gio.bus_watch_name_on_connection(bus, name, Gio.BusNameWatcherFlags.NONE,
                            null, () => {
                                if (this.shortcuts.delete(name)) Gio.bus_unwatch_name(owner);
                            });
                        this.shortcuts.set(name, {pid, owner, active: this.fullscreenFor(pid)});
                    }
                    call.return_value(new GLib.Variant('(b)', [this.shortcuts.get(name).active]));
                } catch {
                    call.return_dbus_error('org.flypin.Unavailable', 'Fullscreen state unavailable');
                }
            });
    }

    BeginSnapAsync(args, call) {
        this.BeginAsync(args, call, true);
    }

    BeginAsync([chat], call, snap = false) {
        const reply = ok => call.return_value(new GLib.Variant('(b)', [ok]));
        const name = call.get_sender();
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [name]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 400, null, (bus, result) => {
                let client;
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    if (!pid || !this.object || (!chat && !this.target(pid))) return reply(false);
                    client = new Panel(this, name, pid, chat);
                    client.snap = snap && !chat;
                    this.clients.add(client);
                    for (const actor of global.get_window_actors()) client.watch(actor.meta_window);
                    reply(!!(client.source || client.pending));
                } catch (error) {
                    console.warn('FlyPin panel: ' + error.message);
                    client?.destroy();
                    reply(false);
                }
            });
    }

    destroy() {
        if (!this.object) return;
        this.copy = null;
        for (const [name, watch] of this.shortcuts) {
            this.pauseState(name, 2);
            Gio.bus_unwatch_name(watch.owner);
        }
        this.shortcuts.clear();
        this.object.unexport();
        this.object = null;
        this.source?.disconnectObject(this);
        global.display.disconnectObject(this);
        Main.layoutManager.disconnectObject(this);
        for (const client of this.clients) client.destroy();
    }
}

class Panel {
    constructor(adapter, name, pid, chat) {
        this.adapter = adapter;
        this.name = name;
        this.pid = pid;
        this.chat = chat;
        // Begin is a preflight. Never transfer it to a different source
        // before the app's surface arrives.
        this.pending = adapter.target(pid);
        this.keys = new Map();
        this.windows = new Set();
        this.owner = Gio.bus_watch_name_on_connection(Gio.DBus.session, name, Gio.BusNameWatcherFlags.NONE,
            null, () => this.destroy());
        this.expire = GLib.timeout_add_seconds(GLib.PRIORITY_DEFAULT, 5, () => {
            this.expire = 0;
            if (!this.window) this.destroy();
            return GLib.SOURCE_REMOVE;
        });
    }

    watch(w) {
        if (!w || w.get_client_type() !== Meta.WindowClientType.WAYLAND || w.get_pid() !== this.pid ||
            this.window || this.windows.has(w)) return;
        const match = () => {
            if (this.window || w.get_window_type() !== Meta.WindowType.NORMAL) return;
            const id = this.chat ? 'org.flypin.question' : 'org.flypin.selector';
            const title = this.chat ? 'FlyPin · 截图问答' : '选择截图区域';
            if (w.get_wm_class() !== id || w.get_title() !== title) return;
            this.window = w;
            this.update();
        };
        this.windows.add(w);
        w.connectObject('notify::title', match, 'notify::wm-class', match, 'unmanaged', () => {
            this.windows.delete(w);
            if (this.window === w) {
                this.window = null;
                this.destroy();
            }
        }, this);
        match();
    }

    signal(code) {
        Gio.DBus.session.emit_signal(this.name, path, iface, 'Change', new GLib.Variant('(u)', [code]));
    }

    update() {
        const w = this.window;
        const target = this.adapter.target(this.pid);
        if (this.pending && this.pending !== target) {
            this.pending = null;
            this.signal(0);
            if (!this.chat) { this.destroy(); return; }
        }
        if (!w) return;
        this.pending = null;
        if (this.source === target) return;
        if (this.source) this.restore();
        if (!target || (!this.chat && this.completed)) return;
        this.source = target;
        try {
            if (!this.chat) {
                this.completed = true;
                const commands = [['Escape', 2], ['Return', 4]];
                if (this.snap) commands.push(['F2', 6]);
                for (const [key, code] of commands) {
                    const action = global.display.grab_accelerator(key,
                        Meta.KeyBindingFlags.TRIGGER_RELEASE | Meta.KeyBindingFlags.IGNORE_AUTOREPEAT);
                    if (!action && code === 6) continue; // Keep existing shortcuts on a conflict.
                    if (!action) throw new Error('selector shortcut unavailable');
                    this.keys.set(action, code);
                    Main.wm.allowKeybinding(Meta.external_binding_name_for_action(action), Shell.ActionMode.NORMAL);
                }
                const send = (id, up) => {
                    if (!this.source || this.source !== this.adapter.target(this.pid) || !this.keys.has(id)) return;
                    const code = this.keys.get(id) + up;
                    if (code >= 6) {
                        if (!!this.snapDown === !up) return;
                        this.snapDown = !up;
                    }
                    if (code === 4) this.enterDown = true;
                    if (code === 5 && this.enterDown) {
                        this.enterDown = false;
                        this.adapter.copy = {name: this.name, pid: this.pid, source: this.source,
                            until: GLib.get_monotonic_time() + 5_000_000};
                    }
                    this.signal(code);
                };
                global.display.connectObject('accelerator-activated', (_, id) => send(id, 0),
                    'accelerator-deactivated', (_, id) => send(id, 1), this);
            }
            w.set_type(Meta.WindowType.DOCK);
            // QuestionLayer owns the chat's above state from map to unmap.
            // It must be able to yield even when we matched before map.
            if (!this.chat && !w.is_above()) {
                w.make_above();
                this.raised = true;
            }
            this.signal(1);
            if (this.snap && this.keys.size === 3) this.signal(8);
        } catch (error) {
            console.warn('FlyPin passive mode: ' + error.message);
            this.restore();
        }
    }

    restore() {
        this.source = null;
        global.display.disconnectObject(this);
        for (const id of this.keys.keys()) {
            global.display.ungrab_accelerator(id);
            Main.wm.allowKeybinding(Meta.external_binding_name_for_action(id), Shell.ActionMode.NONE);
        }
        this.keys.clear();
        const w = this.window;
        if (w?.get_window_type() === Meta.WindowType.DOCK) w.set_type(Meta.WindowType.NORMAL);
        if (this.raised && w?.is_above()) w.unmake_above();
        this.raised = false;
        this.signal(0);
    }

    destroy() {
        if (!this.adapter.clients.delete(this)) return;
        if (this.source || this.keys.size) this.restore();
        else if (this.pending) this.signal(0);
        this.pending = null;
        Gio.bus_unwatch_name(this.owner);
        if (this.expire) GLib.Source.remove(this.expire);
        for (const w of this.windows) w.disconnectObject(this);
        this.windows.clear();
    }
}

// Only the caller's two native Wayland windows can be moved. This adapter
// never consumes input, queries screen pixels or receives the stream handle.
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { MonitorLayout } from './scroll.js';

const xml = `<node><interface name="org.flypin.Recording">
  <method name="Available"><arg type="b" direction="out"/></method>
  <method name="Place">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="b" direction="out"/>
  </method>
  <method name="PlaceMonitor">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="b" direction="out"/>
  </method>
  <method name="PlaceControl">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="b" direction="out"/>
  </method>
</interface></node>`;

export class RecordingLayer extends MonitorLayout {
    constructor() {
        super();
        this.object = Gio.DBusExportedObject.wrapJSObject(xml, this);
        this.object.export(Gio.DBus.session, '/org/flypin/Recording');
        this.raised = new Set();
        this.bars = new Set();
        this.positions = new Map();
    }

    Available() {
        return !!this.object && !Main.overview.visible && !Main.sessionMode.isLocked && this.outputs().length > 0;
    }

    PlaceAsync(args, invocation) {
        this.request(args, null, invocation);
    }

    PlaceMonitorAsync([id, x, y, width, height, ...region], invocation) {
        this.request([id, ...region], {x, y, width, height}, invocation);
    }

    PlaceControlAsync([id, x, y, width, height, ...region], invocation) {
        this.request([id, ...region], {x, y, width, height}, invocation, true);
    }

    request(args, screen, invocation, controlsOnly = false) {
        const finish = ok => invocation.return_value(new GLib.Variant('(b)', [ok]));
        if (!this.Available() || !/^[a-f0-9]{32}$/.test(args[0])) {
            finish(false);
            return;
        }
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [invocation.get_sender()]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 500, null, (bus, result) => {
                let ok = false;
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    const index = this.monitor(screen);
                    ok = pid > 0 && index >= 0 && this.Available() && this.place(pid, index, controlsOnly, ...args);
                } catch (error) {
                    console.warn('FlyPin recording placement: ' + error.message);
                }
                finish(ok);
            });
    }

    place(pid, index, controlsOnly, id, x, y, width, height) {
        const clients = global.get_window_actors().map(a => a.meta_window).filter(w =>
            w && w.get_client_type() === Meta.WindowClientType.WAYLAND && w.get_pid() === pid &&
            (!w.is_on_all_workspaces() || w.get_monitor() !== global.display.get_primary_monitor()) &&
            w.located_on_workspace(global.workspace_manager.get_active_workspace()));
        const find = prefix => {
            const matches = clients.filter(w => w.get_wm_class() === prefix + id);
            return matches.length === 1 ? matches[0] : null;
        };
        const ink = find('org.flypin.ink.i');
        const bar = find('org.flypin.controls.i');
        if (!bar || (!controlsOnly && (!ink || ink.get_title() !== '录制标注')) ||
            !['FlyPin · 录屏', 'FlyPin · 快速 MP4'].includes(bar.get_title())) return false;
        const work = bar.get_work_area_for_monitor(index);
        const inside = (a,b,w,h) => a >= work.x && b >= work.y &&
            a+w <= work.x+work.width && b+h <= work.y+work.height;
        const layer = controlsOnly ? null : ink.get_frame_rect();
        const controls = bar.get_frame_rect();
        if (controlsOnly && (controls.width !== 446 || controls.height !== 192)) return false;
        if (width < 2 || height < 2 || (layer && (width !== layer.width || height !== layer.height)) ||
            !inside(x,y,width,height) || controls.width > 446 || controls.height > 192) return false;
        const free = (a,b) => inside(a,b,controls.width,controls.height) &&
            (a >= x+width || a+controls.width <= x || b >= y+height || b+controls.height <= y);
        // A pause remaps the controls as a new Mutter window. Only reuse a
        // position for the authenticated process and this recording, and
        // recheck the current work area and crop before moving anything.
        const key = [pid, id, index, x, y, width, height].join(':');
        const saved = this.positions.get(key);
        if (!this.bars.has(bar) && saved && free(...saved)) {
            bar.move_frame(false, ...saved);
        } else if (!free(controls.x,controls.y)) {
            const right = work.x+work.width-controls.width, bottom = work.y+work.height-controls.height;
            const slot = [[right,bottom],[work.x,bottom],[right,work.y],[work.x,work.y]].find(p => free(...p));
            if (!slot) return false;
            bar.move_frame(false, ...slot);
        }
        if (!this.bars.has(bar)) {
            this.bars.add(bar);
            let last = bar.get_frame_rect();
            bar.connectObject('position-changed', () => {
                last = bar.get_frame_rect();
            }, 'unmanaged', () => {
                this.bars.delete(bar);
                this.positions.delete(key);
                this.positions.set(key, [last.x, last.y]);
                if (this.positions.size > 8)
                    this.positions.delete(this.positions.keys().next().value);
            }, this);
        }
        if (controlsOnly) {
            const shown = bar.get_frame_rect();
            return free(shown.x, shown.y);
        }
        if (layer.x !== x || layer.y !== y) ink.move_frame(false,x,y);
        const placed = ink.get_frame_rect(), shown = bar.get_frame_rect();
        if (placed.x !== x || placed.y !== y || !free(shown.x,shown.y)) return false;
        for (const window of [ink,bar]) {
            if (window.is_above()) continue;
            window.make_above();
            if (this.raised.has(window)) continue;
            this.raised.add(window);
            window.connectObject('unmanaged', () => this.raised.delete(window), this);
        }
        return true;
    }

    destroy() {
        this.object.unexport();
        this.object = null;
        for (const window of this.raised) {
            window.disconnectObject(this);
            if (window.is_above()) window.unmake_above();
        }
        this.raised.clear();
        for (const bar of this.bars) bar.disconnectObject(this);
        this.bars.clear();
        this.positions.clear();
    }
}

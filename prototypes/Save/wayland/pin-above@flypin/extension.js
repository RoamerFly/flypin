import { FullscreenLayer } from './fullscreen.js';
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Meta from 'gi://Meta';
import { RecordingLayer } from './recording.js';
import { ScrollLayer } from './scroll.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

// An above window covering a new selector can prevent Mutter from giving
// that selector its keyboard. Yield only to this chat's own capture window.
class QuestionLayer {
    constructor() {
        this.chats = new Map();
        this.selectors = new Set();
        global.display.connectObject('window-created', (_, w) => this.watchSelector(w), this);
        global.window_manager.connectObject('map', (_, actor) => this.watchChat(actor.meta_window), this);
        const windows = global.get_window_actors().map(a => a.meta_window);
        for (const w of windows) this.watchChat(w);
        for (const w of windows) this.watchSelector(w);
    }

    watchChat(w) {
        if (w?.get_wm_class() !== 'org.flypin.question' ||
            w.get_title() !== 'FlyPin · 截图问答' || w.get_pid() <= 0 || this.chats.has(w)) return;
        this.chats.set(w, false);
        w.connectObject('unmanaged', () => this.chats.delete(w), this);
        this.sync(w);
    }

    watchSelector(w) {
        if (!w || this.chats.has(w) || this.selectors.has(w) ||
            ![...this.chats.keys()].some(chat => chat.get_pid() === w.get_pid())) return;
        this.selectors.add(w);
        const update = () => {
            for (const chat of this.chats.keys())
                if (chat.get_pid() === w.get_pid()) this.sync(chat);
        };
        // Wayland clients can supply the title after window-created.
        w.connectObject('notify::title', update, 'unmanaged', () => {
            this.selectors.delete(w);
            update();
        }, this);
        update();
    }

    sync(chat) {
        const selecting = [...this.selectors].some(w => w.get_pid() === chat.get_pid() &&
            /^选择截图区域( · 第 [0-9]+ 层)?$/.test(w.get_title() ?? ''));
        if (!selecting && !chat.is_above()) {
            chat.make_above();
            this.chats.set(chat, true);
        } else if (selecting && this.chats.get(chat)) {
            if (chat.is_above()) chat.unmake_above();
            this.chats.set(chat, false);
        }
    }

    destroy() {
        global.display.disconnectObject(this);
        global.window_manager.disconnectObject(this);
        for (const w of this.selectors) w.disconnectObject(this);
        for (const [chat, raised] of this.chats) {
            chat.disconnectObject(this);
            if (raised && chat.is_above()) chat.unmake_above();
        }
        this.chats.clear();
        this.selectors.clear();
    }
}

export default class PinAbove extends Extension {
    _placeBatchPin(window, firstId, index) {
        const pid = window.get_pid();
        if (pid <= 0) return;
        let checks = 0;
        const place = () => {
            const first = [...this._pins.keys()].find(w => w !== window && w.get_pid() === pid &&
                w.get_title()?.replace(/ · 不置顶$/, '') === 'FlyPin 贴图 · ' + firstId);
            const rect = window.get_frame_rect();
            const anchor = first?.get_frame_rect();
            // Mapping order and image decode order can differ.
            if ((!anchor?.width || !rect.width) && ++checks < 20) return GLib.SOURCE_CONTINUE;
            this._batchTimers.delete(window);
            if (!anchor?.width || !rect.width || first.get_workspace() !== window.get_workspace() ||
                first.get_monitor() !== window.get_monitor()) return GLib.SOURCE_REMOVE;
            const area = first.get_work_area_for_monitor(first.get_monitor());
            const offset = index % 8 * 28;
            const x = Math.max(area.x, Math.min(anchor.x + offset, area.x + area.width - rect.width));
            const y = Math.max(area.y, Math.min(anchor.y + offset, area.y + area.height - rect.height));
            window.move_frame(false, x, y);
            return GLib.SOURCE_REMOVE;
        };
        if (place() === GLib.SOURCE_CONTINUE)
            this._batchTimers.set(window, GLib.timeout_add(GLib.PRIORITY_DEFAULT, 40, place));
    }

    NudgeAsync([id,dx,dy], invocation) {
        this._movePin(id, dx, dy, invocation, false);
    }

    PlaceAsync([id,x,y], invocation) {
        this._movePin(id, x, y, invocation, true);
    }

    PlaceDoubleAsync([id,x,y], invocation) {
        this._movePin(id, x, y, invocation, true, false, 2);
    }

    PlaceFractionAsync([id,x,y,quarters], invocation) {
        if (![5,6,7].includes(quarters)) {
            invocation.return_value(new GLib.Variant('(b)', [false]));
            return;
        }
        this._movePin(id, x, y, invocation, true, false, quarters/4);
    }

    AnchorAsync([id,dx,dy], invocation) {
        this._movePin(id, dx, dy, invocation, false, true);
    }

    AnchorFractionAsync([id,dx,dy,quarters], invocation) {
        if (quarters !== 5 && quarters !== 7) {
            invocation.return_value(new GLib.Variant('(b)', [false]));
            return;
        }
        this._movePin(id, dx, dy, invocation, false, true, quarters/4);
    }

    _movePin(id, dx, dy, invocation, absolute, anchor = false, raster = 1) {
        const finish = ok => invocation.return_value(new GLib.Variant('(b)', [ok]));
        const pin = global.display.focus_window;
        if (!this._pins.has(pin) || !/^[a-f0-9]{12}$/.test(id) || (!absolute && !anchor && Math.abs(dx)+Math.abs(dy) !== 1) ||
            pin.get_client_type() !== Meta.WindowClientType.WAYLAND ||
            !pin.get_title()?.startsWith('FlyPin 贴图 · ' + id)) {
            finish(false);
            return;
        }
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [invocation.get_sender()]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 500, null, (bus, result) => {
                let moved = false;
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    if (pid > 0 && this._pinBus && this._pins.has(pin) && global.display.focus_window === pin &&
                        pin.get_pid() === pid && pin.get_title()?.startsWith('FlyPin 贴图 · ' + id)) {
                        const rect = pin.get_frame_rect();
                        const x = absolute ? dx : rect.x+dx;
                        const y = absolute ? dy : rect.y+dy;
                        // The transparent glow may extend beyond a display.
                        // Only accept an unambiguous target for the visible image.
                        const displays = Array.from({length: global.display.get_n_monitors()},
                            (_, i) => pin.get_work_area_for_monitor(i));
                        // A selected image may span adjacent work areas. Require
                        // full coverage and a Shell raster matching
                        // the current outputs when placing from a screenshot.
                        // Grip deltas are already in compositor coordinates.
                        const covered = () => {
                            const scales = displays.map((_, i) => global.display.get_monitor_scale(i));
                            if ((absolute && Math.max(...scales) !== raster) || scales.some(s => ![1,1.25,1.5,1.75,2].includes(s)))
                                return false;
                            const inset = raster===1.25 || raster===1.75 ? 12 : 10;
                            const parts = [];
                            let area = 0;
                            for (const a of displays) {
                                const l = Math.max(x+inset, a.x);
                                const t = Math.max(y+inset, a.y);
                                const r = Math.min(x+rect.width-inset, a.x+a.width);
                                const b = Math.min(y+rect.height-inset, a.y+a.height);
                                if (l >= r || t >= b) continue;
                                if (parts.some(p => p.l < r && p.r > l && p.t < b && p.b > t))
                                    return false;
                                parts.push({l,t,r,b});
                                area += (r-l)*(b-t);
                            }
                            return area > 0 && area === (rect.width-2*inset)*(rect.height-2*inset);
                        };
                        if ((!absolute && !anchor) || covered()) {
                            // These requests follow an explicit selection, grip or
                            // arrow gesture. An automatic placement is clamped at
                            // the glow, shifting the actual image away from the edge.
                            pin.move_frame(true, x, y);
                            moved = true;
                        }
                    }
                } catch (error) { console.warn('FlyPin nudge: ' + error.message); }
                finish(moved);
            });
    }

    enable() {
        this._pins = new Map();
        this._positions = new Map();
        this._batchTimers = new Map();
        const apply = (window, newlyMapped = false) => {
            if (!window || window.get_wm_class() !== 'org.flypin.pin' ||
                this._pins.has(window)) return;
            const pattern = /^(FlyPin 贴图 · [a-f0-9]{12})(?: · ([a-f0-9]{12})\/([1-9]|1[0-9]))?( · 不置顶)?$/;
            const match = pattern.exec(window.get_title() ?? '');
            if (!match) return;
            let raised = false;
            const sync = () => {
                const current = pattern.exec(window.get_title() ?? '');
                const requested = current && current[1] === match[1] && !current[4];
                if (requested && !window.is_above()) {
                    window.make_above();
                    raised = true;
                } else if (!requested && raised) {
                    if (window.is_above()) window.unmake_above();
                    raised = false;
                }
            };
            this._pins.set(window, () => raised);
            window.connectObject('notify::title', sync, this);
            sync();
            const key = window.get_pid() + '/' + match[1];
            const saved = this._positions.get(key);
            if (saved) {
                GLib.Source.remove(saved.expiry);
                this._positions.delete(key);
                window.move_frame(false, saved.x, saved.y);
            } else if (newlyMapped && match[2]) {
                this._placeBatchPin(window, match[2], Number(match[3]));
            }
            let rect = window.get_frame_rect();
            window.connectObject('position-changed', () => {
                rect = window.get_frame_rect();
            }, this);
            window.connectObject('unmanaged', () => {
                this._pins.delete(window);
                const pending = this._batchTimers.get(window);
                if (pending) GLib.Source.remove(pending);
                this._batchTimers.delete(window);
                // Mutter recreates the surface on input-region changes.
                // Retain only this process/pin pair for a short handoff.
                const previous = this._positions.get(key);
                if (previous) GLib.Source.remove(previous.expiry);
                const expiry = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 1500, () => {
                    this._positions.delete(key);
                    return GLib.SOURCE_REMOVE;
                });
                this._positions.set(key, { x: rect.x, y: rect.y, expiry });
            }, this);
        };
        this._mapping = global.window_manager.connect('map', (_, actor) => apply(actor.meta_window, true));
        for (const actor of global.get_window_actors()) apply(actor.meta_window);
        this._pinBus = Gio.DBusExportedObject.wrapJSObject(`<node><interface name="org.flypin.Pin">
            <method name="Anchor"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <method name="AnchorFraction"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <method name="Place"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <method name="PlaceFraction"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <method name="PlaceDouble"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            <method name="Nudge"><arg type="s" direction="in"/><arg type="i" direction="in"/>
                <arg type="i" direction="in"/><arg type="b" direction="out"/></method>
            </interface></node>`, this);
        this._pinBus.export(Gio.DBus.session, '/org/flypin/Pin');
        this._fullscreen = new FullscreenLayer();
        this._questionLayer = new QuestionLayer();
        this._recording = new RecordingLayer();
        this._scroll = new ScrollLayer();
    }

    disable() {
        this._pinBus?.unexport();
        this._pinBus = null;
        this._recording?.destroy();
        this._scroll?.destroy();
        this._fullscreen.destroy();
        this._questionLayer.destroy();
        global.window_manager.disconnect(this._mapping);
        for (const [window, raised] of this._pins) {
            window.disconnectObject(this);
            if (raised() && window.is_above()) window.unmake_above();
        }
        this._pins.clear();
        for (const timer of this._batchTimers.values()) GLib.Source.remove(timer);
        this._batchTimers.clear();
        for (const saved of this._positions.values()) GLib.Source.remove(saved.expiry);
        this._positions.clear();
    }
}

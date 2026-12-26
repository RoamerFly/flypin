import GLib from 'gi://GLib';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class PinAbove extends Extension {
    enable() {
        this._raised = new Set();
        this._positions = new Map();
        const apply = window => {
            if (!window || window.get_wm_class() !== 'org.flypin.pin' ||
                window.is_above() || this._raised.has(window)) return;
            window.make_above();
            this._raised.add(window);
            const title = window.get_title() ?? '';
            const key = /^FlyPin 贴图 · [a-f0-9]{12}$/.test(title) ? window.get_pid() + '/' + title : null;
            const saved = this._positions.get(key);
            if (saved) {
                GLib.Source.remove(saved.expiry);
                this._positions.delete(key);
                window.move_frame(false, saved.x, saved.y);
            }
            let rect = window.get_frame_rect();
            window.connectObject('position-changed', () => {
                rect = window.get_frame_rect();
            }, this);
            window.connectObject('unmanaged', () => {
                this._raised.delete(window);
                if (!key) return;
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
        this._mapping = global.window_manager.connect('map', (_, actor) => apply(actor.meta_window));
        for (const actor of global.get_window_actors()) apply(actor.meta_window);
    }

    disable() {
        global.window_manager.disconnect(this._mapping);
        for (const window of this._raised) {
            window.disconnectObject(this);
            if (window.is_above()) window.unmake_above();
        }
        this._raised.clear();
        for (const saved of this._positions.values()) GLib.Source.remove(saved.expiry);
        this._positions.clear();
    }
}

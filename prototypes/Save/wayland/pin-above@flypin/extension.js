import GLib from 'gi://GLib';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class PinAbove extends Extension {
    enable() {
        this._pins = new Map();
        this._positions = new Map();
        const apply = window => {
            if (!window || window.get_wm_class() !== 'org.flypin.pin' ||
                this._pins.has(window)) return;
            const pattern = /^(FlyPin 贴图 · [a-f0-9]{12})( · 不置顶)?$/;
            const match = pattern.exec(window.get_title() ?? '');
            if (!match) return;
            let raised = false;
            const sync = () => {
                const current = pattern.exec(window.get_title() ?? '');
                const requested = current && current[1] === match[1] && !current[2];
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
            }
            let rect = window.get_frame_rect();
            window.connectObject('position-changed', () => {
                rect = window.get_frame_rect();
            }, this);
            window.connectObject('unmanaged', () => {
                this._pins.delete(window);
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
        for (const [window, raised] of this._pins) {
            window.disconnectObject(this);
            if (raised() && window.is_above()) window.unmake_above();
        }
        this._pins.clear();
        for (const saved of this._positions.values()) GLib.Source.remove(saved.expiry);
        this._positions.clear();
    }
}

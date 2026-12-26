import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class PinAbove extends Extension {
    enable() {
        this._raised = new Set();
        const apply = window => {
            if (!window || window.get_wm_class() !== 'org.flypin.pin' ||
                window.is_above() || this._raised.has(window)) return;
            window.make_above();
            this._raised.add(window);
            window.connectObject('unmanaged', () => this._raised.delete(window), this);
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
    }
}

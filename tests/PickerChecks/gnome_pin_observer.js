// Test-only GNOME extension. Move the ordinary *fixture* into overlap,
// then independently query Mutter's current stacking order.
import GLib from 'gi://GLib';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class Observer extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted') return;
        const parent = GLib.path_get_dirname(root);
        let previous = '', log = '', moved = null;
        GLib.file_set_contents(parent + '/ready', 'ready');
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 70, () => {
            if (!GLib.file_test(root + '/expect', GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const request = new TextDecoder().decode(GLib.file_get_contents(root + '/expect')[1]).trim();
            const windows = global.get_window_actors().map(a=>a.meta_window);
            const pin = windows.find(w=>w.get_title()?.startsWith('FlyPin 贴图 · '));
            const other = windows.find(w=>w.get_title()==='FlyPin overlap fixture');
            if (!pin || !other || pin.get_pid() !== other.get_pid()) return GLib.SOURCE_CONTINUE;
            const a = pin.get_frame_rect();
            const b = other.get_frame_rect();
            if (moved !== other) {
                moved = other;
                other.move_frame(false, a.x+20, a.y+20);
                other.activate(global.get_current_time());
                return GLib.SOURCE_CONTINUE;
            }
            const overlap = Math.min(a.x+a.width,b.x+b.width)-Math.max(a.x,b.x)>40 &&
                Math.min(a.y+a.height,b.y+b.height)-Math.max(a.y,b.y)>40;
            const top = global.display.sort_windows_by_stacking([pin,other])[1] === pin;
            const key = request+' '+(top?'pin':'other');
            const info = key+' class='+pin.get_wm_class()+' above='+pin.is_above()+
                ' active='+(global.display.focus_window===other)+' overlap='+overlap;
            if (info !== previous) {
                previous=info;
                log+=info+'\n';
                GLib.file_set_contents(parent+'/order.txt',log);
            }
            if (overlap && global.display.focus_window===other && top===pin.is_above() && !other.is_above())
                GLib.file_set_contents(root+'/layer',key);
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() { if (this.timer) GLib.Source.remove(this.timer); }
}

import GLib from 'gi://GLib';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

// Map GTK's window-relative accessibles to the private virtual monitor.
export default class CastGeometry extends Extension {
    enable() {
        const home = GLib.get_home_dir();
        if (GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS') !== 'true' || GLib.getenv('DISPLAY') ||
            home !== GLib.getenv('XDG_RUNTIME_DIR') || GLib.path_get_dirname(home) !== GLib.getenv('RUNNER_TEMP') ||
            !GLib.path_get_basename(home).startsWith('flypin-weston-')) return;
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 40, () => {
            const w = global.display.focus_window;
            if (w) {
                const r = w.get_buffer_rect();
                GLib.file_set_contents(home + '/focus.json',
                    JSON.stringify([w.get_pid(), r.x, r.y, r.width, r.height]));
            } else GLib.file_set_contents(home + '/focus.json', '[]');
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
    }
}

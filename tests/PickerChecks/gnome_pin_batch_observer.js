// Observe compositor geometry only. Never reposition, raise or focus pins.
import GLib from 'gi://GLib';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class BatchObserver extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted') return;
        const parent = GLib.path_get_dirname(root);
        let previous = '', stable = 0, log = '';
        GLib.file_set_contents(parent + '/ready', 'ready');
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 80, () => {
            if (!GLib.file_test(root + '/expect', GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const request = JSON.parse(new TextDecoder().decode(GLib.file_get_contents(root + '/expect')[1]));
            if (!['tray', 'workbench'].includes(request.route)) return GLib.SOURCE_CONTINUE;
            const answer = root + '/offset-' + request.route;
            if (GLib.file_test(answer, GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const pins = global.get_window_actors().map(a => a.meta_window)
                .filter(w => w.get_pid() === request.pid && w.get_wm_class() === 'org.flypin.pin');
            const first = pins.find(w => w.get_title() === request.a);
            const second = pins.find(w => w.get_title() === request.b);
            if (!first || !second || first === second || pins.length !== 2) return GLib.SOURCE_CONTINUE;
            const a = first.get_frame_rect(), b = second.get_frame_rect();
            const measured = (b.x - a.x) + ',' + (b.y - a.y);
            const both = first.is_above() && second.is_above() && first.showing_on_its_workspace() &&
                second.showing_on_its_workspace() && first.get_workspace() === second.get_workspace() &&
                Math.min(a.width,a.height,b.width,b.height) > 0;
            const detail = request.route + ' first=' + a.x + ',' + a.y + ' second=' + b.x + ',' + b.y +
                ' delta=' + measured + ' visible-above=' + both;
            if (detail !== previous) {
                stable = 0;
                previous = detail;
                log += detail + '\n';
                GLib.file_set_contents(parent + '/order.txt', log);
            }
            if (both && measured === '28,28' && ++stable >= 4) GLib.file_set_contents(answer, measured);
            return GLib.SOURCE_CONTINUE;
        });
    }

    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
    }
}

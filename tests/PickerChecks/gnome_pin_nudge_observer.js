// Hosted fixture only. Observe Mutter, never move or activate a client.
import GLib from 'gi://GLib';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class NudgeObserver extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            !['nudge','grip','second'].includes(GLib.getenv('FLYPIN_GNOME_PIN_CASE'))) return;
        const parent = GLib.path_get_dirname(root);
        let serial = 0, previous = '', log = '', target = null;
        let ready=false;
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 60, () => {
            if (Main.layoutManager._startingUp) return GLib.SOURCE_CONTINUE;
            if (Main.overview.visible) { Main.overview.hide(); return GLib.SOURCE_CONTINUE; }
            if (!ready) { GLib.file_set_contents(parent + '/ready','ready'); ready=true; }
            if (!GLib.file_test(root + '/expect', GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const request = JSON.parse(new TextDecoder().decode(GLib.file_get_contents(root + '/expect')[1]));
            const pins = global.get_window_actors().map(a=>a.meta_window)
                .filter(w=>w.get_pid() === request.pid && w.get_wm_class() === 'org.flypin.pin');
            if (pins.length !== 1 || pins[0].get_title() !== request.title) return GLib.SOURCE_CONTINUE;
            const pin = pins[0];
            target ??= pin;
            const r = pin.get_frame_rect();
            const active = Number(pin === target && global.display.focus_window === pin &&
                pin.showing_on_its_workspace() && pin.is_above());
            if (GLib.getenv('FLYPIN_GNOME_PIN_CASE') === 'second') {
                if (global.display.get_n_monitors() !== 2) return GLib.SOURCE_CONTINUE;
                const screen = global.display.get_monitor_geometry(1-global.display.get_primary_monitor());
                GLib.file_set_contents(root+'/goal',[screen.x+screen.width-354,screen.y+170,360,230].join(' '));
            }
            const detail = [active, r.x, r.y, r.width, r.height].join(' ');
            if (detail !== previous) {
                previous = detail;
                log += detail + ' focus='+(global.display.focus_window===pin)+' top='+pin.is_above()+' showing='+pin.showing_on_its_workspace()+'\n';
                GLib.file_set_contents(parent + '/order.txt', log);
            }
            if (active || serial > 0) GLib.file_set_contents(root + '/rect', (++serial) + ' ' + detail);
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() { if (this.timer) GLib.Source.remove(this.timer); }
}

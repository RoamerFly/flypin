// Hosted nested GNOME only. Observe native focus and stacking independently
// of the app. Never raise, activate, resize or move a client window.
import GLib from 'gi://GLib';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class CaptureObserver extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_CAPTURE_OBSERVER');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted') return;
        let log = '', previous = '', ready = false;
        const observe = () => {
            const windows = global.get_window_actors().map(a => a.meta_window);
            const page = windows.find(w => ['FlyPin isolated input receiver', 'FlyPin GTK document'].includes(w.get_title()));
            const chat = windows.find(w => w.get_title() === 'FlyPin · 截图问答');
            const picker = windows.find(w => w.get_title() === '选择截图区域');
            const current = global.display.focus_window;
            const focus = !current ? 'none' : current === page ? 'page' : current === chat ? 'chat'
                : current === picker ? 'picker' : 'other';
            let state = 'focus=' + focus + ' page=' + (!page ? '-' : page.is_fullscreen() ? 'full' : 'normal');
            if (page && chat) {
                const order = global.display.sort_windows_by_stacking([page, chat]);
                const a = page.get_frame_rect(), b = chat.get_frame_rect();
                const overlap = Math.min(a.x+a.width,b.x+b.width)-Math.max(a.x,b.x)>40 &&
                    Math.min(a.y+a.height,b.y+b.height)-Math.max(a.y,b.y)>40;
                state += ' id=' + (chat.get_wm_class()==='org.flypin.question') +
                    ' above=' + chat.is_above() + ' top=' + (order[1] === chat) + ' overlap=' + overlap;
            }
            if (picker) state += ' selector';
            if (state !== previous) {
                previous = state;
                log += state + '\n';
                GLib.file_set_contents(root + '/shell-state.txt', log);
            }
        };
        global.display.connectObject('notify::focus-window', observe, this);
        this._timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 60, () => {
            if (!ready) {
                if (Main.layoutManager._startingUp) return GLib.SOURCE_CONTINUE;
                if (Main.overview.visible) {
                    Main.overview.hide();
                    return GLib.SOURCE_CONTINUE;
                }
                GLib.file_set_contents(root + '/shell-ready', 'ready');
                ready = true;
            }
            observe();
            return GLib.SOURCE_CONTINUE;
        });
    }

    disable() {
        global.display.disconnectObject(this);
        if (this._timer) GLib.Source.remove(this._timer);
    }
}

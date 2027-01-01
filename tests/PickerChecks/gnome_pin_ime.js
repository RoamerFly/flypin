// Test-only input driver for the isolated GNOME Shell, never a login extension.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import * as Keyboard from 'resource:///org/gnome/shell/ui/status/keyboard.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

const keys = new Map([
    ['left-click', []], ['right-click', []],
    ['ctrl+v', [Clutter.KEY_Control_L, Clutter.KEY_v]],
    ['ctrl+s', [Clutter.KEY_Control_L, Clutter.KEY_s]],
    ['space', [Clutter.KEY_space]], ['Escape', [Clutter.KEY_Escape]],
    ['End', [Clutter.KEY_End]], ['Return', [Clutter.KEY_Return]],
    ['n', [Clutter.KEY_n]], ['i', [Clutter.KEY_i]], ['h', [Clutter.KEY_h]],
    ['a', [Clutter.KEY_a]], ['o', [Clutter.KEY_o]],
]);

export default class ImeObserver extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS') !== 'true' || GLib.getenv('FLYPIN_GNOME_PIN_CASE') !== 'ime' ||
            GLib.getenv('GSETTINGS_BACKEND') !== 'memory' || GLib.getenv('WAYLAND_DISPLAY') === 'wayland-0') return;
        const parent = GLib.path_get_dirname(root);
        const request = root + '/ime-request';
        const done = root + '/ime-done';
        const log = [];
        function record(message) {
            if (log.at(-1) === message) return;
            log.push(message);
            GLib.file_set_contents(parent + '/order.txt', log.join('\n') + '\n');
        }
        const manager = Keyboard.getInputSourceManager();
        const seat = global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
            ?? Clutter.get_default_backend().get_default_seat();
        const pointer = seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        let button = 0;
        const keyboard = seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        const sent = new Set();
        let ready = false, current = null, target = null, index = 0;
        let pressed = [], activated = 0, stable = 0;
        this.release = () => {
            let now = GLib.get_monotonic_time();
            if (button) {
                pointer.notify_button(now++, button, Clutter.ButtonState.RELEASED);
                button = 0;
            }
            while (pressed.length) keyboard.notify_keyval(now++, pressed.pop(), Clutter.KeyState.RELEASED);
        };
        const tick = () => {
            // Return may have closed the dialog between key down and key up.
            // Always release even when the next window belongs to another PID.
            if (pressed.length || button) {
                this.release();
                if (++index === current.keys.length) {
                    record('done ' + current.seq + ' count=' + index);
                    sent.add(current.seq);
                    GLib.file_set_contents(done, String(current.seq));
                    current = target = null;
                }
                return;
            }
            if (Main.layoutManager._startingUp) return;
            if (Main.overview.visible) { Main.overview.hide(); return; }
            if (global.display.get_n_monitors() !== 2 || global.display.get_primary_monitor() !== 0) return;
            const sources = Object.values(manager.inputSources ?? {});
            const pinyin = sources.find(s => s.type === 'ibus' && s.id === 'libpinyin');
            const active = manager.currentSource;
            if (!pinyin || active?.type !== 'ibus' || active.id !== 'libpinyin') {
                stable = 0;
                record('sources=' + sources.map(s => s.type + '/' + s.id).join(',') +
                    ' selected=' + (active?.id ?? 'none'));
                const now = GLib.get_monotonic_time();
                if (pinyin && now - activated > 1000000) {
                    activated = now;
                    pinyin.activate(false);
                }
                return;
            }
            if (++stable < 7) return;
            if (!ready) {
                record('ready ibus/libpinyin');
                GLib.file_set_contents(parent + '/ready', 'ok');
                ready = true;
            }
            const focus = global.display.focus_window;
            if (!current) {
                if (!GLib.file_test(request, GLib.FileTest.EXISTS)) return;
                let next;
                try {
                    next = JSON.parse(new TextDecoder().decode(GLib.file_get_contents(request)[1]));
                } catch (_) { return; } // A write may still be in progress.
                if (sent.has(next.seq)) return;
                if (!Number.isSafeInteger(next.seq) || !Number.isSafeInteger(next.pid) || next.pid <= 0 ||
                    !Array.isArray(next.keys) || !next.keys.length || next.keys.length > 32 ||
                    next.keys.some(k => !keys.has(k))) throw new Error('Unexpected test input request');
                if (next.title && next.keys[0].endsWith('-click') &&
                    (focus?.get_pid() !== next.pid || focus?.get_title() !== next.title)) {
                    const wanted = global.get_window_actors().map(a=>a.meta_window).find(w=>
                        w?.get_pid()===next.pid && w.get_title()===next.title && w.showing_on_its_workspace());
                    record('activate ' + next.title + ' found=' + Boolean(wanted));
                    if (wanted) Main.activateWindow(wanted);
                    return;
                }
                if (!focus || focus.get_pid() !== next.pid || !focus.showing_on_its_workspace()) {
                    record('await focus ' + next.seq + ' expected=' + next.pid + ' actual=' + focus?.get_pid());
                    return;
                }
                current = next;
                target = focus;
                index = 0;
                record('seq=' + current.seq + ' pid=' + current.pid + ' window=' + focus.get_title() +
                    ' keys=' + current.keys.join(',') + ' ibus=' + active.id);
            }
            if (focus !== target || focus.get_pid() !== current.pid || !focus.showing_on_its_workspace())
                throw new Error('Lost focus during request ' + current.seq + ' index=' + index);
            let now = GLib.get_monotonic_time();
            const action = current.keys[index];
            if (action.endsWith('-click')) {
                const r = focus.get_frame_rect();
                const position = [r.x,r.y,r.width,r.height].join(',');
                if (current.position!==position) {
                    current.position=position;
                    current.since=now;
                    current.moved=false;
                }
                if (now-current.since<410000) return;
                if (!current.moved) {
                    const x = r.x + current.x, y = r.y + r.height - current.height + current.y;
                    record('frame=' + [r.x,r.y,r.width,r.height] + ' client=' +
                        [current.width,current.height] + ' at=' + [x,y]);
                    if (!Number.isSafeInteger(x) || !Number.isSafeInteger(y) ||
                        x<r.x || y<r.y || x>=r.x+r.width || y>=r.y+r.height) throw new Error('outside field window');
                    if (!current.approached) {
                        pointer.notify_absolute_motion(now,x+5,y-4);
                        current.approached=true;
                        return;
                    }
                    pointer.notify_absolute_motion(now,x,y);
                    current.moved = true;
                    return;
                }
                const actor = global.stage.get_actor_at_pos(Clutter.PickMode.REACTIVE,...global.get_pointer().slice(0,2));
                record('pointer=' + global.get_pointer().slice(0,2) + ' actor=' + actor?.constructor?.name);
                button = action==='right-click'?3:1;
                pointer.notify_button(now,button,Clutter.ButtonState.PRESSED);
                return;
            }
            for (const key of keys.get(action)) {
                keyboard.notify_keyval(now++, key, Clutter.KeyState.PRESSED);
                pressed.push(key);
            }
        };
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 50, () => {
            try { tick(); }
            catch (error) {
                this.release();
                record('error ' + error.message);
                console.error('FlyPin IME ' + error.message);
                this.timer = null;
                return GLib.SOURCE_REMOVE;
            }
            return GLib.SOURCE_CONTINUE;
        });
    }

    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
        this.timer = null;
        this.release?.();
        this.release = null;
    }
}

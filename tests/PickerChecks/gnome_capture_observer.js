// Hosted headless GNOME only. Use Mutter's virtual seat, never direct
// widget events. Do not raise, activate, resize or move any client.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Meta from 'gi://Meta';
import Shell from 'gi://Shell';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class CaptureObserver extends Extension {
    async _drive(command) {
        const [op, a, b] = command;
        const now = GLib.get_monotonic_time();
        if (op === 'move' && a >= 0 && b >= 0 && ((a < 1600 && b < 1000) ||
            (this._secondary && a>=1600 && a<2880 && b<720))) {
            this._pointer.notify_absolute_motion(now, a, b);
        } else if (op === 'button') {
            this._pointer.notify_button(now, 1, a ? Clutter.ButtonState.PRESSED : Clutter.ButtonState.RELEASED);
        } else if (op === 'wheel' && [4,5,6,7].includes(a)) {
            // Mutter's nested X11 backend converts these into UNKNOWN axis
            // events, which it then discards for Wayland clients. Use a real
            // virtual wheel on the private native backend instead.
            this._pointer.notify_discrete_scroll(now, [Clutter.ScrollDirection.UP, Clutter.ScrollDirection.DOWN,
                Clutter.ScrollDirection.LEFT, Clutter.ScrollDirection.RIGHT][a-4], Clutter.ScrollSource.WHEEL);
        } else if (op === 'key' && (['F1','F6','F11','Escape','Home','Return','z'].includes(a) ||
            (this._confirm && a==='Right') || (a==='F2' && GLib.getenv('FLYPIN_FOCUS_SNAP')==='1'))) {
            this._keyboard.notify_keyval(now, Clutter['KEY_' + a],
                b ? Clutter.KeyState.PRESSED : Clutter.KeyState.RELEASED);
        } else if (op === 'screen') {
            const file = Gio.File.new_for_path(GLib.get_home_dir() + '/weston-frame.png');
            const stream = file.replace(null, false, Gio.FileCreateFlags.PRIVATE, null);
            try {
                const shot = new Shell.Screenshot();
                await shot.screenshot(false, stream);
                if (GLib.getenv('FLYPIN_GNOME_MIXED_CAST') === '1') {
                    const right = Gio.File.new_for_path(GLib.get_home_dir() + '/native-right.png');
                    const native = right.replace(null, false, Gio.FileCreateFlags.PRIVATE, null);
                    try {
                        await new Shell.Screenshot().screenshot_area(1600, 0, 1280, 720, native);
                    } finally {
                        native.close(null);
                    }
                }
            } finally {
                stream.close(null);
            }
        } else {
            throw new Error('Unsupported command');
        }
    }

    enable() {
        const root = GLib.getenv('FLYPIN_CAPTURE_OBSERVER');
        const home = GLib.get_home_dir();
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS') !== 'true' || GLib.getenv('DISPLAY') ||
            home !== GLib.getenv('XDG_RUNTIME_DIR') || GLib.path_get_dirname(home) !== GLib.getenv('RUNNER_TEMP') ||
            !GLib.path_get_basename(home).startsWith('flypin-weston-')) return;
        const seat = global.backend?.get_default_seat?.()
            ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
            ?? Clutter.get_default_backend().get_default_seat();
        this._pointer = seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        this._keyboard = seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        let log = '', previous = '', ready = false;
        this._confirm = GLib.path_get_basename(root)==='scroll-mask-secondary-confirm';
        this._secondary = this._confirm || ['scroll-mask-secondary','scroll-mask-secondary-compact','scroll-mask-secondary-unplug','scroll-mask-secondary-direct']
            .includes(GLib.path_get_basename(root));
        const resident = GLib.path_get_basename(root).startsWith('resident-');
        const chrome = GLib.getenv('FLYPIN_SNAP_CHROME') === '1';
        if (chrome || GLib.path_get_basename(root) === 'resident-conflict') {
            // Private Shell only: emulate another desktop command owning F1.
            this._taken = global.display.grab_accelerator('F1', Meta.KeyBindingFlags.IGNORE_AUTOREPEAT);
            if (!this._taken) throw new Error('could not reserve F1');
            Main.wm.allowKeybinding(Meta.external_binding_name_for_action(this._taken), Shell.ActionMode.NORMAL);
            let hits = 0;
            global.display.connectObject('accelerator-activated', (_, id) => {
                if (id === this._taken) GLib.file_set_contents(root + '/owner-hits', String(++hits));
            }, this);
        }
        const inline = ['record-gnome-ink','scroll-mask-record-gnome-ink-live'].includes(GLib.path_get_basename(root));
        const secondaryInk = inline && GLib.getenv('FLYPIN_GNOME_INK_SECONDARY')==='1';
        if (secondaryInk) this._secondary=true;
        let owner = null;
        const observe = () => {
            const windows = global.get_window_actors().map(a => a.meta_window);
            const page = chrome ? windows.find(w => w.get_client_type() === Meta.WindowClientType.WAYLAND &&
                w.get_title()?.startsWith('FlyPinPage-')) : windows.find(w => ['FlyPin isolated input receiver', 'FlyPin GTK document'].includes(w.get_title()));
            const chat = windows.find(w => w.get_title() === 'FlyPin · 截图问答');
            const picker = windows.find(w => w.get_title() === '选择截图区域');
            const current = global.display.focus_window;
            const focus = !current ? 'none' : current === page ? 'page' : current === chat ? 'chat'
                : current === picker ? 'picker' : 'other';
            let state = 'focus=' + focus + ' page=' + (!page ? '-' : page.is_fullscreen() ? 'full' : 'normal');
            if (chrome && page) state += ' pid=' + page.get_pid() + ' doc=' + page.get_title().split(' ')[0];
            if (page && chat) {
                const order = global.display.sort_windows_by_stacking([page, chat]);
                const a = page.get_frame_rect(), b = chat.get_frame_rect();
                const overlap = Math.min(a.x+a.width,b.x+b.width)-Math.max(a.x,b.x)>40 &&
                    Math.min(a.y+a.height,b.y+b.height)-Math.max(a.y,b.y)>40;
                state += ' id=' + (chat.get_wm_class()==='org.flypin.question') +
                    ' above=' + chat.is_above() + ' top=' + (order[1] === chat) + ' overlap=' + overlap;
            }
            if (GLib.getenv('FLYPIN_CHECK_PASSIVE') === '1') {
                state += ' mode=' + Main.actionMode + ' overview=' + Main.overview.visible;
                if (chat) state += ' chatRole=' + chat.get_window_type();
                if (picker) state += ' pickerRole=' + picker.get_window_type() + ' above=' + picker.is_above() +
                    ' appId=' + (picker.get_wm_class() === 'org.flypin.selector') + ' full=' + picker.is_fullscreen();
            }
            if (picker) state += ' selector';
            if (inline) {
                const visible = windows.filter(w => w?.showing_on_its_workspace() && w.get_frame_rect().width > 0);
                const bar = visible.find(w => w.get_title() === 'FlyPin · 快速 MP4');
                const board = visible.find(w => w.get_title() === '录制标注');
                const box = w => {
                    if (!w) return '-';
                    const r = w.get_frame_rect();
                    return [r.x, r.y, r.width, r.height, Number(w.is_above())].join(',');
                };
                const id = /^org\.flypin\.controls\.i([0-9a-f]{32})$/.exec(bar?.get_wm_class() ?? '');
                const pair = id && board && bar.get_pid() === board.get_pid() &&
                    board.get_wm_class() === 'org.flypin.ink.i' + id[1];
                state += ' bar=' + box(bar) + ' board=' + box(board) + ' pair=' + Boolean(pair);
                if (secondaryInk) state += ' receiver=' + box(page);
            }
            if (resident) {
                const path = home + '/resident-owner';
                if (!owner && GLib.file_test(path, GLib.FileTest.EXISTS))
                    owner = Number(new TextDecoder().decode(GLib.file_get_contents(path)[1]));
                if (owner) {
                    const roles = [];
                    let dormant = 0;
                    for (const w of windows) {
                        const title = w.get_title() ?? '';
                        const role = title === 'FlyPin' ? 'notice' : title === '自定义截图' ? 'delay'
                            : title.startsWith('FlyPin 贴图') ? 'pin' : title.includes('保存图片') ? 'save'
                            : title === 'FlyPin · 截图与复拍' ? 'workbench'
                            : w === picker ? 'picker' : w.get_pid() === owner ? 'unexpected' : null;
                        if (!role) continue;
                        const rect = w.get_frame_rect();
                        // The background workbench owns a Wayland toplevel
                        // before it has ever mapped a buffer. Keep it in the
                        // trace, but count any focus or size as a real window.
                        if (current !== w && rect.width === 0 && rect.height === 0) {
                            dormant++;
                            continue;
                        }
                        roles.push((w.get_pid() === owner ? '' : 'foreign-') + role +
                            (current === w ? '*' : '') + ':' + rect.width + 'x' + rect.height);
                    }
                    state += ' dormant=' + dormant + ' resident=' + (roles.join(',') || '-');
                }
            }
            if (state !== previous) {
                previous = state;
                log += state + '\n';
                GLib.file_set_contents(root + '/shell-state.txt', log);
            }
        };
        global.display.connectObject('notify::focus-window', observe, this);
        this._timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 18, () => {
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
            if (this._taken && GLib.file_test(root + '/release-f1', GLib.FileTest.EXISTS)) {
                this._releaseF1();
                GLib.file_set_contents(root + '/released', 'done');
            }
            const path = home + '/command';
            if (GLib.file_test(path, GLib.FileTest.EXISTS)) {
                const command = JSON.parse(new TextDecoder().decode(GLib.file_get_contents(path)[1]));
                GLib.unlink(path);
                this._drive(command).then(
                    () => GLib.file_set_contents(home + '/answer', 'ok'),
                    err => GLib.file_set_contents(home + '/answer', String(err)));
            }
            return GLib.SOURCE_CONTINUE;
        });
    }

    _releaseF1() {
        if (!this._taken) return;
        global.display.ungrab_accelerator(this._taken);
        Main.wm.allowKeybinding(Meta.external_binding_name_for_action(this._taken), Shell.ActionMode.NONE);
        this._taken = null;
    }

    disable() {
        this._releaseF1();
        global.display.disconnectObject(this);
        if (this._timer) GLib.Source.remove(this._timer);
        this._pointer = null;
        this._keyboard = null;
    }
}

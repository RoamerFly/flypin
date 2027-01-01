// Hosted fixture only. Observe Mutter, never move or activate a client.
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Clutter from 'gi://Clutter';
import Shell from 'gi://Shell';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class NudgeObserver extends Extension {
    enable() {
        const root = GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            !['nudge','grip','second'].includes(GLib.getenv('FLYPIN_GNOME_PIN_CASE'))) return;
        const parent = GLib.path_get_dirname(root);
        const unplug = GLib.getenv('FLYPIN_GNOME_PIN_UNPLUG')==='1';
        const wheel=GLib.getenv('FLYPIN_GNOME_PIN_WHEEL')==='1';
        let pointer, keyboard, start, step=0;
        if (wheel) {
            if (GLib.getenv('GITHUB_ACTIONS')!=='true' || GLib.getenv('DISPLAY') ||
                GLib.getenv('FLYPIN_GNOME_PIN_CASE')!=='grip' || unplug ||
                GLib.getenv('XDG_RUNTIME_DIR')!==GLib.get_home_dir()+'/run') return;
            const seat=global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
                ?? Clutter.get_default_backend().get_default_seat();
            pointer=seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
            keyboard=seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        }
        if (unplug) {
            if (GLib.getenv('GITHUB_ACTIONS')!=='true' || GLib.getenv('DISPLAY') ||
                GLib.getenv('FLYPIN_GNOME_PIN_CASE')!=='second' ||
                !GLib.get_home_dir().split('/').pop().startsWith('flypin-real-pin-')) return;
            const seat=global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
                ?? Clutter.get_default_backend().get_default_seat();
            pointer=seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        }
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
            if (unplug && global.display.get_n_monitors()===1 && serial>0) {
                const state=[Number(pin===target),pin.get_monitor(),active,r.x,r.y,r.width,r.height];
                GLib.file_set_contents(root+'/remaining',state.join(' '));
                if (active && pin.get_monitor()===0 && GLib.file_test(root+'/recover', GLib.FileTest.EXISTS)) {
                    const now=GLib.get_monotonic_time();
                    if (!start) {
                        const x=Math.round((Math.max(0,r.x+20)+Math.min(1600,r.x+r.width-20))/2);
                        const y=Math.round((Math.max(40,r.y+20)+Math.min(1000,r.y+r.height-20))/2);
                        if (x<=0 || x>=1600 || y<=40 || y>=1000 || x<r.x+20 || x>r.x+r.width-20 ||
                            y<r.y+20 || y>r.y+r.height-20) return GLib.SOURCE_CONTINUE;
                        start={x,y,dx:(r.x<620?890:320)-r.x,dy:(r.y<380?530:205)-r.y};
                        GLib.file_set_contents(root+'/before-drag',state.join(' '));
                    }
                    const {x,y,dx,dy}=start;
                    if (step===0) pointer.notify_absolute_motion(now,x,y);
                    if (step===3) pointer.notify_button(now,1,Clutter.ButtonState.PRESSED);
                    if (step>=6 && step<=13) pointer.notify_absolute_motion(now,
                        x+Math.round(dx*(step-5)/8),y+Math.round(dy*(step-5)/8));
                    if (step===16) pointer.notify_button(now,1,Clutter.ButtonState.RELEASED);
                    if (step===19) pointer.notify_absolute_motion(now,30,950);
                    if (step===32) {
                        GLib.file_set_contents(root+'/moved',[r.x,r.y,r.width,r.height].join(' '));
                        this.capture(root).catch(e=>console.error('flypin unplug '+e));
                    }
                    step++;
                }
            } else if (GLib.getenv('FLYPIN_GNOME_PIN_CASE') === 'second') {
                if (global.display.get_n_monitors() !== 2) return GLib.SOURCE_CONTINUE;
                if (unplug && pin.get_monitor()===global.display.get_primary_monitor()) return GLib.SOURCE_CONTINUE;
                const screen = global.display.get_monitor_geometry(1-global.display.get_primary_monitor());
                GLib.file_set_contents(root+'/goal',[screen.x+screen.width-354,screen.y+170,360,230].join(' '));
            }
            if (wheel && active && GLib.file_test(root+'/wheel-up', GLib.FileTest.EXISTS)) {
                const now=GLib.get_monotonic_time();
                if (step===0 || step===3 || step===6)
                    pointer.notify_absolute_motion(now,r.x+220+step*5,r.y+90);
                if (step===11) {
                    GLib.file_set_contents(root+'/seat',global.get_pointer().join(' '));
                    pointer.notify_discrete_scroll(now,Clutter.ScrollDirection.UP,Clutter.ScrollSource.WHEEL);
                }
                if (step<12) step++;
                else if (GLib.file_test(root+'/wheel-right',GLib.FileTest.EXISTS)) {
                    if (step===12) keyboard.notify_keyval(now,Clutter.KEY_Right,Clutter.KeyState.PRESSED);
                    if (step===14) keyboard.notify_keyval(now,Clutter.KEY_Right,Clutter.KeyState.RELEASED);
                    step++;
                }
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
    async capture(root) {
        const file=Gio.File.new_for_path(root+'/moved.tmp');
        const stream=file.replace(null,false,Gio.FileCreateFlags.PRIVATE,null);
        try { await new Shell.Screenshot().screenshot(false,stream); }
        finally { stream.close(null); }
        file.move(Gio.File.new_for_path(root+'/moved.png'),Gio.FileCopyFlags.NONE,null,null);
    }
    disable() { if (this.timer) GLib.Source.remove(this.timer); }
}

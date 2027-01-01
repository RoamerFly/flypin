// Private two-display GNOME seat. Only the acquisition image is supplied by the test.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Shell from 'gi://Shell';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class Selection extends Extension {
    enable() {
        const root=GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT')!=='github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS')!=='true' || GLib.getenv('FLYPIN_GNOME_PIN_CASE')!=='select' ||
            GLib.getenv('WAYLAND_DISPLAY')==='wayland-0') return;
        const parent=GLib.path_get_dirname(root);
        const seat=global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
            ?? Clutter.get_default_backend().get_default_seat();
        const pointer=seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        const keyboard=seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        let ready=false, step=0, settled=0, previous='', log='', stable=0;
        this.timer=GLib.timeout_add(GLib.PRIORITY_DEFAULT,140,()=>{
            if (Main.layoutManager._startingUp) return GLib.SOURCE_CONTINUE;
            if (Main.overview.visible) { Main.overview.hide(); return GLib.SOURCE_CONTINUE; }
            if (!ready) {
                if (global.display.get_n_monitors()!==2 || global.display.get_primary_monitor()!==0)
                    return GLib.SOURCE_CONTINUE;
                pointer.notify_absolute_motion(GLib.get_monotonic_time(),300,450);
                GLib.file_set_contents(parent+'/ready','ok');
                ready=true;
            }
            if (!GLib.file_test(root+'/expect',GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const request=JSON.parse(new TextDecoder().decode(GLib.file_get_contents(root+'/expect')[1]));
            const w=global.display.focus_window;
            if (!w || w.get_pid()!==request.pid) return GLib.SOURCE_CONTINUE;
            const r=w.get_frame_rect();
            const state=[w.get_title(),r.x,r.y,r.width,r.height,step].join(' ');
            if (state!==previous) {
                previous=state;
                log+=state+'\n';
                GLib.file_set_contents(parent+'/order.txt',log);
            }
            const now=GLib.get_monotonic_time();
            if (w.get_title()==='选择截图区域' && r.x===0 && r.y===0 && r.width===1600 && r.height===1000) {
                if (++settled<6) return GLib.SOURCE_CONTINUE;
                const key=(v,d)=>keyboard.notify_keyval(now,v,d?Clutter.KeyState.PRESSED:Clutter.KeyState.RELEASED);
                switch (step++) {
                    case 0: pointer.notify_absolute_motion(now,1400,350); break;
                    case 1: pointer.notify_button(now,1,Clutter.ButtonState.PRESSED); break;
                    case 2: pointer.notify_absolute_motion(now,1490,400); break;
                    case 3: pointer.notify_absolute_motion(now,1595,450); break;
                    case 4: pointer.notify_button(now,1,Clutter.ButtonState.RELEASED); break;
                    case 8: key(Clutter.KEY_Control_L,true); break;
                    case 9: key(Clutter.KEY_t,true); break;
                }
            }
            if (step===10) {
                keyboard.notify_keyval(now+1,Clutter.KEY_t,Clutter.KeyState.RELEASED);
                keyboard.notify_keyval(now+2,Clutter.KEY_Control_L,Clutter.KeyState.RELEASED);
                step++;
            }
            if (step>=11 && w.get_wm_class()==='org.flypin.pin' && w.is_above() && ++stable===9) {
                GLib.file_set_contents(root+'/goal','2510 220 371 200');
                GLib.file_set_contents(root+'/rect',[stable,1,r.x,r.y,r.width,r.height].join(' '));
                this.shot(root).catch(e=>console.error('flypin screenshot '+e));
            }
            return GLib.SOURCE_CONTINUE;
        });
    }
    async shot(root) {
        const file=Gio.File.new_for_path(root+'/screen.tmp');
        const stream=file.replace(null,false,Gio.FileCreateFlags.PRIVATE,null);
        try { await new Shell.Screenshot().screenshot(false,stream); }
        finally { stream.close(null); }
        file.move(Gio.File.new_for_path(root+'/rendered.png'),Gio.FileCopyFlags.NONE,null,null);
    }
    disable() { if (this.timer) GLib.Source.remove(this.timer); }
}

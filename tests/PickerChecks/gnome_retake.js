// Hosted private seat. Authorize only the two observed FlyPin requests.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class Retake extends Extension {
    enable() {
        const root=GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('GITHUB_ACTIONS')!=='true' ||
            GLib.getenv('RUNNER_ENVIRONMENT')!=='github-hosted' ||
            GLib.getenv('FLYPIN_GNOME_PIN_CASE')!=='retake' || GLib.getenv('DISPLAY') ||
            ![null,'flypin-check'].includes(GLib.getenv('WAYLAND_DISPLAY')) ||
            !GLib.path_get_basename(GLib.get_home_dir()).startsWith('flypin-real-pin-') ||
            GLib.path_get_dirname(GLib.get_home_dir())!==GLib.getenv('RUNNER_TEMP')) return;
        const parent=GLib.path_get_dirname(root);
        const seat=global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
            ?? Clutter.get_default_backend().get_default_seat();
        const pointer=seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        const keyboard=seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        const exists=name=>GLib.file_test(root+'/'+name,GLib.FileTest.EXISTS);
        let ready=false, stage=1, step=0, log='', last='',attempts=0;
        const note=text=>{
            if (text===last) return;
            last=text;
            log+=text+'\n';
            GLib.file_set_contents(parent+'/authorization.txt',log);
        };
        this.timer=GLib.timeout_add(GLib.PRIORITY_DEFAULT,140,()=>{
            if (Main.layoutManager._startingUp) return GLib.SOURCE_CONTINUE;
            if (Main.overview.visible) { Main.overview.hide(); return GLib.SOURCE_CONTINUE; }
            const count=global.display.get_n_monitors();
            if (!ready) {
                if (count!==1) return GLib.SOURCE_CONTINUE;
                GLib.file_set_contents(parent+'/ready','ok');
                ready=true;
            }
            if (count===2 && stage===1 && !this.landmarks) {
                this.landmarks=new St.Widget({x:2510,y:220,width:220,height:120,
                    style:'background-color: #316879;',reactive:false});
                for (const [x,y,color] of [[28,31,'#ff4500'],[141,67,'#adff2f']])
                    this.landmarks.add_child(new St.Widget({x,y,width:50,height:40,reactive:false,
                        style:'background-color: '+color+';'}));
                Main.layoutManager.addChrome(this.landmarks);
            }
            const ui=Main.screenshotUI;
            if (step===13) {
                const mark=stage===1?'baseline':'restored';
                if (ui?.visible || !exists(mark)) return GLib.SOURCE_CONTINUE;
                const pid=Number(new TextDecoder().decode(GLib.file_get_contents(root+'/'+mark)[1]));
                const active=global.display.focus_window;
                note(mark+' monitors='+count+' focus='+active?.get_pid()+' '+active?.get_title());
                const child=stage===1 && GLib.getenv('FLYPIN_GNOME_SPAN_UNPLUG')==='1';
                const frame=active?.get_frame_rect();
                if (child && (!frame || frame.x!==0 || frame.y!==0 || frame.width!==2880 || frame.height!==1000)) return GLib.SOURCE_CONTINUE;
                if (active?.get_pid()!==pid || active?.get_title()!==(child?'选择截图区域 · 第 1 层':'FlyPin · 截图与复拍') ||
                    !active.showing_on_its_workspace() || count!==3-stage) return GLib.SOURCE_CONTINUE;
                this.landmarks?.destroy();
                this.landmarks=null;
                GLib.file_set_contents(root+'/'+mark+'-focus',pid+' '+count);
                stage++;
                step=0;
                return GLib.SOURCE_CONTINUE;
            }
            if (stage>2 || !exists('request-'+stage)) return GLib.SOURCE_CONTINUE;
            if (!ui?.visible || !ui.mapped || Main.modalCount<1 || count!==3-stage) {
                note('waiting for Shell '+[stage,count,ui?.visible,ui?.mapped,Main.modalCount].join(' '));
                return GLib.SOURCE_CONTINUE;
            }
            const width=stage===1?2880:1600;
            const now=GLib.get_monotonic_time();
            const send=(key,down)=>keyboard.notify_keyval(now,key,down?Clutter.KeyState.PRESSED:Clutter.KeyState.RELEASED);
            switch (step++) {
                case 0: pointer.notify_absolute_motion(now,1300,380); break;
                case 1: pointer.notify_absolute_motion(now,width-250,360); break;
                case 2: send(Clutter.KEY_s,true); break;
                case 3: send(Clutter.KEY_s,false); break;
                case 4: pointer.notify_absolute_motion(now,width-1,0); break;
                case 5:
                    note('start '+global.get_pointer().slice(0,2)+' stage='+stage);
                    pointer.notify_button(now,1,Clutter.ButtonState.PRESSED);
                    break;
                case 6: pointer.notify_absolute_motion(now,Math.round(width*.78),210); break;
                case 7: pointer.notify_absolute_motion(now,Math.round(width*.46),575); break;
                case 8: pointer.notify_absolute_motion(now,0,999); break;
                case 9: pointer.notify_button(now,1,Clutter.ButtonState.RELEASED); break;
                case 12: {
                    const bounds=ui._areaSelector?.getGeometry?.();
                    if (!ui._selectionButton?.checked || bounds?.join(' ')!=='0 0 '+width+' 1000') {
                        note('unexpected Shell selection '+bounds+' stage='+stage);
                        if (++attempts<3) step=0;
                        else step=12;
                        break;
                    }
                    if (GLib.getenv('FLYPIN_GNOME_SLOW_CLOSE')==='1') {
                        this.oldSpeed??=St.Settings.get().slow_down_factor;
                        St.Settings.get().slow_down_factor=5;
                    }
                    note('confirmed '+bounds+' animation factor '+St.Settings.get().slow_down_factor);
                    send(Clutter.KEY_Return,true);
                    keyboard.notify_keyval(now+1,Clutter.KEY_Return,Clutter.KeyState.RELEASED);
                    GLib.file_set_contents(parent+'/confirmed-'+stage,bounds.join(' '));
                    break;
                }
            }
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
        if (this.oldSpeed!==undefined) St.Settings.get().slow_down_factor=this.oldSpeed;
        this.landmarks?.destroy();
    }
}

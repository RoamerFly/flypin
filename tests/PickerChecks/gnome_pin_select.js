// Private two-display GNOME seat. Native Screenshot requests use the
// system picker and an independent desktop capture for later comparison.
import Clutter from 'gi://Clutter';
import GLib from 'gi://GLib';
import Gio from 'gi://Gio';
import Shell from 'gi://Shell';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

export default class Selection extends Extension {
    enable() {
        const root=GLib.getenv('FLYPIN_ORDER_ROOT');
        if (!root || GLib.getenv('RUNNER_ENVIRONMENT')!=='github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS')!=='true' || GLib.getenv('FLYPIN_GNOME_PIN_CASE')!=='select' ||
            GLib.getenv('WAYLAND_DISPLAY')==='wayland-0') return;
        const parent=GLib.path_get_dirname(root);
        const real=GLib.getenv('FLYPIN_GNOME_REAL_SHOT')==='1';
        const pixel=real && GLib.getenv('FLYPIN_GNOME_PIXEL')==='1';
        const seam=real && GLib.getenv('FLYPIN_GNOME_SEAM')==='1';
        const fractional=GLib.getenv('FLYPIN_GNOME_FRACTION')==='1';
        const grip=fractional && seam && GLib.getenv('FLYPIN_GNOME_SEAM_GRIP')==='1';
        let motion=0;
        const layout=GLib.getenv('FLYPIN_GNOME_LEFT');
        const secondary=fractional && layout==='selector';
        const span=fractional && seam && GLib.getenv('FLYPIN_GNOME_SPAN')==='1';
        const edgeGrip=secondary && grip;
        const wheelSeries=edgeGrip && GLib.getenv('FLYPIN_GNOME_ZOOM_SERIES')==='1';
        const toggle=wheelSeries && GLib.getenv('FLYPIN_GNOME_ZOOM_TOGGLE')==='1';
        const reversed=fractional && (layout==='seam' || layout==='edge' || secondary);
        const trace=[];
        const primaryX=reversed?1280:0;
        // Place the first image pixel at x=0. The frame's glow extends off-screen.
        const left=(edgeGrip || span && layout==='edge')?-10:reversed?(layout==='seam'?1070:26):fractional?1430:seam?1412:2510;
        const dragStart=primaryX+(layout==='edge'?20:600);
        const top=fractional?238:220, width=fractional?380:371;
        if (real && (!GLib.path_get_basename(GLib.get_home_dir()).startsWith('flypin-real-pin-') ||
            GLib.path_get_dirname(GLib.get_home_dir())!==GLib.getenv('RUNNER_TEMP') ||
            GLib.getenv('DISPLAY') || ![null,'flypin-check'].includes(GLib.getenv('WAYLAND_DISPLAY')))) {
            console.error('Private GNOME observer rejected session environment');
            return;
        }
        if (real) GLib.file_set_contents(parent+'/observer.txt','private compositor confirmed');
        const seat=global.backend?.get_default_seat?.() ?? global.backend?.get_clutter_backend?.()?.get_default_seat?.()
            ?? Clutter.get_default_backend().get_default_seat();
        const pointer=seat.create_virtual_device(Clutter.InputDeviceType.POINTER_DEVICE);
        const keyboard=seat.create_virtual_device(Clutter.InputDeviceType.KEYBOARD_DEVICE);
        let ready=false, step=0, settled=0, previous='', log='', stable=0;
        let auth=0, ticks=0, stage='', history='', recording=false;
        const note=text=>{
            if (text===stage) return;
            stage=text;
            history+=text+'\n';
            GLib.file_set_contents(parent+'/authorization.txt',history);
        };
        this.timer=GLib.timeout_add(GLib.PRIORITY_DEFAULT,140,()=>{
            if (Main.layoutManager._startingUp) return GLib.SOURCE_CONTINUE;
            if (Main.overview.visible) { Main.overview.hide(); return GLib.SOURCE_CONTINUE; }
            if (!ready) {
                if (GLib.getenv('FLYPIN_GNOME_MIXED')==='1' &&
                    !GLib.file_test(parent+'/mixed-ready',GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
                if (global.display.get_n_monitors()!==2) return GLib.SOURCE_CONTINUE;
                const primary=global.display.get_primary_monitor();
                if (primary<0 || (reversed?global.display.get_monitor_geometry(primary).x!==primaryX:primary!==0))
                    return GLib.SOURCE_CONTINUE;
                pointer.notify_absolute_motion(GLib.get_monotonic_time(),(secondary?0:primaryX)+300,450);
                if (real) {
                    if (!this.landmarks) {
                        this.landmarks=new St.Widget({x:pixel?2420:left,y:top,width,height:200,
                            style:'background-color: #316879;',reactive:false});
                        // Four distinct neighbours meet at logical (2520,320) on the scaled output.
                        const patches=pixel ? [[0,0,100,100,'#ff4500'],[100,0,100,100,'#adff2f'],
                            [0,100,100,100,'#d220ae'],[100,100,100,100,'#2030f0']]
                            : [[23,37,162,45,'#ff4500'],[295,84,37,86,'#adff2f']];
                        for (const [x,y,width,height,color] of patches)
                            this.landmarks.add_child(new St.Widget({x,y,width,height,reactive:false,
                                style:'background-color: '+color+';'}));
                        Main.layoutManager.addChrome(this.landmarks);
                    }
                    if (++ticks<8) return GLib.SOURCE_CONTINUE;
                    if (!recording) {
                        recording=true;
                        this.shot(parent,'reference.png').catch(e=>note('reference error '+e));
                    }
                    if (!GLib.file_test(parent+'/reference.png',GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
                    note('desktop reference captured');
                    if (fractional) note('monitor scales '+[0,1].map(i=>global.display.get_monitor_scale(i)).join(',')+
                        ' stage '+global.stage.width+'x'+global.stage.height);
                    // Headless software compositors can suppress animations.
                    // Observe the two competing Shell events without changing
                    // either the screenshot handler or the portal response.
                    note('animations '+St.Settings.get().enable_animations);
                    Main.screenshotUI.connectObject(
                        'screenshot-taken',()=>note('taken '+GLib.get_monotonic_time()),
                        'closed',()=>note('closed '+GLib.get_monotonic_time()),this);
                }
                GLib.file_set_contents(parent+'/ready','ok');
                ready=true;
            }
            if (!GLib.file_test(root+'/expect',GLib.FileTest.EXISTS)) return GLib.SOURCE_CONTINUE;
            const request=JSON.parse(new TextDecoder().decode(GLib.file_get_contents(root+'/expect')[1]));
            if (real && auth<13) {
                if (!GLib.file_test(root+'/private-request',GLib.FileTest.EXISTS))
                    return GLib.SOURCE_CONTINUE;
                const ui=Main.screenshotUI;
                if (!ui?.visible || !ui.mapped || Main.modalCount<1) {
                    note('waiting for system Screenshot UI '+[ui?.visible,ui?.mapped,Main.modalCount,auth].join(' '));
                    return GLib.SOURCE_CONTINUE;
                }
                const now=GLib.get_monotonic_time();
                const send=(v,d)=>keyboard.notify_keyval(now,v,d?Clutter.KeyState.PRESSED:Clutter.KeyState.RELEASED);
                // The lower corner under the shorter display is an unlit gap.
                // Always finish on the taller primary monitor.
                switch (auth++) {
                    case 2: send(Clutter.KEY_s,true); break;
                    case 3: send(Clutter.KEY_s,false); break;
                    case 4: pointer.notify_absolute_motion(now,reversed?0:2879,0); break;
                    case 5: pointer.notify_button(now,1,Clutter.ButtonState.PRESSED); break;
                    case 6: pointer.notify_absolute_motion(now,reversed?629:2250,210); break;
                    case 7: pointer.notify_absolute_motion(now,reversed?1559:1320,575); break;
                    case 8: pointer.notify_absolute_motion(now,reversed?2879:0,999); break;
                    case 9: pointer.notify_button(now,1,Clutter.ButtonState.RELEASED); break;
                    case 10:
                        // The full portal selection must end on the taller primary.
                        // Return the pointer to the left screen before confirming.
                        // Do not move FlyPin's window or change its monitor.
                        if (secondary) pointer.notify_absolute_motion(now,600,360);
                        break;
                    case 12: {
                        const bounds=ui._areaSelector?.getGeometry?.();
                        if (!ui._selectionButton?.checked || bounds?.join(' ')!=='0 0 2880 1000') {
                            note('unexpected Shell selection '+bounds+' selected='+ui._selectionButton?.checked);
                            auth=12;
                            return GLib.SOURCE_CONTINUE;
                        }
                        // Only the private CI seat. Give software rasterization
                        // time before Shell's animated close completes.
                        this.oldSpeed=St.Settings.get().slow_down_factor;
                        if (GLib.getenv('FLYPIN_GNOME_SLOW_CLOSE')==='1')
                            St.Settings.get().slow_down_factor=5;
                        note('system picker '+bounds+' confirmed by Return, animation factor '+St.Settings.get().slow_down_factor);
                        send(Clutter.KEY_Return,true);
                        keyboard.notify_keyval(now+1,Clutter.KEY_Return,Clutter.KeyState.RELEASED);
                        GLib.file_set_contents(parent+'/confirmed',bounds.join(' '));
                        break;
                    }
                }
                return GLib.SOURCE_CONTINUE;
            }
            if (real && this.landmarks) {
                if (Main.screenshotUI?.visible) return GLib.SOURCE_CONTINUE;
                St.Settings.get().slow_down_factor=this.oldSpeed;
                this.landmarks.destroy();
                this.landmarks=null;
                note('reference landmarks removed before FlyPin selection');
            }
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
            const picker=span ? r.x===0 && r.width===2880 && r.height===1000 :
                secondary ? r.x===0 && r.width===1280 && r.height===720 &&
                w.get_monitor()!==global.display.get_primary_monitor() :
                r.x===primaryX && r.width===1600 && r.height===1000;
            if (w.get_title()==='选择截图区域' && r.y===0 && picker) {
                if (++settled<6) return GLib.SOURCE_CONTINUE;
                const key=(v,d)=>keyboard.notify_keyval(now,v,d?Clutter.KeyState.PRESSED:Clutter.KeyState.RELEASED);
                if (pixel) {
                    // Wait for the picker to acknowledge each source pixel before sending another event.
                    if (step>6 || !GLib.file_test(root+'/pixel-'+step,GLib.FileTest.EXISTS))
                        return GLib.SOURCE_CONTINUE;
                    if (step>0) {
                        const [x,y]=global.get_pointer();
                        if (x!==(step===6?1450:1400) || y!==(step===6?450:400)) {
                            note('unexpected pointer at '+step+' '+x+' '+y);
                            return GLib.SOURCE_CONTINUE;
                        }
                    }
                    if (step===0 || step===5)
                        pointer.notify_absolute_motion(now,step===0?1400:1450,step===0?400:450);
                    else {
                        const code=[null,Clutter.KEY_w,Clutter.KEY_a,Clutter.KEY_s,Clutter.KEY_d,null,Clutter.KEY_Escape][step];
                        key(code,true);
                        keyboard.notify_keyval(now+1,code,Clutter.KeyState.RELEASED);
                    }
                    step++;
                    return GLib.SOURCE_CONTINUE;
                }
                if ((reversed || span) && step===8 && !GLib.file_test(root+'/selection.png',GLib.FileTest.EXISTS))
                    return GLib.SOURCE_CONTINUE;
                if (span && step<=9) {
                    // Read the actual seat before dispatching the next event.
                    // A cropped pin alone cannot prove where the drag occurred.
                    const [x,y,modifiers]=global.get_pointer();
                    trace.push({step,x,y,modifiers,frame:[r.x,r.y,r.width,r.height]});
                    GLib.file_set_contents(parent+'/selector.json',JSON.stringify(trace));
                    if (step===0 || step===2 || step===3) {
                        const [a,b]=layout==='edge' ? (step===0?[0,248]:step===2?[170,330]:[360,428])
                            : reversed ? (step===0?[1440,428]:step===2?[1300,330]:[1080,248])
                            : (step===0?[1440,248]:step===2?[1580,330]:[1800,428]);
                        pointer.notify_absolute_motion(now,a,b);
                        step++;
                        return GLib.SOURCE_CONTINUE;
                    }
                }
                if (secondary && step<=9) {
                    // 3600×1250 portal pixels letterboxed in a 1280×720 output.
                    // Observe the actual pointer on the next tick, before sending
                    // the next event. This does not infer location from the pin.
                    const [x,y]=global.get_pointer();
                    trace.push({step,x,y,frame:[r.x,r.y,r.width,r.height],monitor:w.get_monitor(),
                        primary:global.display.get_primary_monitor()});
                    GLib.file_set_contents(parent+'/selector.json',JSON.stringify(trace));
                    if (x<0 || x>=1280 || y<0 || y>=720) {
                        note('pointer left secondary display at step '+step);
                        return GLib.SOURCE_CONTINUE;
                    }
                    if (step===0 || step===2 || step===3) {
                        const [a,b]=step===0?[16,248]:step===2?[96,288]:[176,328];
                        pointer.notify_absolute_motion(now,edgeGrip?a-16:a,b);
                        step++;
                        return GLib.SOURCE_CONTINUE;
                    }
                }
                switch (step++) {
                    case 0: pointer.notify_absolute_motion(now,reversed?dragStart:fractional?800:seam?790:1400,fractional?360:350); break;
                    case 1: pointer.notify_button(now,1,Clutter.ButtonState.PRESSED); break;
                    case 2: pointer.notify_absolute_motion(now,reversed?dragStart+100:seam?880:1490,400); break;
                    case 3: pointer.notify_absolute_motion(now,reversed?dragStart+200:fractional?1000:seam?985:1595,fractional?460:450); break;
                    case 4: pointer.notify_button(now,1,Clutter.ButtonState.RELEASED); break;
                    case 7:
                        if (reversed || span) this.shot(root,'selection.png').catch(e=>note('selection error '+e));
                        break;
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
                GLib.file_set_contents(root+'/goal',(fractional?[left-2,top-2,width+4,204]:[left,top,width,200]).join(' '));
                GLib.file_set_contents(root+'/rect',[stable,1,r.x,r.y,r.width,r.height].join(' '));
                this.shot(root).catch(e=>console.error('flypin screenshot '+e));
            }
            if (grip && stable>9 && w.get_wm_class()==='org.flypin.pin' && w.is_above() &&
                GLib.file_test(root+'/begin-grip',GLib.FileTest.EXISTS)) {
                if (edgeGrip && GLib.getenv('FLYPIN_GNOME_ZOOM_MOVE')==='1') {
                    const tick=++motion;
                    if (tick===1) pointer.notify_absolute_motion(now,160,320);
                    if (tick===2) pointer.notify_button(now,1,Clutter.ButtonState.PRESSED);
                    if (tick>=3 && tick<=11) pointer.notify_absolute_motion(now,160+180*(tick-2),320);
                    if (tick===12) pointer.notify_button(now,1,Clutter.ButtonState.RELEASED);
                    if (tick===17) pointer.notify_absolute_motion(now,r.x+100,r.y+80);
                    if (tick===18 || tick===24 || tick===36) {
                        note('pointer '+tick+' '+global.get_pointer().join(',')+' frame '+[r.x,r.y,r.width,r.height].join(','));
                        GLib.file_set_contents(root+'/cross-'+tick,[w.get_monitor(),r.x,r.y,r.width,r.height].join(' '));
                    }
                    if (tick===19 || tick===20) pointer.notify_button(now,2,tick===19?Clutter.ButtonState.PRESSED:Clutter.ButtonState.RELEASED);
                    // Observe re-entry independently when the click immediately
                    // after the compositor move didn't reach the client.
                    if (tick===25) pointer.notify_absolute_motion(now,2500,750);
                    if (tick===27 || tick===28) pointer.notify_absolute_motion(now,r.x+tick*4,r.y+80);
                    if ((tick===30 || tick===31) && r.width===384)
                        pointer.notify_button(now,2,tick===30?Clutter.ButtonState.PRESSED:Clutter.ButtonState.RELEASED);
                    return GLib.SOURCE_CONTINUE;
                }
                const x=left+13, y=top+13;
                if (edgeGrip && motion===16 && !GLib.file_test(root+'/return-grip',GLib.FileTest.EXISTS))
                    return GLib.SOURCE_CONTINUE;
                if (motion>=(edgeGrip?32:16)) return GLib.SOURCE_CONTINUE;
                const back=motion>=16;
                const tick=++motion-(back?16:0);
                if (wheelSeries && tick<16) {
                    // Start 240,80 inside the image, scroll twice without
                    // moving the pointer and reverse at the same desktop point.
                    if (tick===1 || tick===2) pointer.notify_absolute_motion(now,220,328);
                    if (tick===3) pointer.notify_absolute_motion(now,240,328);
                    if (toggle && tick===5) {
                        const dir=back?Clutter.ScrollDirection.UP:Clutter.ScrollDirection.DOWN;
                        pointer.notify_discrete_scroll(now,dir,Clutter.ScrollSource.WHEEL);
                        pointer.notify_discrete_scroll(now+1,dir,Clutter.ScrollSource.WHEEL);
                    }
                    if (toggle && !back) {
                        if ([8,12].includes(tick)) pointer.notify_button(now,2,Clutter.ButtonState.PRESSED);
                        if ([9,13].includes(tick)) pointer.notify_button(now,2,Clutter.ButtonState.RELEASED);
                        if ([7,11,15].includes(tick))
                            note('toggle '+tick+' frame '+[r.x,r.y,r.width,r.height].join(','));
                    }
                    if (!toggle && (tick===5 || tick===8)) {
                        note('wheel '+motion+' at '+global.get_pointer().join(',')+' frame '+[r.x,r.y,r.width,r.height].join(','));
                        pointer.notify_discrete_scroll(now,back?Clutter.ScrollDirection.UP:Clutter.ScrollDirection.DOWN,Clutter.ScrollSource.WHEEL);
                    }
                    if (tick===(toggle && !back?14:12)) pointer.notify_absolute_motion(now,520,490);
                    return GLib.SOURCE_CONTINUE;
                }
                switch (tick) {
                    case 1: pointer.notify_absolute_motion(now,x+(back?72:0),y+(back?36:0)); break;
                    case 2: pointer.notify_button(now,1,Clutter.ButtonState.PRESSED); break;
                    case 3: case 4: case 5: case 6: {
                        const distance=back?6-tick:tick-2;
                        pointer.notify_absolute_motion(now,x+18*distance,y+9*distance); break;
                    }
                    case 7: pointer.notify_button(now,1,Clutter.ButtonState.RELEASED); break;
                    case 9:
                        if (edgeGrip) pointer.notify_absolute_motion(now,520,490);
                        break;
                    case 16: {
                        const name=back?'restored':'grip';
                        GLib.file_set_contents(root+'/'+name+'-rect',[r.x,r.y,r.width,r.height].join(' '));
                        this.shot(root,name+'.png').catch(e=>note('grip error '+e));
                        break;
                    }
                }
            }
            return GLib.SOURCE_CONTINUE;
        });
    }
    async shot(root,name='rendered.png') {
        const file=Gio.File.new_for_path(root+'/screen.tmp');
        const stream=file.replace(null,false,Gio.FileCreateFlags.PRIVATE,null);
        try { await new Shell.Screenshot().screenshot(false,stream); }
        finally { stream.close(null); }
        file.move(Gio.File.new_for_path(root+'/'+name),Gio.FileCopyFlags.NONE,null,null);
    }
    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
        if (this.oldSpeed!==undefined) St.Settings.get().slow_down_factor=this.oldSpeed;
        Main.screenshotUI?.disconnectObject(this);
        this.landmarks?.destroy();
    }
}

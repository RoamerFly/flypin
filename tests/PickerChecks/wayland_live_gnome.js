import GLib from 'gi://GLib';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import { Extension } from 'resource:///org/gnome/shell/extensions/extension.js';

// Private GTK windows only. Check stack order and coordinates after Mutter
// has applied the move. No default desktop settings or extensions are used.
export default class Observer extends Extension {
    enable() {
        const root = GLib.get_home_dir();
        if (GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            !GLib.path_get_basename(root).startsWith('flypin-mutter-')) return;
        const pid = Number(GLib.getenv('FLYPIN_PEER_PID'));
        GLib.file_set_contents(root+'/ready','ready');
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT,70,()=>{
            if (Main.overview.visible) Main.overview.hide();
            const all = global.get_window_actors().map(a=>a.meta_window);
            const group = global.display.sort_windows_by_stacking(all.filter(w=>w.get_pid()===pid));
            const src = group.find(w=>w.get_title()==='FlyPin GTK live');
            const top = group.find(w=>w.get_title()==='FlyPin GTK cover');
            const moving = GLib.file_test(root+'/move', GLib.FileTest.EXISTS);
            const data = {};
            for (const w of [src,top]) {
                if (!w) continue;
                const r = w.get_frame_rect();
                const x = moving ? 1120 : 60, y = moving ? 680 : 120;
                if (!w.minimized && (r.x!==x || r.y!==y)) w.move_frame(true,x,y);
                data[w===src?'source':'cover']=[w.get_id(),r.x,r.y,r.width,r.height,w.minimized];
            }
            data.overlap=!!(top && src && group.indexOf(top)>group.indexOf(src) &&
                top.showing_on_its_workspace() && src.showing_on_its_workspace());
            GLib.file_set_contents(root+'/observed',JSON.stringify(data));
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() { if(this.timer) GLib.Source.remove(this.timer); }
}

import GLib from 'gi://GLib';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

// Map GTK's window-relative accessibles to the private virtual monitor.
export default class CastGeometry extends Extension {
    enable() {
        const home = GLib.get_home_dir();
        if (GLib.getenv('RUNNER_ENVIRONMENT') !== 'github-hosted' ||
            GLib.getenv('GITHUB_ACTIONS') !== 'true' || GLib.getenv('DISPLAY') ||
            home !== GLib.getenv('XDG_RUNTIME_DIR') || GLib.path_get_dirname(home) !== GLib.getenv('RUNNER_TEMP') ||
            !GLib.path_get_basename(home).startsWith('flypin-weston-')) return;
        this.timer = GLib.timeout_add(GLib.PRIORITY_DEFAULT, 40, () => {
            const rect = w => {
                // AT-SPI window coordinates exclude the GTK client-side shadow.
                const r = w.get_frame_rect();
                return [w.get_pid(), r.x, r.y, r.width, r.height];
            };
            const w = global.display.focus_window;
            const windows = global.get_window_actors().map(a => a.meta_window)
                .filter(win => win?.showing_on_its_workspace()).map(win => [...rect(win), win.get_title()]);
            const labels = [];
            if (Main.modalCount > 0 && !Main.overview.visible) {
                // Only inspect the active Shell modal, never the panel or overview.
                let root = global.stage.get_key_focus();
                while (root && root !== global.stage && root.get_parent() &&
                       root.get_parent() !== Main.uiGroup && root.get_parent() !== global.stage)
                    root = root.get_parent();
                const scan = actor => {
                    if (!actor.mapped || labels.length > 80) return;
                    const text = actor.get_text?.() ?? actor.label;
                    if (typeof text === 'string' && text.length) {
                        const [x,y] = actor.get_transformed_position();
                        const [width,height] = actor.get_transformed_size();
                        labels.push(['shell', text, Math.round(x+width/2), Math.round(y+height/2),
                            Math.round(width), Math.round(height)]);
                    }
                    for (const child of actor.get_children()) scan(child);
                };
                if (root && root !== global.stage && root !== Main.uiGroup) scan(root);
            }
            const sharing = [];
            if (GLib.getenv('FLYPIN_GNOME_CAST_STOP') === '1') {
                const inspect = actor => {
                    if (!actor.mapped) return;
                    if (actor.has_style_class_name?.('screen-sharing-indicator') ||
                        actor.accessible_name === 'Stop Screen Sharing') {
                        const [x, y] = actor.get_transformed_position();
                        const [width, height] = actor.get_transformed_size();
                        if (width > 0 && height > 0)
                            sharing.push([Math.round(x+width/2), Math.round(y+height/2),
                                actor.accessible_name, actor.style_class]);
                        return;
                    }
                    for (const child of actor.get_children()) inspect(child);
                };
                inspect(Main.panel);
            }
            GLib.file_set_contents(home + '/focus.json', JSON.stringify({
                focus: w ? rect(w) : [], windows, modal: Main.modalCount, labels, sharing
            }));
            return GLib.SOURCE_CONTINUE;
        });
    }
    disable() {
        if (this.timer) GLib.Source.remove(this.timer);
    }
}

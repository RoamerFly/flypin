// Non-reactive scroll shade and placement of the caller's own selectors.
// No input, window lookup by focus, screen reading or persistent desktop changes.
import Gio from 'gi://Gio';
import GLib from 'gi://GLib';
import Meta from 'gi://Meta';
import St from 'gi://St';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';

const xml = `<node><interface name="org.flypin.Scroll">
  <method name="Available"><arg type="b" direction="out"/></method>
  <method name="PlaceDesktop">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="s" direction="in"/>
    <arg type="b" direction="out"/>
  </method>
  <method name="PlaceSelector">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="b" direction="out"/>
  </method>
  <method name="Attach">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="u" direction="out"/>
  </method>
  <method name="AttachMonitor">
    <arg type="s" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="i" direction="in"/><arg type="i" direction="in"/>
    <arg type="u" direction="out"/>
  </method>
  <method name="Check"><arg type="u" direction="out"/></method>
</interface></node>`;

function inside(a, b) {
    return a.x >= b.x && a.y >= b.y &&
        a.x + a.width <= b.x + b.width && a.y + a.height <= b.y + b.height;
}

// Cut an exact rectangular hole out of each affected band.
function cut(rect, hole) {
    const x = Math.max(rect.x, hole.x), y = Math.max(rect.y, hole.y);
    const right = rect.x + rect.width, bottom = rect.y + rect.height;
    const r = Math.min(right, hole.x + hole.width), b = Math.min(bottom, hole.y + hole.height);
    if (r <= x || b <= y) return [rect];
    return [
        {...rect, height: y - rect.y}, {...rect, y: b, height: bottom - b},
        {x: rect.x, y, width: x - rect.x, height: b - y},
        {x: r, y, width: right - r, height: b - y},
    ].filter(p => p.width > 0 && p.height > 0);
}

// The scroll shade and recording overlay require a unique 1:1 output.
export class MonitorLayout {
    outputs(requireUnit = true) {
        const monitors = [];
        let eligible = false;
        for (let i = 0; i < global.display.get_n_monitors(); i++) {
            const scale = global.display.get_monitor_scale(i);
            if (!Number.isFinite(scale) || scale <= 0) return [];
            if (scale === 1) eligible = true;
            const r = global.display.get_monitor_geometry(i);
            if (monitors.some(m => r.x < m.x + m.width && m.x < r.x + r.width &&
                r.y < m.y + m.height && m.y < r.y + r.height)) return [];
            monitors.push(r);
        }
        // Preserve Mutter indices and check overlap against every output.
        return eligible || !requireUnit ? monitors : [];
    }

    monitor(screen) {
        const outputs = this.outputs();
        if (!screen) return outputs.length === 1 && !outputs[0].x && !outputs[0].y ? 0 : -1;
        const index = outputs.findIndex(m => inside(screen, m) && inside(m, screen));
        return index >= 0 && global.display.get_monitor_scale(index) === 1 ? index : -1;
    }
}

export class ScrollLayer extends MonitorLayout {
    constructor() {
        super();
        this.object = Gio.DBusExportedObject.wrapJSObject(xml, this);
        this.object.export(Gio.DBus.session, '/org/flypin/Scroll');
        this.shades = [];
    }

    Available() {
        return !!this.object && !Main.overview.visible && !Main.sessionMode.isLocked &&
            this.outputs().length > 0;
    }

    // Screenshot grants carry no desktop origin. Accept only a full stage
    // raster at the highest output scale and the exact logical layout.
    desktopLayout(bounds, layout) {
        if (!this.object || Main.overview.visible || Main.sessionMode.isLocked) return false;
        const outputs = this.outputs(false);
        if (outputs.length < 2 || outputs.some(r => r.width <= 0 || r.height <= 0 || !inside(r, bounds)) ||
            Math.min(...outputs.map(r => r.x)) !== bounds.x || Math.min(...outputs.map(r => r.y)) !== bounds.y ||
            Math.max(...outputs.map(r => r.x + r.width)) !== bounds.x + bounds.width ||
            Math.max(...outputs.map(r => r.y + r.height)) !== bounds.y + bounds.height) return false;
        const scales = outputs.map((_, i) => global.display.get_monitor_scale(i));
        if (scales.some(s => ![1, 1.25, 1.5, 1.75, 2].includes(s))) return false;
        const factor = Math.max(...scales);
        const screens = outputs.sort((a,b) => a.x - b.x || a.y - b.y)
            .map(r => [r.x, r.y, r.width, r.height].join(',')).join(';');
        return layout === screens + '|' + [bounds.width * factor, bounds.height * factor].join(',');
    }

    PlaceDesktopAsync([id, x, y, width, height, layout], invocation) {
        const finish = ok => invocation.return_value(new GLib.Variant('(b)', [ok]));
        const bounds = {x, y, width, height};
        if (!this.desktopLayout(bounds, layout)) return finish(false);
        if (id === '') return finish(true); // Probe before mapping the selector.
        if (!/^[a-f0-9]{32}$/.test(id)) return finish(false);
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [invocation.get_sender()]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 500, null, (bus, result) => {
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    if (pid < 1 || !this.desktopLayout(bounds, layout)) return finish(false);
                    const candidates = global.get_window_actors().map(a => a.meta_window).filter(w =>
                        w && w.get_client_type() === Meta.WindowClientType.WAYLAND &&
                        w.get_pid() === pid && w.get_wm_class() === 'org.flypin.selector.i' + id);
                    if (candidates.length !== 1) return finish(false);
                    const w = candidates[0];
                    if (w.get_title() !== '选择截图区域' || w.get_window_type() !== Meta.WindowType.NORMAL ||
                        w.is_fullscreen() || w.decorated || w.get_transient_for() || w.minimized ||
                        !w.showing_on_its_workspace() || !w.located_on_workspace(global.workspace_manager.get_active_workspace()))
                        return finish(false);
                    const current = w.get_frame_rect();
                    if (current.width !== width || current.height !== height)
                        w.move_resize_frame(false, x, y, width, height);
                    else if (current.x !== x || current.y !== y)
                        w.move_frame(false, x, y);
                    const placed = w.get_frame_rect();
                    finish(inside(placed, bounds) && inside(bounds, placed) && this.desktopLayout(bounds, layout));
                } catch (e) {
                    console.warn('FlyPin desktop selector: ' + e.message);
                    finish(false);
                }
            });
    }

    PlaceSelectorAsync([id, x, y, width, height], invocation) {
        const finish = ok => invocation.return_value(new GLib.Variant('(b)', [ok]));
        if (!this.Available() || !/^[a-f0-9]{32}$/.test(id)) return finish(false);
        const sender = invocation.get_sender();
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [sender]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 500, null, (bus, result) => {
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    const screen = {x, y, width, height};
                    const index = this.monitor(screen);
                    if (index < 0 || pid < 1 || !this.Available()) return finish(false);
                    const windows = global.get_window_actors().map(a => a.meta_window).filter(w =>
                        w && w.get_client_type() === Meta.WindowClientType.WAYLAND &&
                        w.get_pid() === pid && w.get_wm_class() === 'org.flypin.selector.i' + id &&
                        w.get_title() === '选择截图区域' && w.is_fullscreen() && w.showing_on_its_workspace());
                    if (windows.length !== 1) return finish(false);
                    const selector = windows[0];
                    if (selector.get_monitor() !== index) {
                        selector.move_to_monitor(index);
                        return finish(false);
                    }
                    const rect = selector.get_frame_rect();
                    finish(inside(rect, screen) && inside(screen, rect));
                } catch (e) {
                    console.warn('FlyPin selector: ' + e.message);
                    finish(false);
                }
            });
    }

    AttachAsync(args, invocation) {
        this.attach(args, null, invocation);
    }

    AttachMonitorAsync([id, x, y, width, height, ...region], invocation) {
        this.attach([id, ...region], {x, y, width, height}, invocation);
    }

    attach([id, x, y, width, height], screen, invocation) {
        const finish = value => invocation.return_value(new GLib.Variant('(u)', [value]));
        if (!this.Available() || this.bar || !/^[a-f0-9]{32}$/.test(id) || width < 2 || height < 2) {
            finish(0);
            return;
        }
        const sender = invocation.get_sender();
        Gio.DBus.session.call('org.freedesktop.DBus', '/org/freedesktop/DBus',
            'org.freedesktop.DBus', 'GetConnectionUnixProcessID',
            new GLib.Variant('(s)', [sender]), new GLib.VariantType('(u)'),
            Gio.DBusCallFlags.NONE, 500, null, (bus, result) => {
                try {
                    const [pid] = bus.call_finish(result).deepUnpack();
                    if (!this.Available() || this.bar || pid < 1) return finish(0);
                    const bars = global.get_window_actors().map(a => a.meta_window).filter(w =>
                        w && w.get_client_type() === Meta.WindowClientType.WAYLAND &&
                        w.get_pid() === pid && w.get_wm_class() === 'org.flypin.scroll.i' + id &&
                        w.get_title() === 'FlyPin 滚动截图');
                    if (bars.length !== 1) return finish(0);
                    const index = this.monitor(screen);
                    if (index < 0) return finish(0);
                    this.bar = bars[0];
                    this.sender = sender;
                    const output = global.display.get_monitor_geometry(index);
                    this.screen = {x: output.x, y: output.y, width: output.width, height: output.height};
                    this.region = {x, y, width, height};
                    this.version = 0;
                    this.lastPlacement = null;
                    this.watch = Gio.bus_watch_name_on_connection(bus, sender, Gio.BusNameWatcherFlags.NONE,
                        null, () => this.release());
                    this.bar.connectObject('unmanaged', () => this.release(true),
                        'notify::title', () => this.release(), 'notify::minimized', () => this.release(),
                        'workspace-changed', () => this.workspaceChanged(), 'position-changed', () => this.invalidate(),
                        'size-changed', () => this.invalidate(), this);
                    Main.layoutManager.connectObject('monitors-changed', () => this.release(), this);
                    Main.overview.connectObject('showing', () => this.release(), this);
                    global.workspace_manager.connectObject('active-workspace-changed', () => this.release(), this);
                    if (!this.bar.is_above()) {
                        this.bar.make_above();
                        this.raised = true;
                    }
                    finish(this.update());
                } catch (e) {
                    console.warn('FlyPin scroll: ' + e.message);
                    if (this.sender === sender) this.release();
                    finish(0);
                }
            });
    }

    CheckAsync(_args, invocation) {
        let value = 0;
        if (this.sender === invocation.get_sender()) {
            try {
                value = this.update();
            } catch (e) {
                console.warn('FlyPin scroll: ' + e.message);
                this.release();
            }
        }
        invocation.return_value(new GLib.Variant('(u)', [value]));
    }

    workspaceChanged() {
        // Mutter can make a secondary-output window sticky synchronously
        // inside move_frame when workspaces are primary-only. A real
        // workspace switch is independently handled by workspace_manager.
        if (this.placing && this.bar?.located_on_workspace(global.workspace_manager.get_active_workspace()))
            return;
        this.release();
    }

    update() {
        const bar = this.bar, area = this.region, screen = this.screen;
        const index = this.monitor(screen);
        if (index < 0 || !this.Available() || !bar || bar.minimized ||
            (bar.is_on_all_workspaces() && index === global.display.get_primary_monitor()) ||
            !bar.located_on_workspace(global.workspace_manager.get_active_workspace()) ||
            !inside(area, screen)) return this.release();
        if (this.shades.length) return this.version;
        const work = bar.get_work_area_for_monitor(index);
        let rect = bar.get_frame_rect();
        const free = a => inside(a, work) && (a.x + a.width <= area.x || a.y + a.height <= area.y ||
            a.x >= area.x + area.width || a.y >= area.y + area.height);
        // Match ScrollToolbar.CapturePlacement on the first frame. Refit
        // when the attached preview grows, but preserve a clear user drag.
        const prior = this.lastPlacement;
        if (!prior || !free(rect) || (rect.x === prior.x && rect.y === prior.y &&
            (rect.width !== prior.width || rect.height !== prior.height))) {
            const right = work.x + work.width - rect.width, bottom = work.y + work.height - rect.height;
            const gap = 10, aligned = area.x + area.width - rect.width;
            const slot = [[aligned, area.y + area.height + gap], [aligned, area.y - rect.height - gap],
                [area.x + area.width + gap, area.y], [area.x - rect.width - gap, area.y],
                [work.x + gap, work.y + gap], [right - gap, work.y + gap],
                [work.x + gap, bottom - gap], [right - gap, bottom - gap],
                [right, bottom], [right, work.y], [work.x, bottom], [work.x, work.y]]
                .map(([x, y]) => [Math.max(work.x, Math.min(x, right)), Math.max(work.y, Math.min(y, bottom))])
                .find(([x, y]) => free({x, y, width: rect.width, height: rect.height}));
            if (!slot) return this.release();
            this.placing = true;
            try {
                bar.move_frame(false, ...slot);
            } finally {
                this.placing = false;
            }
            // Signals emitted during placement may already have revoked
            // the attachment. Never install actors after release.
            if (bar !== this.bar) return 0;
            if (!bar.located_on_workspace(global.workspace_manager.get_active_workspace())) return this.release();
            rect = bar.get_frame_rect();
        }
        if (!free(rect) || rect.width > 694 || rect.height > 620) return this.release();
        this.lastPlacement = rect;
        const windows = global.window_group;
        for (const p of cut(screen, area).flatMap(band => cut(band, rect))) {
            const shade = new St.Widget({reactive: false, can_focus: false,
                style: 'background-color: rgba(8,19,23,0.47);'});
            this.shades.push(shade);
            shade.set_position(p.x, p.y);
            shade.set_size(p.width, p.height);
            windows.get_parent().insert_child_above(shade, windows);
        }
        return ++this.version;
    }

    invalidate() {
        for (const actor of this.shades) actor.destroy();
        this.shades = [];
    }

    release(unmanaged = false) {
        this.invalidate();
        if (!this.bar) return 0;
        const bar = this.bar;
        this.bar = this.sender = null;
        if (this.watch) Gio.bus_unwatch_name(this.watch);
        this.watch = 0;
        bar.disconnectObject(this);
        Main.layoutManager.disconnectObject(this);
        Main.overview.disconnectObject(this);
        global.workspace_manager.disconnectObject(this);
        if (!unmanaged && this.raised && bar.is_above()) bar.unmake_above();
        this.raised = false;
        return 0;
    }

    destroy() {
        this.object.unexport();
        this.object = null;
        this.release();
    }
}

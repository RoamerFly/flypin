// Execute the shipped GNOME modules with isolated Shell and D-Bus doubles.
// Real Mutter placement, focus and key delivery require the nested desktop job.
import assert from "node:assert/strict";
import {readFileSync} from "node:fs";
import vm from "node:vm";

const base = new URL("../prototypes/Save/wayland/pin-above@flypin/", import.meta.url);
const read = file => readFileSync(new URL(file, base), "utf8");
const metadata = JSON.parse(read("metadata.json"));
assert.ok(metadata.version >= 7 && metadata["shell-version"].includes("50"));

function shell(modern = true) {
    let next = 0;
    const actors = new Set(), timers = new Map(), paths = new Map(), watches = new Map();
    const pending = [], changes = [], warnings = [], grabs = new Map(), allowed = new Set();
    const sources = [];
    class Signals {
        handlers = new Map();
        constructor() { sources.push(this); }
        connect(name, callback, owner) {
            this.handlers.set(++next, {name, callback, owner});
            return next;
        }
        disconnect(id) { assert.ok(this.handlers.delete(id)); }
        connectObject(...args) {
            const owner = args.pop();
            assert.ok(owner && args.length && !(args.length % 2));
            for (let i = 0; i < args.length; i += 2) this.connect(args[i], args[i+1], owner);
        }
        disconnectObject(owner) {
            for (const [id, h] of this.handlers) if (h.owner === owner) this.disconnect(id);
        }
        emit(name, ...args) {
            for (const [id, h] of [...this.handlers])
                if (name === h.name && this.handlers.has(id)) h.callback(this, ...args);
        }
    }
    const screen = {x:0, y:0, width:1280, height:800};
    const workspace = {};
    const display = Object.assign(new Signals(), {
        monitors:1, focus_window:null,
        get_n_monitors() { return this.monitors; },
        get_monitor_scale: () => 1, get_monitor_geometry: () => screen,
        grab_accelerator(key, flags) {
            assert.ok(["Escape", "Return"].includes(key) && flags === 3);
            if (key === this.busyKey || [...grabs.values()].includes(key)) return 0;
            grabs.set(++next, key);
            return next;
        },
        ungrab_accelerator(id) { assert.ok(grabs.delete(id)); },
    });
    const layout = new Signals();
    const Main = {layoutManager:layout, overview:new Signals(), sessionMode:{isLocked:false},
        wm:{allowKeybinding(id, mode) {
            if (mode === 1) allowed.add(id);
            else { assert.equal(mode, 0); assert.ok(allowed.delete(id)); }
        }}};
    const shades = new Set();
    let now=20_000_000;
    const writes=[];
    const clipboard={set_content(type,mime,bytes) {
        assert.equal(type,St.ClipboardType.CLIPBOARD);
        assert.equal(mime,"image/png");
        assert.ok(bytes instanceof GLib.Bytes);
        writes.push(bytes.data);
    }};
    const St = {ClipboardType:{CLIPBOARD:1},Clipboard:{get_default:()=>clipboard},Widget:class {
        constructor(props) { assert.ok(!props.reactive && !props.can_focus); }
        set_position() {}
        set_size(w,h) { assert.ok(w > 0 && h > 0); }
        destroy() { assert.ok(shades.delete(this)); }
    }};
    const global = {
        display, window_manager:new Signals(),
        workspace_manager:Object.assign(new Signals(), {get_active_workspace:() => workspace}),
        window_group:{get_parent:() => ({insert_child_above:shade => shades.add(shade)})},
        get_window_actors:() => [...actors].map(meta_window => ({meta_window})),
    };
    class Window extends Signals {
        type = 0; above = false; fullscreen = false; client = 1; showing = true;
        rect = {x:10,y:40,width:180,height:120};
        get_pid() { return this.pid; }
        get_title() { return this.title; }
        get_wm_class() { return this.app; }
        get_client_type() { return this.client; }
        get_window_type() { return this.type; }
        is_above() { return this.above; }
        make_above() { this.above = true; }
        unmake_above() { this.above = false; }
        is_fullscreen() { return this.fullscreen; }
        showing_on_its_workspace() { return this.showing; }
        get_workspace() { return workspace; }
        get_monitor() { return 0; }
        is_on_all_workspaces() { return false; }
        located_on_workspace(w) { return w === workspace; }
        get_work_area_for_monitor() { return screen; }
        get_frame_rect() { return {...this.rect}; }
        move_frame(user,x,y) { Object.assign(this.rect,{x,y}); this.emit("position-changed"); }
        close() { actors.delete(this); this.emit("unmanaged"); this.handlers.clear(); }
    }
    if (modern) Window.prototype.set_type = function(type) { this.type = type; };
    const Meta = {Window, WindowType:{NORMAL:0,DOCK:1}, WindowClientType:{WAYLAND:1},
        KeyBindingFlags:{TRIGGER_RELEASE:1,IGNORE_AUTOREPEAT:2}, external_binding_name_for_action:id=>id};
    const GLib = {
        PRIORITY_DEFAULT:0, SOURCE_REMOVE:false, SOURCE_CONTINUE:true,
        get_monotonic_time:()=>now,
        Bytes:class {
            constructor(data) {
                assert.ok(data instanceof Uint8Array);
                this.data=data.slice();
            }
        },
        Source:{remove(id) { assert.ok(timers.delete(id)); }},
        timeout_add(priority, ms, callback) { timers.set(++next, {ms,callback}); return next; },
        timeout_add_seconds(priority, seconds, callback) { return GLib.timeout_add(priority, seconds*1000, callback); },
        Variant:class {
            constructor(type, values) { this.type=type; this.values=values; }
            deepUnpack() { return this.values; }
        },
        VariantType:class { constructor(type) { this.type=type; } },
    };
    const session = {
        call(bus,path,iface,method,arg,result,flags,timeout,cancel,done) {
            assert.deepEqual([bus,path,iface,method,arg.type,result.type],["org.freedesktop.DBus",
                "/org/freedesktop/DBus","org.freedesktop.DBus","GetConnectionUnixProcessID","(s)","(u)"]);
            assert.ok(timeout > 0 && timeout <= 500);
            const sender = arg.deepUnpack()[0];
            const pid = new Map([[":1.1",5],[":1.2",6],[":1.3",5]]).get(sender);
            pending.push(() => done(session, new GLib.Variant("(u)",[pid])));
        },
        call_finish(result) { return result; },
        emit_signal(to,path,iface,name,value) {
            assert.deepEqual([path,iface,name,value.type],["/org/flypin/Fullscreen","org.flypin.Fullscreen","Change","(u)"]);
            changes.push([to,value.deepUnpack()[0]]);
        },
    };
    const Gio = {
        DBus:{session}, DBusCallFlags:{NONE:0}, BusNameWatcherFlags:{NONE:0},
        DBusExportedObject:{wrapJSObject(xml, object) {
            let path;
            return {
                export(bus,key) {
                    assert.equal(bus,session);
                    assert.ok(!paths.has(key) && xml.includes('interface name="'+key.slice(1).replaceAll("/",".")+'"'));
                    paths.set(path=key, {xml,object});
                },
                unexport() { assert.ok(paths.delete(path)); },
            };
        }},
        bus_watch_name_on_connection(bus,name,flags,appeared,vanished) {
            assert.equal(bus,session);
            watches.set(++next,{name,vanished});
            return next;
        },
        bus_unwatch_name(id) { assert.ok(watches.delete(id)); },
    };
    const context = vm.createContext({global, GLib, Gio, Meta, Main, St, Uint8Array, Shell:{ActionMode:{NORMAL:1,NONE:0}},
        Extension:class {}, console:{warn:text=>warnings.push(text)}});
    for (const [file,klass] of [["recording","RecordingLayer"],["scroll","ScrollLayer"],
        ["fullscreen","FullscreenLayer"],["extension","PinAbove"]]) {
        const source = read(file+".js").replace(/^import .*$/gm,"").replace(/export (default )?class /g,"class ");
        context[klass] = vm.runInContext("(() => {\n"+source+"\nreturn "+klass+"; })()",context,{filename:file+".js"});
    }
    const extension = new context.PinAbove();
    extension.enable();
    function mapped(pid,app,title,props={}) {
        const w = Object.assign(new Window(),{pid,app,title},props);
        actors.add(w);
        display.emit("window-created",w);
        global.window_manager.emit("map",{meta_window:w});
        return w;
    }
    function invoke(iface,method,args,sender=":1.1",delayed=false) {
        const {object,xml} = paths.get("/org/flypin/"+iface);
        assert.ok(xml.includes('method name="'+method+'"'));
        let result;
        object[method+"Async"](args,{get_sender:()=>sender,return_value(value) {
            assert.equal(result,undefined);
            assert.equal(value.type,["Begin","Place","CopyPng"].includes(method)?"(b)":"(u)");
            [result] = value.deepUnpack();
        }});
        const finish = () => {
            pending.shift()?.();
            assert.notEqual(result,undefined,method+" missing reply");
            return result;
        };
        return delayed ? finish : finish();
    }
    function expire(ms) {
        for (const [id,t] of [...timers]) if (t.ms===ms && timers.has(id) && !t.callback()) timers.delete(id);
    }
    function vanish(sender) {
        const size = watches.size;
        for (const w of [...watches.values()]) if (w.name===sender) w.vanished();
        assert.ok(watches.size < size);
    }
    function release() {
        assert.equal(grabs.size,0,"accelerators still grabbed");
        assert.equal(allowed.size,0,"accelerators still allowed");
    }
    function disable() {
        extension.disable();
        release();
        assert.deepEqual([paths.size,watches.size,timers.size,shades.size],[0,0,0,0]);
        for (const s of sources) assert.equal(s.handlers.size,0,"leftover Shell or window signal");
    }
    function focus(w) { display.focus_window=w; display.emit("notify::focus-window"); }
    function source(pid=6) {
        const w = mapped(pid,"test","test",{fullscreen:true});
        focus(w);
        return w;
    }
    return {display,layout,source,mapped,focus,invoke,vanish,expire,release,disable,
        paths,changes,warnings,grabs,allowed,watches,timers,shades,
        writes,advance:us=>now+=us,
        copy:(data,sender=":1.1")=>invoke("Fullscreen","CopyPng",[data],sender),
        begin:(chat=false,sender=":1.1")=>invoke("Fullscreen","Begin",[chat],sender),
        selector:(pid=5,props={})=>mapped(pid,"org.flypin.selector","选择截图区域",props),
        question:()=>mapped(5,"org.flypin.question","FlyPin · 截图问答")};
}

// Keep the original two-pin, different-process, 1.5 s handoff assertions.
for (const modern of [false,true]) {
    const s = shell(modern);
    assert.equal(s.paths.has("/org/flypin/Fullscreen"),modern);
    const pin = (pid,id,app="org.flypin.pin") => s.mapped(pid,app,"FlyPin 贴图 · "+id);
    const one="12345678abcd", two="23456789abcd";
    const a=pin(5,one), b=pin(5,two);
    a.move_frame(true,144,110);
    b.move_frame(true,310,205);
    a.close(); b.close();
    assert.equal(s.timers.size,2);
    const position = w=>[w.rect.x,w.rect.y];
    const foreign=pin(6,one);
    assert.deepEqual(position(foreign),[10,40]);
    assert.equal(pin(5,one,"other.app").above,false);
    const bb=pin(5,two), aa=pin(5,one);
    assert.deepEqual(position(bb),[310,205]);
    assert.deepEqual(position(aa),[144,110]);
    assert.equal(s.timers.size,0);
    bb.close();
    s.expire(1500);
    assert.deepEqual(position(pin(5,two)),[10,40]);
    foreign.close();
    assert.equal(s.timers.size,1);
    s.disable();
    assert.equal(aa.above,false);
}
console.log("PASS independent pins, per-process restoration, expiry, legacy and modern teardown");

{
    const s=shell(), id="12345678".repeat(4);
    const ink=s.mapped(5,"org.flypin.ink.i"+id,"录制标注");
    const bar=s.mapped(5,"org.flypin.controls.i"+id,"FlyPin · 录屏");
    const params=[id,50,60,180,120];
    assert.equal(s.invoke("Recording","Place",params,":1.2"),false);
    assert.equal(s.invoke("Recording","Place",params),true);
    assert.ok(ink.above && bar.above);
    const scroll=s.mapped(5,"org.flypin.scroll.i"+id,"FlyPin 滚动截图");
    assert.equal(s.invoke("Scroll","Attach",params,":1.2"),0);
    assert.equal(s.invoke("Scroll","Attach",params),1);
    assert.ok(scroll.above && s.shades.size>0);
    assert.equal(s.invoke("Scroll","Check",[],":1.3"),0);
    s.vanish(":1.1");
    assert.ok(!scroll.above && s.shades.size===0);
    s.disable();
    assert.ok(!ink.above && !bar.above);
}
console.log("PASS recording and scroll D-Bus ownership, disconnect and disable");

{
    const s=shell();
    assert.equal(s.begin(),false);
    const origin=s.source();
    assert.equal(s.begin(false,":1.2"),false);
    s.display.monitors=2;
    assert.equal(s.begin(),false);
    s.display.monitors=1;
    assert.equal(s.begin(),true);
    const foreign=s.selector(6), x11=s.selector(5,{client:0});
    assert.ok(!foreign.above && !x11.above);
    s.release();
    const picker=s.selector(5,{title:""});
    picker.title="选择截图区域";
    picker.emit("notify::title");
    assert.ok(picker.type===1 && picker.above);
    assert.deepEqual([...s.grabs.values()],["Escape","Return"]);
    assert.deepEqual([...s.allowed],[...s.grabs.keys()]);
    s.display.emit("accelerator-activated",999);
    for (const id of s.grabs.keys()) {
        s.display.emit("accelerator-activated",id);
        s.display.emit("accelerator-deactivated",id);
    }
    origin.fullscreen=false;
    origin.emit("notify::fullscreen");
    s.release();
    assert.ok(picker.type===0 && !picker.above);
    assert.deepEqual(s.changes,[1,2,3,4,5,0].map(n=>[":1.1",n]));
    origin.fullscreen=true;
    origin.emit("notify::fullscreen");
    s.release();
    s.vanish(":1.1");
    s.disable();
}

for (const action of ["timeout","unmanaged","disconnected","busy","disable"]) {
    const s=shell();
    s.source();
    assert.equal(s.begin(),true);
    if (action==="timeout") {
        s.expire(5000);
        assert.equal(s.watches.size,0);
        assert.equal(s.timers.size,0);
        assert.deepEqual(s.changes,[[":1.1",0]]);
    } else if (action==="busy") {
        s.display.busyKey="Return";
    }
    const w=s.selector(5,{above:true});
    if (action==="busy") {
        assert.ok(s.warnings.some(text=>text.includes("shortcut unavailable")));
        assert.deepEqual(s.changes,[[":1.1",0]]);
    } else if (action!=="timeout") {
        assert.equal(w.type,1);
        if (action==="unmanaged") w.close();
        if (action==="disconnected") s.vanish(":1.1");
    }
    if (action!=="disable") s.release();
    s.disable();
    if (action==="timeout") assert.deepEqual(s.changes,[[":1.1",0]]);
    if (action!=="unmanaged") assert.ok(w.type===0 && w.above,"lost existing above state");
}
{
    const s=shell();
    s.source();
    const finish=s.invoke("Fullscreen","Begin",[false],":1.1",true);
    s.disable();
    assert.equal(finish(),false);
}
console.log("PASS selector PID, paired keys, expiry, window/owner loss, failed grab and late D-Bus reply");

{
    const s=shell(), chat=s.question();
    assert.ok(chat.above);
    const foreign=s.selector(6);
    assert.ok(chat.above);
    const picker=s.selector();
    assert.ok(!chat.above);
    picker.close();
    assert.ok(chat.above);
    foreign.close();
    assert.equal(s.begin(true),false);
    s.source();
    s.release();
    assert.equal(chat.type,1);
    s.focus(null);
    assert.ok(chat.type===0 && chat.above);
    s.disable();
    assert.ok(!chat.above);
}
console.log("PASS question handoff, no question shortcuts, normal above state restored");

// A display change need not change focus or the fullscreen property. Mouse
// and keyboard input must nevertheless return to the original application.
{
    const s=shell();
    s.source();
    assert.equal(s.begin(),true);
    const picker=s.selector();
    assert.equal(s.grabs.size,2);
    s.display.monitors=2;
    s.layout.emit("monitors-changed");
    s.release();
    assert.ok(picker.type===0 && !picker.above);
    assert.deepEqual(s.changes,[[":1.1",1],[":1.1",0]]);
    s.display.monitors=1;
    s.layout.emit("monitors-changed");
    s.release();
    s.disable();
}

// TryOpen precedes Show: the fullscreen layer sees window-created before
// QuestionLayer sees map. QuestionLayer must still own and yield its raise.
{
    const s=shell();
    s.source();
    assert.equal(s.begin(true),true);
    const chat=s.question();
    assert.ok(chat.type===1 && chat.above);
    const picker=s.selector();
    assert.equal(chat.above,false);
    picker.close();
    assert.equal(chat.above,true);
    s.focus(null);
    assert.ok(chat.type===0 && chat.above);
    assert.deepEqual(s.changes,[[":1.1",1],[":1.1",0]]);
    s.release();
    s.disable();
    assert.ok(!chat.above);
}
console.log("PASS monitor hotplug releases keys and pre-map question yields to selection");

// Begin can succeed before a selector has mapped or supplied its title.
// Invalidate that preflight even when the next focused window is fullscreen.
for (const reason of ["lost-focus","replaced-source"]) {
    const s=shell(), original=s.source();
    assert.equal(s.begin(),true);
    const delayed=reason==="replaced-source" ? s.selector(5,{title:""}) : null;
    if (delayed) s.source(7);
    else s.focus(null);
    assert.deepEqual(s.changes,[[":1.1",0]]);
    assert.equal(s.watches.size,0);
    assert.equal(s.timers.size,0);
    const picker=delayed ?? s.selector();
    picker.title="选择截图区域";
    picker.emit("notify::title");
    s.focus(original);
    s.expire(5000);
    assert.ok(picker.type===0 && !picker.above);
    s.release();
    s.disable();
    assert.deepEqual(s.changes,[[":1.1",0]]);
}
console.log("PASS pending selector reset exactly once on focus loss, source replacement and timeout");

// Exercise the D-Bus payload and dispatch the same accelerator callbacks
// as Shell. These are test bytes only, never a read of the host clipboard.
const png=Uint8Array.of(137,80,78,71,13,10,26,10,0,17,255);
const limit=32*1024*1024;
function panel() {
    const s=shell();
    const origin=s.source();
    assert.equal(s.begin(),true);
    const picker=s.selector();
    const keys=Object.fromEntries([...s.grabs].map(([id,key])=>[key,id]));
    function tap(key) {
        s.display.emit("accelerator-activated",keys[key]);
        s.display.emit("accelerator-deactivated",keys[key]);
    }
    return {s,origin,picker,keys,tap};
}
{
    const {s,keys,tap,picker}=panel();
    const {xml}=s.paths.get("/org/flypin/Fullscreen");
    const method=xml.match(/<method name="CopyPng">([\s\S]*?)<\/method>/)?.[1];
    assert.ok(method?.includes('type="ay"') && method.includes('type="b"'));
    assert.equal(s.copy(png),false);
    tap("Escape");
    assert.equal(s.copy(png),false);
    s.display.emit("accelerator-deactivated",keys.Return);
    assert.equal(s.copy(png),false);
    s.display.emit("accelerator-activated",keys.Return);
    assert.equal(s.copy(png),false);
    s.advance(1_000_000);
    s.display.emit("accelerator-deactivated",keys.Return);
    picker.close(); // Encoding finishes after the selector has closed.
    s.release();
    assert.equal(s.copy(png,":1.2"),false);
    assert.equal(s.copy(png,":1.3"),false); // same process, different connection
    assert.equal(s.writes.length,0);
    s.advance(4_999_999);
    assert.equal(s.copy(png),true);
    assert.equal(s.copy(png),false);
    assert.deepEqual(s.writes,[png]);
    s.disable();
}
{
    const s=shell();
    s.source();
    assert.equal(s.begin(true),true);
    s.question();
    assert.equal(s.copy(png),false);
    assert.equal(s.writes.length,0);
    s.disable();
}
for (const reason of ["timeout","focus","fullscreen","monitors","disconnected","signature","truncated","oversized","limit"]) {
    const {s,origin,tap}=panel();
    tap("Return");
    let data=png.slice();
    switch (reason) {
        case "timeout": s.advance(5_000_001); break;
        case "focus": s.source(7); s.focus(origin); break;
        case "fullscreen": origin.fullscreen=false; break;
        case "monitors": s.display.monitors=2; break;
        case "disconnected": s.vanish(":1.1"); break;
        case "signature": data[7]^=1; break;
        case "truncated": data=data.slice(0,8); break;
        case "oversized": case "limit":
            data=new Uint8Array(limit+Number(reason==="oversized"));
            data.set(png); data[data.length-1]=42;
            break;
    }
    // A vanished name cannot make another call. Even a newly connected
    // client of the same process must not inherit the old grant.
    assert.equal(s.copy(data,reason==="disconnected"?":1.3":":1.1"),reason==="limit",reason);
    if (reason==="signature") assert.equal(s.copy(png),false);
    assert.deepEqual(s.writes,reason==="limit"?[data]:[],reason);
    s.disable();
}
console.log("PASS one PNG after Return release, same connection, original fullscreen, 5 s and 32 MiB bounds");

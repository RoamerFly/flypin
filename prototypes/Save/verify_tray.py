"""Private D-Bus tray host. Trigger the real desktop icon and exported menu."""
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import time
from gi.repository import Gio, GLib
import office_x11 as ui
import file_card_x11 as cards
import text_pin_x11 as text_pins
import gif_pin_x11 as gifs
import effects_x11 as effects
import crop_x11 as crop
import ink_x11 as ink

home = ui.launch(timeout=360)
bus = Gio.bus_get_sync(Gio.BusType.SESSION)
watcher = "org.kde.StatusNotifierWatcher"
item = "org.kde.StatusNotifierItem"
props = "org.freedesktop.DBus.Properties"
dbus = "org.freedesktop.DBus"
dbus_path = "/org/freedesktop/DBus"
menu_interface = "com.canonical.dbusmenu"
registered = []
V = GLib.Variant
node = Gio.DBusNodeInfo.new_for_xml("""<node>
<interface name="org.kde.StatusNotifierWatcher">
<method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
<property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
<property name="ProtocolVersion" type="i" access="read"/>
<property name="RegisteredStatusNotifierItems" type="as" access="read"/>
</interface></node>""")


def call(name, path, interface, method, args=None):
    return bus.call_sync(name,path,interface,method,args,None,0,4000,None).unpack()


def receive(conn,sender,path,interface,method,args,reply):
    value, = args.unpack()
    print("register",sender,value)
    registered.append((sender,value) if value.startswith("/") else (value,"/StatusNotifierItem"))
    reply.return_value(V("()",()))


def prop(conn,sender,path,interface,key):
    return {"IsStatusNotifierHostRegistered":V("b",True), "ProtocolVersion":V("i",0),
            "RegisteredStatusNotifierItems":V("as",[name+path for name,path in registered])}[key]


def wait_for(predicate):
    end = time.monotonic()+12
    while not predicate():
        assert time.monotonic()<end,registered
        GLib.MainContext.default().iteration(False)
        time.sleep(.02)


def wait_for_item(process, count):
    # RegisterStatusNotifierItem may reach the watcher before the service
    # acquires its well-known name. Require the actual child to own it.
    def ready():
        assert process.poll() is None, process.returncode
        assert len(registered) <= count, registered
        return len(registered) == count and call(
            dbus, dbus_path, dbus, "NameHasOwner", V("(s)", (registered[-1][0],))
        )[0]

    wait_for(ready)
    name, path = registered[-1]
    owner, = call(dbus, dbus_path, dbus, "GetConnectionUnixProcessID", V("(s)", (name,)))
    assert owner == process.pid, (owner, process.pid)
    return name, path


assert call(dbus,dbus_path,dbus,"RequestName",V("(su)",(watcher,4)))==(1,)
bus.register_object("/StatusNotifierWatcher",node.interfaces[0],receive,prop)
recorder = os.getenv("FLYPIN_TRAY_RECORDER")
if recorder:
    shutil.copytree(recorder,"env/recorder")
    Path("env/bin").mkdir()
    shutil.copy2("/usr/bin/ffmpeg","env/bin/ffmpeg")
    session = Path(".FlyPin-"+"a"*32)
    session.mkdir()
    damaged = session/"clip-000000.mkv"
    damaged.write_bytes(b"incomplete session")

with sp.Popen(["./FlyPin.Save"]) as app:
    try:
        _,editor_width,editor_height,editor_x,editor_y = ui.window("保存图片")
        name,path = wait_for_item(app, 1)
        ui.flush(.6)
        values, = call(name,path,props,"GetAll",V("(s)",(item,)))
        assert values["Status"]=="Active" and values["Title"].startswith("FlyPin")
        assert any(w>0 and h>0 and len(data)==4*w*h and any(data) for w,h,data in values["IconPixmap"])
        menu = values["Menu"]
        version,layout = call(name,menu,menu_interface,"GetLayout",V("(iias)",(0,-1,["label","enabled"])))
        actions = {values["label"]:index for index,values,_ in layout[2] if "label" in values}

        # office_x11 runs a standalone copy with live window pins and no update host.
        expected = [
            "截图", "自定义 / 延时截图", "截图并复制", "打开 FlyPin", "截图问答", "贴出剪贴板内容", "打开图片为贴图…", "实时窗口贴图",
            "多图拼接…  Ctrl+J", "网页录课…", "剪辑录屏…  Ctrl+Shift+J", "打印图片…  Ctrl+P",
            "截图历史", "贴图组", "恢复上次关闭的贴图", "关闭全部贴图", "找回贴图", "重新注册快捷键", "设置与关于…  Alt+S", "退出 FlyPin"
        ]
        labels = [values["label"] for _, values, _ in layout[2] if "label" in values]
        assert labels == expected, labels

        def click(label):
            call(name,menu,menu_interface,"Event",V("(isvu)",(actions[label],"clicked",V("s",""),0)))
            ui.flush(.5)

        # The disposable profile starts with registration off. A manual retry
        # must leave that choice off and must not persist new bindings.
        shortcut_only = os.getenv("FLYPIN_TRAY_SHORTCUT_ONLY") == "1"
        if shortcut_only:
            status_box = editor_x + editor_width - 350, editor_y + editor_height - 135, 320, 66
            before = ui.grab_area(*status_box)
        click("重新注册快捷键")
        assert not (Path("env/data/global-f1").exists() or Path("env/data/shortcuts.json").exists())
        if shortcut_only:
            assert app.poll() is None
            assert ui.grab_area(*status_box).tobytes() != before.tobytes(), "Missing disabled shortcut feedback"
            click("退出 FlyPin")
            assert app.wait(timeout=8) == 0
            print("PASS tray shortcut retry leaves disabled disposable profile unchanged")
            raise SystemExit(0)

        call(name,path,item,"Activate",V("(ii)",(80,80)))
        picker,*_ = ui.window("选择截图区域")
        click("截图")
        assert ui.window("选择截图区域")[0]==picker
        ui.x.XSetInputFocus(ui.d,picker,2,0)
        ui.flush()
        sp.run(["xdotool","key","Escape"],check=True)
        ui.window("保存图片")
        click("打开 FlyPin")
        editor = ui.window("保存图片")[0]
        def forward(command):
            sp.run(["./FlyPin.Save",command],check=True,timeout=9)
            ui.flush(.3)

        def custom():
            dialog = ui.window("自定义 / 延时截图")[0]
            click("截图并复制")
            assert ui.window("自定义 / 延时截图")[0] == dialog
            cards.key(dialog,"Escape")
            assert ui.window("保存图片")[0] == editor

        def copy(color):
            target = ui.x.XCreateSimpleWindow(ui.d,ui.x.XDefaultRootWindow(ui.d),60,80,180,90,0,0,color)
            ui.x.XMapWindow(ui.d,target)
            ui.flush(.3)
            return target

        def select_copy(rgb):
            picker = ui.window("选择截图区域")[0]
            click("自定义 / 延时截图")
            assert ui.window("选择截图区域")[0] == picker
            ui.move(70,90)
            ui.button(1,1)
            ui.move(230,160)
            ui.button(1,0)
            assert ui.window("保存图片")[0] == editor
            png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
            pixels = ui.Image.open(io.BytesIO(png)).convert("RGB")
            assert pixels.size == (160,70) and pixels.getcolors() == [(11200,rgb)],pixels.getcolors()
            assert len(registered) == 1

        click("自定义 / 延时截图")
        custom()
        forward("--capture-custom")
        custom()
        first = copy(0x8844cc)
        click("截图并复制")
        select_copy((136,68,204))
        ui.x.XDestroyWindow(ui.d,first)
        second = copy(0x224488)
        forward("--capture-copy")
        select_copy((34,68,136))
        ui.x.XDestroyWindow(ui.d,second)
        assert len(list(Path("env/data/history").glob("*.flypin"))) == 2
        print("PASS custom and copy via tray and forwarded commands, exact pixels, one owner, busy actions ignored")
        if recorder:
            editor,*_ = ui.window("保存图片")
            ui.x.XSetInputFocus(ui.d,editor,2,0)
            ui.flush()
            sp.run(["xdotool","key","ctrl+shift+e"],check=True)
            dialog,w,h,x,y = ui.window("恢复录屏")
            ui.flush(.4)
            ui.click(x+w-72,y+h-39)
            error = "恢复录屏 · 未完成"
            assert ui.window(error)[0]==dialog
            click("退出 FlyPin")
            click("自定义 / 延时截图")
            picker,*_ = ui.window("选择截图区域")
            ui.x.XSetInputFocus(ui.d,picker,2,0)
            ui.flush()
            sp.run(["xdotool","key","Escape"],check=True)
            ui.flush(.5)
            same,w,h,x,y = ui.window(error)
            assert same==dialog
            ui.move(x+10,y+10)
            ui.flush(.4)
            before = ui.grab_area(x,y,w,h)
            click("截图并复制")
            ui.window("选择截图区域")
            ui.move(x+w,y+h)
            ui.button(1,1)
            ui.move(x,y)
            ui.button(1,0)
            assert ui.window("已复制截图")[0]==dialog
            png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=6)
            after = ui.Image.open(io.BytesIO(png)).convert("RGB")
            assert after.size==before.size and after.tobytes()==before.tobytes()
            assert damaged.read_bytes()==b"incomplete session"
            print("PASS tray recovery error, exit ignored, cancel, retry and exact crop",w,h)
            ui.x.XSetInputFocus(ui.d,dialog,2,0)
            ui.flush()
            sp.run(["xdotool","key","Escape"],check=True)
            ui.flush(.5)
        for bad in (b"broken", (32769, 4)):
            path = home/"invalid.png"
            if isinstance(bad, bytes):
                path.write_bytes(bad)
            else:
                ui.Image.new("RGBA",bad,"teal").save(path)
            sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(path)],check=True)
            click("贴出剪贴板内容")
            assert app.poll() is None, bad
            assert "FlyPin 贴图" not in sp.check_output(["xwininfo","-root","-tree"]).decode(), bad
        print("PASS tray rejected malformed and over-width PNG without creating pins")
        sample = ui.Image.new("RGBA",(210,125),"orange")
        sample.paste((0,255,0,128),(10,8,80,90))
        sample.paste((0,0,0,0),(150,16,190,64))
        sample.save(home/"sample.png")
        sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(home/"sample.png")],check=True)
        click("贴出剪贴板内容")
        pin,*_ = ui.window("FlyPin 贴图")

        ui.x.XSetInputFocus(ui.d,pin,2,0)
        ui.flush()
        sp.run(["xdotool","key","ctrl+s"],check=True)
        store = Path("env/data/pin-prototype")
        wait_for(lambda:len(list(store.glob("*.png")))==1)
        with ui.Image.open(next(store.glob("*.png"))) as saved:
            assert saved.size==sample.size and saved.convert("RGBA").tobytes()==sample.tobytes()
        sp.run(["xdotool","key","ctrl+s"],check=True)
        wait_for(lambda:not list(store.glob("*.png")))
        print("PASS tray paste after errors, exact RGBA including alpha 0 and 128, forget pin")

        click("截图历史")
        archive,*_ = ui.window("FlyPin · 截图历史")
        ui.x.XSetInputFocus(ui.d,archive,2,0)
        ui.flush()
        sp.run(["xdotool","key","Escape"],check=True)
        wait_for(lambda:"FlyPin · 截图历史" not in sp.check_output(["xwininfo","-root","-tree"]).decode())
        print("PASS tray opens history and Escape dismisses it")

        click("贴图组")
        manager,*_=ui.window("贴图组")
        ui.x.XSetInputFocus(ui.d,manager,2,0)
        ui.flush()
        sp.run(["xdotool","key","Escape"],check=True)
        ui.flush(.4)
        assert not list(store.glob("*.png"))
        print("PASS tray group manager leaves temporary pin unpersisted")

        def wheel():
            xid,w,h,x,y = ui.window("FlyPin 贴图")
            assert xid==pin
            ui.move(x+w//2,y+h//2)
            ui.button(4,1)
            ui.button(4,0)
            ui.flush()
            return ui.window("FlyPin 贴图")[1]-w

        assert wheel()>0
        ui.x.XSetInputFocus(ui.d,pin,2,0)
        ui.flush()
        sp.run(["xdotool","key","p"],check=True)
        ui.flush(.4)
        assert wheel()==0
        click("找回贴图")
        assert wheel()>0
        print("PASS tray clipboard and recovery, mouse wheel before/during/after passthrough")
        click("截图问答")
        question,*_ = ui.window("截图问答")
        click("截图问答")
        current,w,h,x,y = ui.window("截图问答")
        assert current==question
        if shutil.which("ffmpeg"):
            # First accepted thumbnail must occupy the leftmost slot, even
            # after a paste that exceeded the file image dimension limit.
            ui.x.XSetInputFocus(ui.d,question,2,0)
            ui.flush()
            ui.Image.new("RGB",(70,44),(225,15,200)).save(home/"accepted.png")
            for file in ("invalid.png","accepted.png"):
                sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(home/file)],check=True)
                sp.run(["xdotool","key","ctrl+shift+v"],check=True)
                ui.flush(.6)
            left = ui.grab_area(x+20,y+80,90,h-160)
            pixels = left.get_flattened_data() if hasattr(left,"get_flattened_data") else left.getdata()
            assert sum(1 for r,g,b in pixels if r>205 and g<35 and b>180)>2000
            print("PASS question paste after oversized PNG, first thumbnail in leftmost slot")
        cards.key(pin,"Escape")
        state = cards.paste_files(home,click,wait_for)
        click("退出 FlyPin")
        assert app.wait(timeout=8)==0
        wait_for(lambda:not call(dbus,dbus_path,dbus,"NameHasOwner",V("(s)",(name,)))[0])
        assert len(registered)==1,registered
        print("PASS tray capture activation, no duplicate, question reuse, exit cleanup")
    finally:
        if app.poll() is None:
            app.terminate()

def restart(count,check,*,crash=False):
    global name,path,menu,actions
    with sp.Popen(["./FlyPin.Save"]) as restarted:
        try:
            name,path = wait_for_item(restarted, count)
            menu = call(name,path,props,"GetAll",V("(s)",(item,)))[0]["Menu"]
            _,layout = call(name,menu,menu_interface,"GetLayout",V("(iias)",(0,-1,["label","enabled"])))
            actions = {values["label"]:index for index,values,_ in layout[2] if "label" in values}
            result = check()
            if crash:
                restarted.kill()
                assert restarted.wait(timeout=8)<0
                wait_for(lambda:not call(dbus,dbus_path,dbus,"NameHasOwner",V("(s)",(name,)))[0])
            else:
                click("退出 FlyPin")
                assert restarted.wait(timeout=8)==0
            return result
        finally:
            if restarted.poll() is None:
                restarted.terminate()


def second_session():
    cards.restored_card(state,wait_for)
    return text_pins.check(click)


def third_session():
    text_pins.restore(saved_color)
    return gifs.animate(home,click)


saved_color = restart(2,second_session)
animated = restart(3,third_session)
updated = restart(4,lambda:gifs.change_pause(animated),crash=True)
frozen = restart(5,lambda:gifs.resume(updated))


def sixth_session():
    gifs.frozen(frozen)
    return effects.check(home,click)


def seventh_session():
    effects.restore(edited)
    return crop.check(home,click)


edited = restart(6,sixth_session)
cropped = restart(7,seventh_session)
raw = restart(8,lambda:crop.restore(cropped))
crop.damage_record()


def ninth_session():
    crop.recover(raw)
    return ink.check(home,click)


annotated = restart(9,ninth_session)
restart(10,lambda:ink.restore(annotated))

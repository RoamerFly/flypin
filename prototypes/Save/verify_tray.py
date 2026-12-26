"""Private D-Bus tray host. Trigger the real desktop icon and exported menu."""
import io
import os
from pathlib import Path
import shutil
import subprocess as sp
import time
from gi.repository import Gio, GLib
import office_x11 as ui

home = ui.launch()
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
        ui.window("保存图片")
        wait_for(lambda: registered)
        ui.flush(.6)
        name,path = registered[0]
        values, = call(name,path,props,"GetAll",V("(s)",(item,)))
        assert values["Status"]=="Active" and values["Title"].startswith("FlyPin")
        assert any(w>0 and h>0 and len(data)==4*w*h and any(data) for w,h,data in values["IconPixmap"])
        menu = values["Menu"]
        version,layout = call(name,menu,menu_interface,"GetLayout",V("(iias)",(0,-1,["label","enabled"])))
        actions = {values["label"]:index for index,values,_ in layout[2] if "label" in values}

        assert list(actions)==["截图","打开 FlyPin","截图问答","贴出剪贴板内容","找回贴图","退出 FlyPin"]

        def click(label):
            call(name,menu,menu_interface,"Event",V("(isvu)",(actions[label],"clicked",V("s",""),0)))
            ui.flush(.5)

        call(name,path,item,"Activate",V("(ii)",(80,80)))
        picker,*_ = ui.window("选择截图区域")
        click("截图")
        assert ui.window("选择截图区域")[0]==picker
        ui.x.XSetInputFocus(ui.d,picker,2,0)
        ui.flush()
        sp.run(["xdotool","key","Escape"],check=True)
        ui.window("保存图片")
        click("打开 FlyPin")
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
            click("截图")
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
            click("截图")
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
        ui.Image.new("RGB",(210,125),"orange").save(home/"sample.png")
        sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(home/"sample.png")],check=True)
        click("贴出剪贴板内容")
        pin,*_ = ui.window("FlyPin 贴图")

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
        assert ui.window("截图问答")[0]==question
        click("退出 FlyPin")
        assert app.wait(timeout=8)==0
        wait_for(lambda:not call(dbus,dbus_path,dbus,"NameHasOwner",V("(s)",(name,)))[0])
        assert len(registered)==1,registered
        print("PASS tray capture activation, no duplicate, question reuse, exit cleanup")
    finally:
        if app.poll() is None:
            app.terminate()

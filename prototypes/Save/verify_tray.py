"""Private D-Bus tray host. Trigger the real desktop icon and exported menu."""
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

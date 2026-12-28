"""Drive a native editor on verify_wlr_question's private, two-output Sway seat."""
from contextlib import ExitStack
import io
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import threading
import time

from PIL import Image


def gtk_source():
    import gi
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gtk, GLib

    window = Gtk.Window(title="FlyPinTestSource")
    image = Gtk.Image()
    window.add(image)
    path = Path.home() / "current.png"
    redraw = os.getenv("FLYPIN_SWAY_REDRAW") == "1"
    last = None

    def update():
        nonlocal last
        if path.exists() and (stamp := path.stat().st_mtime_ns) != last:
            image.set_from_file(str(path))
            last = stamp
        if redraw:
            image.queue_draw()
        return True

    GLib.timeout_add(50, update)
    window.show_all()
    Gtk.main()


if __name__ == "__main__":
    assert sys.argv[1:] == ["--gtk-source"] and not os.getenv("DISPLAY")
    assert Path.home().name.startswith("flypin-sway-") and Path.cwd() == Path.home() / "portable"
    gtk_source()


def run_scroll(home, event, focused_window):
    assert not os.getenv("DISPLAY") and Path.cwd() == home/"portable"
    assert Path("/session").is_socket() and Path("/cast/original.png").is_file()
    env = dict(os.environ, DBUS_SESSION_BUS_ADDRESS="unix:path=/session")
    with sp.Popen(["./FlyPin.Save", "--cast-scroll-smoke", "/cast/original.png", "/cast/scroll"], env=env) as app:
        try:
            for _ in range(90):
                assert app.poll() is None
                win = focused_window()
                if win.get("name") == "FlyPin 滚动截图":
                    break
                time.sleep(.12)
            assert win.get("name") == "FlyPin 滚动截图" and win["pid"] == app.pid and win["shell"] == "xdg_shell"
            time.sleep(.4)
            rect = focused_window()["rect"]
            for offset, direction in [(6,1),(52,-1)]:
                x,y = rect["x"]+52,rect["y"]+offset
                event("mousemove",x,y,"sleep",.2,"mousedown",1,"sleep",.2,
                      "mousemove",x+40*direction,y+40*direction,"sleep",.15,
                      "mousemove",x+140*direction,y+95*direction,"sleep",.2,"mouseup",1)
                after = focused_window()
                assert after.get("id") == win["id"], (rect,after.get("name"),app.poll())
                moved = after["rect"]
                assert (moved["x"]-rect["x"],moved["y"]-rect["y"]) == (140*direction,95*direction),(rect,moved)
                print("PASS scroll drag",offset,rect,moved)
                rect = moved
            Path("/cast/dragged").touch()
            assert app.wait(timeout=12)==0
        finally:
            if app.poll() is None: app.terminate()


def run_recording(home, event, focused_window, sway_command):
    assert not os.getenv("DISPLAY") and Path.cwd() == home/"portable"
    fixture = os.getenv("FLYPIN_SWAY_RECORD") == "fixture"
    sway_command("output HEADLESS-1 mode 1440x900 scale 1.5 pos -960 0")
    sway_command("output X11-1 pos 0 0")
    sway_command("focus output X11-1")
    outputs = json.loads(sp.check_output(["swaymsg","-r","-t","get_outputs"]))
    for o in outputs:
        print("Output",o["name"],o["scale"],o["rect"])
    screen, = [o for o in outputs if o["name"]=="HEADLESS-1"]
    assert screen["rect"]["x"]==-960 and screen["scale"]==1.5
    assert (screen["current_mode"]["width"],screen["current_mode"]["height"])==(1440,900)
    client = os.getenv("FLYPIN_SWAY_CLIENT")=="1"
    def background(color):
        path=home/f"{color}.png"
        Image.new("RGB",(960,600),"#"+color).save(path)
        if client:
            path.replace(home/"current.png")
        else:
            sway_command(f"output HEADLESS-1 bg {path} fill")
        if not fixture:
            time.sleep(.35)
            data=sp.check_output(["grim","-o","HEADLESS-1","-t","ppm","-"],timeout=5)
            with Image.open(io.BytesIO(data)) as shot:
                print("Compositor",shot.size,shot.getpixel((100,100)))
                assert shot.getpixel((100,100))==tuple(bytes.fromhex(color))
    env = dict(os.environ)
    config = home/"config/xdg-desktop-portal-wlr/config"
    config.parent.mkdir(parents=True, exist_ok=True)
    config.write_text("[screencast]\nchooser_type=none\noutput_name=HEADLESS-1\n")
    Path("env/data/image-save.xml").write_text(
        f"<ImageSaveHistory><LastFolder>{home}</LastFolder></ImageSaveHistory>")
    exe = "./FlyPin.Save"
    done = threading.Event()
    def publish():
        colors=set()
        while not done.is_set():
            data=sp.check_output(["grim","-s","1.5","-o","HEADLESS-1","-t","ppm","-"],timeout=5)
            with Image.open(io.BytesIO(data)) as shot:
                color=shot.getpixel((50,50))
                if color not in colors:
                    colors.add(color)
                    print("Source",shot.size,color,shot.getextrema())
                tmp=Path("/cast/screen.tmp")
                tmp.write_bytes(shot.resize((320,200)).tobytes("raw","BGRX"))
                tmp.replace("/cast/screen.bgrx")
            done.wait(.08)

    with ExitStack() as stack:
        def start(args, **kwargs):
            task=stack.enter_context(sp.Popen(args,**kwargs))
            stack.callback(task.terminate)
            return task
        if fixture:
            assert Path("/session").is_socket() and Path("/cast/screen").is_dir()
            env["DBUS_SESSION_BUS_ADDRESS"]="unix:path=/session"
            env["GST_PLUGIN_PATH"]="/app/plugin/usr/lib/x86_64-linux-gnu/gstreamer-1.0"
            publisher=threading.Thread(target=publish,daemon=True)
            publisher.start()
            stack.callback(publisher.join,6)
            stack.callback(done.set)
        else:
            start(["wireplumber"])
            if env.get("FLYPIN_WLR_PORTAL")=="1":
                portal=start(["/usr/libexec/xdg-desktop-portal-wlr","-l","DEBUG"])
                time.sleep(.6)
                assert portal.poll() is None
        if client:
            sway_command("focus output HEADLESS-1")
            source=start([sys.executable,"-Bu",str(Path(__file__).resolve()),"--gtk-source"])
            time.sleep(1)
            assert source.poll() is None
            assert focused_window().get("name")=="FlyPinTestSource"
            sway_command('[title="^FlyPinTestSource$"] move to output HEADLESS-1')
            sway_command('[title="^FlyPinTestSource$"] fullscreen enable')
            sway_command("focus output X11-1")
        background("00ff00")
        if not fixture and os.getenv("FLYPIN_WLR_NATIVE_ONLY")=="1":
            # A successful capture must not be coming from GStreamer.
            env.update(GST_PLUGIN_PATH="", GST_PLUGIN_SYSTEM_PATH="",
                       GST_PLUGIN_SYSTEM_PATH_1_0="", GST_PLUGIN_PATH_1_0="",
                       GST_REGISTRY=str(home/"empty-registry.bin"))
            print("Native monitor test with GStreamer plugins disabled")
        app=start([exe],env=env)
        def wait(title):
            for _ in range(115):
                assert app.poll() is None
                win = focused_window()
                if title in (win.get("name") or ""):
                    assert win["shell"]=="xdg_shell" and win["pid"]==app.pid
                    print(win["name"],win["rect"],flush=True)
                    time.sleep(.35)
                    return win["rect"]
                time.sleep(.15)
            raise AssertionError((title,win.get("name")))
        wait("保存图片")
        event("key","ctrl+shift+r")
        wait("选择截图区域")
        event("key","Return")
        bar = wait("区域录屏")
        def drag(rect, offset, direction):
            x,y = rect["x"]+52,rect["y"]+offset
            event("mousemove",x,y,"sleep",.2,"mousedown",1,"sleep",.2,
                  "mousemove",x+40*direction,y+40*direction,"sleep",.15,
                  "mousemove",x+140*direction,y+95*direction,"sleep",.2,"mouseup",1)
            result = wait("区域录屏")
            assert result["x"]-rect["x"]==140*direction and result["y"]-rect["y"]==95*direction,(rect,result)
            return result
        # Between the two status lines and below the text, respectively.
        moved = drag(bar,28,1)
        moved = drag(moved,52,-1)
        resize = not fixture and os.getenv("FLYPIN_SWAY_RESIZE")=="1"
        for index in range(2):
            if index:
                background("0000ff")
                time.sleep(.6)
            event("mousemove",moved["x"]+322,moved["y"]+30,"click",1)
            time.sleep(2.4)
            if index and resize:
                wait("保存图片")
                assert not list(home.glob("*.mp4"))
                session, = home.glob(".FlyPin-*")
                print("Interrupted",sorted(p.name for p in session.iterdir()),flush=True)
                assert len(list(session.glob("clip-*.mkv")))==1
                assert not list(session.glob("*.part.mkv"))
                sp.run([exe,"--recovery-smoke",home],env=dict(env,FLYPIN_RESTORE_TEST="1"),
                       check=True,timeout=18)
                break
            assert not focused_window()
            sp.run([exe],env=env,check=True,timeout=6)
            moved = wait("区域录屏")
            if not index and (fixture or resize):
                sway_command("output HEADLESS-1 mode 1920x1200 scale 2 pos -960 0")
                updated=json.loads(sp.check_output(["swaymsg","-r","-t","get_outputs"]))
                second, = [o for o in updated if o["name"]=="HEADLESS-1"]
                print("Changed",second["current_mode"],second["scale"],second["rect"])
                assert (second["current_mode"]["width"],second["current_mode"]["height"])==(1920,1200)
                assert second["scale"]==2 and second["rect"]==screen["rect"]
            if not index:
                background("ff0000")
                time.sleep(.6)
        if not resize:
            event("mousemove",moved["x"]+445,moved["y"]+30,"click",1)
            wait("保存图片")
        movie, = home.glob("*.mp4")
        if fixture:
            assert publisher.is_alive()
            shutil.copyfile(movie,"/cast/screen/output.mp4")
        else:
            raw=sp.check_output(["env/bin/ffmpeg","-v","error","-xerror","-i",movie,
                "-vf","scale=32:20,format=rgb24","-fps_mode","passthrough","-f","rawvideo","-"],timeout=20)
            stride=32*20*3
            assert raw and len(raw)%stride==0
            colors=[]
            for offset in range(0,len(raw),stride):
                frame=Image.frombytes("RGB",(32,20),raw[offset:offset+stride])
                rgb=frame.resize((1,1)).getpixel((0,0))
                assert max(rgb)>230 and sorted(rgb)[1]<20,rgb
                colors.append(rgb.index(max(rgb)))
            print("Decoded",movie.name,colors.count(1),colors.count(2),colors.count(0),flush=True)
            assert colors.count(1)>=12 and 0 not in colors and colors==sorted(colors)
            if resize:
                assert movie.name.startswith("FlyPin_恢复_") and 2 not in colors
            else:
                assert colors.count(2)>=10
        print("PASS native drag and recording",movie.stat().st_size)

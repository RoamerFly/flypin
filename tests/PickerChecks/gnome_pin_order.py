"""Observe the pin adapter inside an isolated GNOME session."""
from pathlib import Path
from contextlib import nullcontext
import json
import os
import re
import shutil
import subprocess as sp
import tempfile
import time
import sys
import runpy
from urllib.parse import unquote,urlparse

env = os.environ
retake = env.get("FLYPIN_GNOME_PIN_CASE")=="retake"
span_unplug=retake and env.get("FLYPIN_GNOME_SPAN_UNPLUG")=="1"
real = retake or env.get("FLYPIN_GNOME_REAL_SHOT")=="1"
unplug = retake or env.get("FLYPIN_GNOME_PIN_UNPLUG")=="1"
private_arg = "--private-unplug" if unplug else "--private-screenshot"
seat = (real or unplug) and sys.argv[1:]==[private_arg]
if (env.get("GITHUB_ACTIONS") != "true" or env.get("RUNNER_ENVIRONMENT") != "github-hosted" or
        env.get("RUNNER_OS") != "Linux" or (env.get("WAYLAND_DISPLAY") and not seat) or not env.get("XAUTHORITY")):
    raise SystemExit("Private Xvfb on a hosted Linux runner required")
workspace = Path(env["GITHUB_WORKSPACE"]).resolve(strict=True)
case = env.get("FLYPIN_GNOME_PIN_CASE","order")
wheel = env.get("FLYPIN_GNOME_PIN_WHEEL")=="1"
if wheel and (case!="grip" or sys.flags.optimize):
    raise SystemExit("Expected the GNOME grip fixture with assertions enabled")
no_file = real and env.get("FLYPIN_GNOME_NO_FILE")=="1"
mixed=env.get("FLYPIN_GNOME_MIXED")=="1"
pixel=env.get("FLYPIN_GNOME_PIXEL")=="1"
pixel_scale=env.get("FLYPIN_PIXEL_SCALE","200")
if pixel and (not mixed or pixel_scale not in ("125","200")):
    raise SystemExit("Expected a private mixed-scale seat")
fraction=env.get("FLYPIN_GNOME_FRACTION")=="1"
if fraction and (pixel or not mixed): raise SystemExit("Expected a fractional mixed pin selection")
left=env.get("FLYPIN_GNOME_LEFT","")
if left=="0": left=""
span=env.get("FLYPIN_GNOME_SPAN")=="1"
if span and (not fraction or left not in ("","seam","edge") or env.get("FLYPIN_GNOME_SEAM_GRIP")=="1"):
    raise SystemExit("Expected a 125% display for an in-place cross-monitor drag")
edge_grip=left=="selector" and env.get("FLYPIN_GNOME_SEAM_GRIP")=="1"
if left and (left not in ("seam","edge","selector") or not fraction):
    raise SystemExit("Expected a fractional secondary display on the left, seam, edge or selector")
high=env.get("FLYPIN_GNOME_175")=="1"
zoom_series=env.get("FLYPIN_GNOME_ZOOM_SERIES")=="1"
zoom_toggle=zoom_series and env.get("FLYPIN_GNOME_ZOOM_TOGGLE")=="1"
zoom_move=edge_grip and env.get("FLYPIN_GNOME_ZOOM_MOVE")=="1"
if zoom_series and not edge_grip: raise SystemExit("Expected secondary pin zoom fixture")
if high and not edge_grip: raise SystemExit("Expected left-edge selector")
secondary=(2240,1260,1.75) if high else (1600,900,1.25) if fraction or (pixel and pixel_scale=="125") else (2560,1440,2.)
if mixed and (not real or case!="select" or env.get("FLYPIN_GNOME_SEAM")!="1" or no_file):
    raise SystemExit("Expected private cross-display selection")
if real or unplug:
    if sys.flags.optimize or (retake and no_file) or (not retake and (real==unplug or case!=("second" if unplug else "select"))):
        raise SystemExit("Expected exactly one private desktop scenario")
    assert "xvfb-run." in env["XAUTHORITY"] and not env.get("GNOME_FIELD")
    if not seat:
        assert not sys.flags.optimize
        with tempfile.TemporaryDirectory(prefix="flypin-real-pin-",dir=env["RUNNER_TEMP"]) as temp:
            home=Path(temp)
            (home/"run").mkdir(mode=0o700)
            (home/"Pictures").mkdir()
            (home/".config").mkdir()
            (home/".config/user-dirs.dirs").write_text('XDG_PICTURES_DIR="$HOME/Pictures"\n')
            private=dict(env,HOME=temp,XDG_RUNTIME_DIR=str(home/"run"),XDG_CONFIG_HOME=str(home/".config"),
                         XDG_DATA_HOME=str(home/".local/share"),XDG_CACHE_HOME=str(home/".cache"),
                         WAYLAND_DISPLAY="flypin-check",XDG_SESSION_TYPE="wayland",XDG_CURRENT_DESKTOP="GNOME",
                         XDG_SESSION_DESKTOP="gnome",DESKTOP_SESSION="gnome",GSETTINGS_BACKEND="memory",
                         LIBGL_ALWAYS_SOFTWARE="1",GDK_BACKEND="wayland",GTK_USE_PORTAL="0")
            for key in list(private):
                if key.startswith(("DBUS_","PIPEWIRE_","PULSE_")) or key in ("WAYLAND_SOCKET","AT_SPI_BUS_ADDRESS"):
                    del private[key]
            raise SystemExit(sp.run(["dbus-run-session","--",sys.executable,"-IBu",Path(__file__).resolve(),
                                     private_arg],env=private,timeout=110).returncode)
    assert not sys.flags.optimize and Path.home().name.startswith("flypin-real-pin-")
    assert Path.home().parent==Path(env["RUNNER_TEMP"]) and env["WAYLAND_DISPLAY"]=="flypin-check"
    assert Path(env["XDG_RUNTIME_DIR"])==Path.home()/"run" and env.get("DBUS_SESSION_BUS_ADDRESS")
assert case in ("order","batch","nudge","grip","second","select","ime","retake")
nudge = case in ("nudge","grip","second","select","retake")
batch = case=="batch"
result = workspace / "artifacts/parity/gnome-order"
if nudge: result=result/("retake" if retake else "select-real" if real else "unplug" if unplug else case)
if wheel: result=result/"wheel"
if left: result=result/("left-"+left)
if edge_grip: result=result/"grip"
if pixel: result=result/("pixel-"+pixel_scale)
field=env.get("GNOME_FIELD","")
if field:
    assert field in ("note","save","draft","result","tray") and case=="ime"
    result=result/field
result.mkdir(parents=True)
root = result / ("fields-linux-"+field if field else "pin")
runner = workspace / "artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
assert runner.is_file()

def drive_nudge(client):
    assert env["DISPLAY"].startswith(":") and "xvfb-run." in env["XAUTHORITY"]
    if not wheel:
        for attempt in range(50):
            tree=sp.check_output(["xwininfo","-root","-tree"],timeout=3,text=True)
            large=[(win,w,h) for win,w,h in re.findall(r"^\s*(0x[0-9a-fA-F]+) .*?\s(\d+)x(\d+)[+-]",tree,re.M)
                   if int(w)>=800 and int(h)>=600]
            if len(large)==1: break
            time.sleep(.1)
        print("::notice title=GNOME nested display::"+tree[-730:].replace("\n"," / "))
        (stage,_,_),=large
        assert '"gnome-shell"' in next(line for line in tree.splitlines() if line.strip().startswith(stage+" "))
        def xd(*args):
            sp.run(["xdotool",*args],check=True,timeout=3)
        xd("windowfocus",stage)
    def wait(check,label,seconds=3):
        deadline=time.monotonic()+seconds
        while not check():
            if client.poll() is not None or time.monotonic()>deadline:
                raise RuntimeError((label,client.poll()))
            time.sleep(.04)
    def frame():
        return tuple(map(int,(root/"rect").read_text().split()))
    wait(lambda:(root/"rect").exists(),"focused pin",10)
    time.sleep(.45)
    serial,active,x,y,w,h=frame()
    assert active and w>0 and h>0,frame()
    start=(x,y,w,h)
    print(f"::notice title=GNOME pin start::{start}")
    assert start==(480,261,360,230),("selected image with 10 px glow",start)
    if wheel:
        # Image (340x210) excludes the ten-point glow. At 110% the
        # source pixel (240,80) must remain under the same desktop point.
        def verify(label,expected):
            try:
                wait(lambda:frame()[1:]==(1,*expected),label+" expected "+str(expected))
            except RuntimeError:
                print(f"::notice title=GNOME wheel::{label} last Mutter frame={frame()}")
                if (root/"pointer.txt").exists():
                    print("::notice::"+" / ".join((root/"pointer.txt").read_text().splitlines()[-5:]))
                raise
            seen=frame()[0]
            wait(lambda:frame()[0]>=seen+6,label+" settle")
            actual=frame()[1:]
            print(f"::notice title=GNOME wheel::{label} actual={actual} expected={expected}")
            assert actual==(1,*expected)
        (root/"wheel-up").touch()
        verify("zoom in",(x-24,y-8,w+34,h+21))
        (root/"wheel-right").touch()
        verify("nudge",(x-23,y-8,w+34,h+21))
        (root/"done").touch()
        return
    if case=="grip":
        def drag(px,py,dx,dy,expected):
            xd("mousemove","--window",stage,str(px),str(py),"sleep","0.2","mousedown","1")
            try:
                for tick in range(1,5):
                    xd("mousemove_relative","--",str(round(dx*tick/4)-round(dx*(tick-1)/4)),
                       str(round(dy*tick/4)-round(dy*(tick-1)/4)))
                    time.sleep(.12)
            finally:
                xd("mouseup","1")
            time.sleep(.65)
            actual=frame()[1:]
            print(f"::notice title=GNOME grip::start={px},{py} delta={dx},{dy} actual={actual} expected={expected}")
            assert actual==(1,*expected)
        drag(x+w-13,y+h-13,-68,-42,(x,y,292,188))
        drag(x+292-13,y+94,68,0,(x,y-21,360,230))
        drag(x+13,y-21+115,68,0,(x+68,y,292,188))
        drag(x+81,y+13,-68,-42,(x,y-42,360,230))
        (root/"done").touch()
        return
    arrows=[("Right",1,0),("Down",0,1),("Left",-1,0),("Up",0,-1)]
    sequence=arrows+[("l",0,0)]+[(k,0,0) for k,_,_ in arrows]+[("l",0,0),arrows[0],arrows[2]]
    for i,(key,dx,dy) in enumerate(sequence):
        assert frame()[1:]==(1,x,y,w,h),(key,frame())
        xd("key","--delay","90",key)
        received=root/"received"
        wait(lambda:received.is_file() and len(received.read_text().splitlines())>i,"released "+key)
        event=received.read_text().splitlines()[i]
        assert event==key.capitalize()+" "+str(int(4<=i<=8)),(event,i)
        x+=dx
        y+=dy
        # Demand several fresh compositor observations after client key-up.
        serial=frame()[0]
        wait(lambda:frame()[0]>=serial+6,"fresh rect "+key)
        actual=frame()[1:]
        assert actual==(1,x,y,w,h),(event,"Mutter",actual,"expected",(1,x,y,w,h))
        print(f"::notice title=GNOME pin {i}::{event} rect={actual[1:]}")
    assert (x,y,w,h)==start
    (root/"done").touch()


def start_monitor(client):
    for service,iface,exe in [
            ("org.freedesktop.portal.Desktop","org.freedesktop.portal.Screenshot","xdg-desktop-portal"),
            ("org.freedesktop.impl.portal.desktop.gnome","org.freedesktop.impl.portal.Screenshot","xdg-desktop-portal-gnome")]:
        desc=sp.check_output(["gdbus","introspect","--session","--dest",service,
                              "--object-path","/org/freedesktop/portal/desktop"],env=client,text=True,timeout=18)
        assert iface in desc,service
        assert Path(f"/proc/{bus_pid(service)}/exe").resolve().name==exe
    with (result/"portal.log").open("wb") as log:
        monitor=sp.Popen(["stdbuf","-oL","dbus-monitor","--session",
            "interface='org.freedesktop.portal.Screenshot'","interface='org.freedesktop.impl.portal.Screenshot'",
            "interface='org.freedesktop.portal.Request'","interface='org.gnome.Shell.Screenshot'"],
            env=client,stdout=log,stderr=sp.STDOUT)
    time.sleep(.35)
    assert monitor.poll() is None
    return monitor


def configure_mixed(shell):
    from gi.repository import Gio,GLib
    service="org.gnome.Mutter.DisplayConfig"
    assert seat and mixed and bus_pid(service)==shell.pid
    bus=Gio.bus_get_sync(Gio.BusType.SESSION,None)
    def call(method,args=None):
        return bus.call_sync(service,"/org/gnome/Mutter/DisplayConfig",service,method,args,
                             None,Gio.DBusCallFlags.NONE,5000,None).unpack()
    serial,monitors,_,props=call("GetCurrentState")
    layout=[]
    assert len(monitors)==2
    # Mutter normalizes the stage origin, independently of which display is primary.
    primary_x=1280 if left else 0
    for x,w,h,scale in sorted([(primary_x,1600,1000,1.),(0 if left else 1600,*secondary)]):
        (connector,mode,scales),=[(spec[0],m[0],m[5]) for spec,modes,_ in monitors
            for m in modes if tuple(m[1:3])==(w,h) and m[-1].get("is-current")]
        print("mixed output",connector,mode,scales)
        assert scale in scales
        layout.append((x,0,scale,0,x==primary_x,[(connector,mode,{})]))
    options={"layout-mode":GLib.Variant("u",1)} if props.get("supports-changing-layout-mode") else {}
    call("ApplyMonitorsConfig",GLib.Variant("(uua(iiduba(ssa{sv}))a{sv})",(serial,1,layout,options)))
    _,_,live,props=call("GetCurrentState")
    print("::notice title=Live GNOME outputs::"+str(live))
    assert props.get("layout-mode")==1 and sorted(tuple(r[:5]) for r in live)==[r[:5] for r in layout]
    if left or span: (result/"layout.json").write_text(json.dumps([r[:5] for r in live]))

def bus_pid(service):
    reply=sp.check_output(["gdbus","call","--session","--dest","org.freedesktop.DBus",
        "--object-path","/org/freedesktop/DBus","--method","org.freedesktop.DBus.GetConnectionUnixProcessID",
        service],text=True,timeout=3)
    return int(re.search(r"uint32 (\d+)",reply)[1])


def portal_events():
    return (result/"portal.log").read_text(errors="replace")


def authorize(child,index=1):
    for _ in range(130):
        events=portal_events()
        matches=list(re.finditer(r"sender=(:[\d.]+).*?interface=org\.freedesktop\.portal\.Screenshot; member=Screenshot",events))
        if len(matches)==index and events.count("interface=org.freedesktop.impl.portal.Screenshot; member=Screenshot")==index:
            match=matches[-1]
            assert bus_pid(match[1])==child.pid and "boolean true" in events[match.start():]
            (root/("request-"+str(index) if retake else "private-request")).touch()
            return
        if child.poll() is not None: break
        time.sleep(.08)
    raise RuntimeError("No real FlyPin Screenshot request")


def retake_unplug(child,output):
    from PIL import Image
    def focused(stage,monitors):
        marker=root/stage
        output.wait(lambda:child.poll() is not None or (marker.is_file() and
                    (root/(stage+"-focus")).is_file()),stage+" Shell focus",13)
        assert child.poll() is None and int(marker.read_text())==child.pid
        assert (root/(stage+"-focus")).read_text()==f"{child.pid} {monitors}"
    focused("baseline",2)
    output.remove()
    (root/"removed").touch()
    authorize(child,2)
    focused("restored",1)
    assert output.state()==output.initial
    events=portal_events()
    assert events.count("interface=org.freedesktop.portal.Screenshot; member=Screenshot")==2
    assert events.count("interface=org.freedesktop.impl.portal.Screenshot; member=Screenshot")==2
    replies=re.findall(r'path=\S+/(flypin_[a-f0-9]{32}); interface=org\.freedesktop\.portal\.Request; member=Response\s+uint32 (\d+)(.*?)(?=\n(?:signal|method)|\Z)',events,re.S)
    assert len(replies)==2 and replies[0][0]!=replies[1][0],[(k,c) for k,c,_ in replies]
    for idx,(_,code,body) in enumerate(replies,1):
        assert code=="0",code
        uri,=re.findall(r'string "(file://[^"]+)"',body)
        file=Path(unquote(urlparse(uri).path)).resolve(strict=True)
        assert file.is_relative_to(Path.home())
        width=2880 if idx==1 else 1600
        assert (result/f"confirmed-{idx}").read_text()==f"0 0 {width} 1000"
        with Image.open(file) as image:
            assert image.size==(width,1000),image.size
            if idx==1:
                sample=image.crop((2520,230,2700,322)).convert("RGB")
                assert len({sample.getpixel(p) for p in ((5,5),(35,45),(148,74))})==3
                sample.save(result/"secondary-crop.png")
    print("::notice title=GNOME retake::two real grants 2880x1000 to 1600x1000, Shell confirmed focus before and after")
    (root/"done").touch()


def check_screenshot():
    from PIL import Image,ImageChops
    events=portal_events()
    assert events.count("interface=org.freedesktop.portal.Screenshot; member=Screenshot")==1
    assert events.count("interface=org.freedesktop.impl.portal.Screenshot; member=Screenshot")==1
    token,=set(re.findall(r"flypin_[a-f0-9]{32}",events))
    response,=re.findall(rf"path=\S+/{token}; interface=org\.freedesktop\.portal\.Request; member=Response\s+uint32 (\d+)",events)
    assert response=="0",response
    response_body=events.split(f"/{token}; interface=org.freedesktop.portal.Request; member=Response",1)[1]
    uri,=re.findall(r'string "(file://[^"]+)"',response_body)
    path=Path(unquote(urlparse(uri).path)).resolve(strict=True)
    assert path.is_relative_to(Path.home())
    assert (result/"confirmed").is_file()
    if pixel:
        data=json.loads((root/"pixel.json").read_text())
        with Image.open(path) as source:
            assert (data["width"],data["height"])==source.size
            source=source.convert("RGB")
        with Image.open(result/"reference.png") as image:
            assert image.size==source.size
            reference=image.convert("RGB")
        samples=data["samples"]
        print("::notice title=GNOME picker::",pixel_scale,data)
        assert [s["key"] for s in samples]==["mouse","W","A","S","D","restore"]
        for s in samples:
            x,y=s["x"],s["y"]
            assert x*2880>=1600*source.width and y*1000<720*source.height
            c=source.getpixel((x,y))
            assert reference.getpixel((x,y))==c
            assert s["hex"].upper()=="#%02X%02X%02X"%c and s["rgb"]=="rgb(%d, %d, %d)"%c
        assert [(b["x"]-a["x"],b["y"]-a["y"]) for a,b in zip(samples,samples[1:5])]==[(0,-1),(-1,0),(0,1),(1,0)]
        assert len({s["hex"] for s in samples[:5]})>=3
        assert not list((root/"top/env/data/auto-pins").glob("*.png"))
        return
    saved,=(root/"top/env/data/auto-pins").glob("*.png")
    seam=env.get("FLYPIN_GNOME_SEAM")=="1"
    bounds=(1422,230,1773,410) if seam else (2520,230,2871,410)
    if fraction: bounds=(1440,248,1800,428)
    if span:
        trace=json.loads((result/"selector.json").read_text())
        assert [event["step"] for event in trace]==list(range(10)),trace
        assert all(event["frame"]==[0,0,2880,1000] for event in trace),trace
        points=[(event["x"],event["y"]) for event in trace[1:6]]
        # The seam is x=1600. Read back the press, both motion events
        # while held and the release on the other output.
        expected=[(1440,428),(1440,428),(1300,330),(1080,248),(1080,248)] if left else [
            (1440,248),(1440,248),(1580,330),(1800,428),(1800,428)]
        if left=="edge":
            expected=[(0,248),(0,248),(170,330),(360,428),(360,428)]
        assert points==expected and [bool(t["modifiers"]&256) for t in trace[1:6]]==[False,True,True,True,False],trace
        assert "native screenshot Ctrl+T opens only one pin" in (root/"checks.txt").read_text()
        assert (root/"selection.png").is_file()
        action="from left screen edge" if left=="edge" else f"across x={1280 if left else 1600}"
        print(f"::notice title=GNOME selection::in-place 2880x1000 drag {action}: {points}, Ctrl+T")
    if left:
        bounds=(1080,248,1440,428) if left=="seam" else (36,248,396,428)
        if edge_grip or span and left=="edge": bounds=(0,248,360,428)
        assert bounds[0]<1280 and (bounds[2]>1280)==(left=="seam")
        assert (root/"selection.png").is_file()
        if left=="selector":
            trace=json.loads((result/"selector.json").read_text())
            assert [event["step"] for event in trace]==list(range(10)),trace
            assert all(event["frame"]==[0,0,1280,720] and event["monitor"]!=event["primary"] and
                       0<=event["x"]<1280 and 0<=event["y"]<720 for event in trace),trace
            # Pointer before press, during drag and immediately before release.
            points=[(trace[i]["x"],trace[i]["y"]) for i in (1,3,4)]
            start=0 if edge_grip else 16
            assert points==[(start,248),(start+80,288),(start+160,328)],points
            assert "native screenshot Ctrl+T opens only one pin" in (root/"checks.txt").read_text()
            print(f"::notice title=GNOME left selector::picker on {secondary[2]:.0%} secondary, actual drag {points}, Ctrl+T")
    factor=secondary[2] if fraction else 2 if mixed else 1
    bounds=tuple(round(v*factor) for v in bounds)
    crop_size=(bounds[2]-bounds[0],bounds[3]-bounds[1])
    def load(file,full=True):
        with Image.open(file) as image:
            assert image.size==((2880*factor,1000*factor) if full else crop_size),(file,image.size)
            return (image.crop(bounds) if full else image).convert("RGB")
    ref=load(result/"reference.png")
    if left or span: ref.save(result/"reference-crop.png")
    if zoom_move:
        assert not ImageChops.difference(ref,load(saved,False)).getbbox(),"pin file changed"
        return
    if edge_grip:
        # 288x144 logical pixels, inset 12, anchored at bottom right.
        with Image.open(root/"grip.png") as screen:
            assert screen.size==(2880*factor,1000*factor)
            small_box=(48,264,336,408) if zoom_series else (72,284,360,428)
            small=screen.crop(tuple(round(v*factor) for v in small_box)).convert("RGB")
        small.save(result/"shrunk-crop.png")
        spots=[(40,40),(100,51),(160,65),(300,100),(312,145),(230,90)]
        spots=[(round(x*factor/1.25),round(y*factor/1.25)) for x,y in spots]
        colors=[ref.getpixel((round(x*1.25),round(y*1.25))) for x,y in spots]
        assert len(set(colors))==3 and [small.getpixel(p) for p in spots]==colors,colors
        restored=load(root/"restored.png")
        restored.save(result/"restored-crop.png")
        diff=ImageChops.difference(ref,restored).getbbox()
        assert not diff,("restored",diff)
        assert not ImageChops.difference(ref,load(saved,False)).getbbox(),"pin file changed"
        print(f"::notice title=GNOME left grip::6 scaled landmarks and {ref.width*ref.height} restored desktop pixels exact")
        return
    assert len({ref.getpixel((round(x*factor),round(y*factor))) for x,y in [(2,2),(36,41),(300,99)]})==3,"missing independent desktop landmarks"
    for name,image in [("portal",load(path)),("saved",load(saved,False)),("shown",load(root/"rendered.png"))]:
        image.save(result/(name+"-crop.png"))
        diff=ImageChops.difference(ref,image).getbbox()
        print("::notice title=GNOME crop::",name,image.size,diff)
        assert not diff,(name,diff)
    if left or span:
        (result/"pixels.json").write_text(json.dumps(dict(case=left or "span",source_bounds=bounds,
            pixels=crop_size[0]*crop_size[1],exact=["reference","portal","saved","shown"])))
    print("::notice title=GNOME F04-01 real screenshot::"+str(bounds)+" Shell selection confirmed, Screenshot Response 0, "+str(crop_size[0]*crop_size[1])+" desktop, portal, persisted and shown RGB pixels exact")


with (nullcontext(env["HOME"]) if real or unplug else tempfile.TemporaryDirectory(dir=env["RUNNER_TEMP"])) as temp:
    home = Path(temp)
    runtime = home / "run"
    runtime.mkdir(mode=0o700,exist_ok=real or unplug)
    extensions = home / ".local/share/gnome-shell/extensions"
    extensions.mkdir(parents=True)
    uuid = "pin-above@flypin"
    shutil.copytree(workspace/"prototypes/Save/wayland"/uuid, extensions/uuid)
    if real and not span and not span_unplug:
        # The older pin fixtures use coordinates in a single-output preview.
        # Keep these exercising the pre-v21 capability fallback explicitly.
        module=extensions/uuid/"scroll.js"
        src=module.read_text()
        marker="        if (id === '') return finish(true); // Probe before mapping the selector."
        assert src.count(marker)==1
        if env.get("FLYPIN_GNOME_REFUSE_SPAN")=="1":
            assert fraction and not left
            # Accept the probe but simulate a compositor refusing the move.
            src=src.replace(marker,marker+"\n        console.log('FlyPin refused desktop positioning'); return finish(false);")
        else:
            src=src.replace(marker,"        if (id === '') return finish(false);")
        module.write_text(src)
    observe = extensions / "observe@flypin"
    observe.mkdir()
    (observe/"metadata.json").write_text('{"uuid":"observe@flypin","name":"Order check","description":"Private overlap fixture","shell-version":["46","50"]}')
    script = "gnome_pin_batch_observer.js" if batch else "gnome_pin_observer.js"
    if nudge:
        script = "gnome_pin_select.js" if case=="select" else "gnome_pin_nudge_observer.js"
    if case=="ime": script="gnome_pin_ime.js"
    if retake: script="gnome_retake.js"
    shutil.copyfile(Path(__file__).with_name(script), observe/"extension.js")
    # Neither a schema override nor an extension is installed into the login profile.
    schema = home / "schemas"
    shutil.copytree("/usr/share/glib-2.0/schemas", schema)
    (schema/"99_flypin.gschema.override").write_text("""[org.gnome.shell]
enabled-extensions=['pin-above@flypin','observe@flypin']
disable-user-extensions=false
welcome-dialog-last-shown-version='99.0'
[org.gnome.desktop.interface]
enable-animations=false
[org.gnome.desktop.screensaver]
lock-enabled=false
""")
    if real and not no_file:
        # Shell waits for the screenshot transition while it writes the file.
        # Keep the standard animated close on this private desktop.
        config=schema/"99_flypin.gschema.override"
        config.write_text(config.read_text().replace("enable-animations=false","enable-animations=true"))
    if case=="ime":
        with (schema/"99_flypin.gschema.override").open("a") as settings:
            settings.write("""[org.gnome.desktop.input-sources]
sources=[('ibus','libpinyin'),('xkb','us')]
per-window=false
""")
    if mixed:
        with config.open("a") as settings:
            settings.write("[org.gnome.mutter]\nexperimental-features=['scale-monitor-framebuffer']\n")
    sp.run(["glib-compile-schemas",schema],check=True)
    isolated=dict(env,HOME=temp,XDG_RUNTIME_DIR=str(runtime),XDG_CONFIG_HOME=str(home/".config"),
                  XDG_DATA_HOME=str(home/".local/share"),XDG_CACHE_HOME=str(home/".cache"),
                  GSETTINGS_BACKEND="memory",GSETTINGS_SCHEMA_DIR=str(schema),
                  MUTTER_DEBUG_DUMMY_MODE_SPECS="1600x1000",XDG_CURRENT_DESKTOP="GNOME",
                  XDG_SESSION_TYPE="wayland",LIBGL_ALWAYS_SOFTWARE="1",FLYPIN_ORDER_ROOT=str(root))
    monitor=None
    if real or unplug or wheel:
        isolated.pop("WAYLAND_DISPLAY",None)
        isolated.pop("DISPLAY")
    removable=None
    if unplug:
        isolated["FLYPIN_GNOME_PIN_UNPLUG"]="1"
        removable=runpy.run_path(str(Path(__file__).with_name("gnome_pin_unplug.py")))["VirtualOutput"](isolated,result,root)
    with (result/"compositor.log").open("wb") as log:
        mode=["--headless","--virtual-monitor=1600x1000@60","--virtual-monitor=1280x720@60"] if case in ("second","select","ime") else ["--nested"]
        if mixed: mode[-1]=f"--virtual-monitor={secondary[0]}x{secondary[1]}@60"
        if unplug or wheel: mode=["--headless","--virtual-monitor=1600x1000@60"]
        options=sp.check_output(["gnome-shell","--help-all"],env=isolated,text=True,timeout=4)
        mode.extend(flag for flag in ("--wayland","--no-x11") if flag in options)
        if real and env.get("FLYPIN_GNOME_SLOW_CLOSE")=="1": mode.append("--force-animations")
        shell=sp.Popen(["gnome-shell",*mode,"--wayland-display=flypin-check"],
                       env=isolated,stdout=log,stderr=sp.STDOUT)
    try:
        for _ in range(240):
            if shell.poll() is not None:
                raise RuntimeError("Shell exited "+str(shell.returncode))
            if mixed and (result/"observer.txt").exists() and not (result/"mixed-ready").exists():
                configure_mixed(shell)
                (result/"mixed-ready").touch()
            if (result/"ready").is_file() and (runtime/"flypin-check").is_socket():
                break
            time.sleep(.1)
        else:
            raise RuntimeError("Shell or private observer did not become ready")
        client=dict(isolated,WAYLAND_DISPLAY="flypin-check")
        if unplug:
            for name in ("org.gnome.Mutter.ScreenCast","org.gnome.Mutter.DisplayConfig"):
                assert bus_pid(name)==shell.pid,name
            removable.attach()
        if retake:
            client.update(FLYPIN_CHECK_INCREMENT="baseline-route",FLYPIN_BASELINE_ROUTE="portal-unplug")
        elif batch:
            client.update(FLYPIN_CHECK_INCREMENT="pin-media",FLYPIN_PIN_MEDIA="open")
        else:
            client.update(FLYPIN_GNOME_ORDER="1",FLYPIN_CHECK_INCREMENT="pin-focus",FLYPIN_PIN_FOCUS="top")
        if case=="ime":
            client.pop("FLYPIN_GNOME_ORDER",None)
            client.pop("FLYPIN_PIN_FOCUS",None)
            client.update(FLYPIN_CHECK_INCREMENT="ink-controls",FLYPIN_INK_CONTROLS="wayland-ime")
        if field:
            client.pop("FLYPIN_INK_CONTROLS")
            client.update(FLYPIN_CHECK_INCREMENT="mac-fields",FLYPIN_MAC_FIELDS=field)
        client.pop("DISPLAY",None)
        if real:
            monitor=start_monitor(client)
        if nudge:
            with sp.Popen(["dotnet",runner,root],env=client,stdout=sp.PIPE,stderr=sp.STDOUT) as child:
                try:
                    if real: authorize(child)
                    if retake:
                        retake_unplug(child,removable)
                    elif pixel:
                        child.wait(timeout=40)
                        assert (root/"pixel.json").is_file(),"missing picker observations"
                    elif no_file:
                        child.wait(timeout=35)
                    elif case in ("second","select"):
                        for _ in range(350 if real else 230):
                            if (root/"rect").exists() or child.poll() is not None: break
                            time.sleep(.1)
                        assert (root/"rect").exists(),"No focused pin on the two-monitor desktop"
                        if case=="select":
                            for _ in range(130):
                                if (root/"rendered.png").exists(): break
                                time.sleep(.05)
                            assert (root/"rendered.png").is_file(),"missing displayed pin pixels"
                        time.sleep(1.0)
                        actual=tuple(map(int,(root/"rect").read_text().split()))[1:]
                        target=tuple(map(int,(root/"goal").read_text().split()))
                        print(f"::notice title=GNOME secondary::compositor={actual} selection target={target}")
                        if real:
                            requested=(1412 if env.get("FLYPIN_GNOME_SEAM")=="1" else 2510,220,371,200)
                            if fraction: requested=(1428,236,384,204)
                            if left:
                                requested=(1068 if left=="seam" else 24,236,384,204)
                                if edge_grip or span and left=="edge": requested=(-12,236,384,204)
                                (result/"placement.json").write_text(json.dumps(dict(case=left,
                                    expected=requested,observed=actual[1:],above=actual[0])))
                            assert target==requested
                        assert actual==(1,*target)
                        if zoom_move:
                            (root/"begin-grip").touch()
                            for _ in range(140):
                                if (root/"cross-36").exists(): break
                                time.sleep(.05)
                            def moved(t):
                                return tuple(map(int,(root/f"cross-{t}").read_text().split()))
                            before,after=moved(18),moved(24)
                            print(f"::notice title=GNOME moved pin::{before} middle click {after} re-entry {moved(36)}")
                            assert before[1]>=1280 and before[3:]==(384,204),before
                            assert before[:3]==after[:3] and after[3:]==(round(360*secondary[2])+24,round(180*secondary[2])+24),after
                        elif env.get("FLYPIN_GNOME_SEAM_GRIP")=="1":
                            assert real and fraction and (not left or edge_grip) and not unplug
                            (root/"begin-grip").touch()
                            for _ in range(100):
                                if (root/"grip.png").exists(): break
                                time.sleep(.05)
                            assert (root/"grip.png").exists(),"Missing compositor grip screenshot"
                            observed=tuple(map(int,(root/"grip-rect").read_text().split()))
                            x,y,w,h=target
                            expected=(x+48,y+16,w-72,h-36) if zoom_series else (x+72,y+36,w-72,h-36)
                            print(f"::notice title=GNOME mixed grip::{observed} expected={expected} original={target}")
                            assert observed==expected,(observed,expected)
                            if edge_grip:
                                (root/"return-grip").touch()
                                for _ in range(100):
                                    if (root/"restored.png").exists(): break
                                    time.sleep(.05)
                                assert (root/"restored.png").exists(),"Missing return grip screenshot"
                                restored=tuple(map(int,(root/"restored-rect").read_text().split()))
                                frames=[target,observed,restored]
                                corners=[(a+c,b+d) for a,b,c,d in frames]
                                (result/"grip.json").write_text(json.dumps(dict(frames=frames,bottom_right=corners)))
                                print(f"::notice title=GNOME left grip::{frames} bottom right={corners}")
                                expected_corners=[(372,440),(348,420),(372,440)] if zoom_series else [(372,440)]*3
                                assert restored==target and corners==expected_corners,frames
                                if zoom_toggle:
                                    log=(result/"authorization.txt").read_text()
                                    stages=re.findall(r"toggle (\d+) frame ([-0-9,]+)",log)
                                    print(f"::notice title=GNOME burst and middle button::{stages} restored={restored}")
                                    assert stages==[("7","36,252,312,168"),("11","36,252,384,204"),
                                                    ("15","36,252,312,168")],stages
                                elif zoom_series:
                                    log=(result/"authorization.txt").read_text()
                                    ticks=re.findall(r"wheel (\d+) at (\d+,\d+),\d+ frame ([-0-9,]+)",log)
                                    assert ticks==[("5","240,328","-12,236,384,204"),
                                                   ("8","240,328","12,244,348,186"),
                                                   ("21","240,328","36,252,312,168"),
                                                   ("24","240,328","12,244,348,186")],ticks
                                    print(f"::notice title=GNOME wheel series::{ticks} return={restored}")
                            else:
                                assert observed[0]<1600<observed[0]+observed[2]
                        if unplug: removable.detach(child)
                        (root/"done").touch()
                    else: drive_nudge(child)
                    output,_=child.communicate(timeout=5)
                    if case in ("second","select"): print("::notice title=GNOME outputs::"+output.decode(errors="replace")[:240].replace("\n"," / "))
                    test=sp.CompletedProcess(child.args,child.returncode,output)
                except Exception as exc:
                    if child.poll() is None:
                        child.kill()
                    output,_=child.communicate()
                    print(f"::error title=GNOME nudge::{exc} "+output.decode(errors="replace")[:840].replace("\n"," / "))
                    raise
        else:
            test=sp.run(["dotnet",runner,root],env=client,stdout=sp.PIPE,stderr=sp.STDOUT,timeout=42)
        checks=(root/"checks.txt").read_text() if (root/"checks.txt").is_file() else ""
        passed = checks.count("GNOME real offset")==2 if batch else checks.count("GNOME real stacking")==4
        if nudge:
            passed=("GNOME secondary display" if case in ("second","select") else "GNOME physical grip and opposite edge" if case=="grip" else "GNOME physical arrow releases and lock state") in checks
        if wheel: passed="GNOME wheel anchor and right arrow" in checks
        if pixel: passed="F01-14" in checks
        if unplug: passed="F04-07 GNOME unplug" in checks
        if retake: passed=("F01-03 GNOME unplug" if span_unplug else "F05-18 GNOME unplug") in checks
        if case=="ime":
            passed=("F01-28" if field=="tray" else "F10-26" if field else "Wayland multiline edit applied once") in checks
            if field and not passed or test.returncode:
                print("::notice title=GNOME partial::"+checks[-530:].replace("\n"," / "))
            if (root/"error.txt").exists():
                print("::error title=GNOME IME::"+(root/"error.txt").read_text()[:860].replace("\n"," / "))
        if test.returncode or checks.splitlines()[-1:]!=["PASS"] or not passed:
            print("::notice title=GNOME case::"+test.stdout.decode(errors="replace")[:430].replace("\n"," "))
            raise RuntimeError("Incomplete native order checks")
        if no_file:
            events=portal_events()
            assert (result/"confirmed").is_file()
            assert events.count("interface=org.freedesktop.portal.Screenshot; member=Screenshot")==1
            assert re.findall(r"member=Response\s+uint32 (\d+)",events)==["2"]
            assert "GNOME secondary display failure" in checks
            print("::notice title=GNOME no file::Response 2, visible recovery guidance, no second request")
        elif retake:
            print("::notice title=GNOME unplug::"+" / ".join(checks.splitlines()))
            sys.exit(0)
        elif real:
            check_screenshot()
            if env.get("FLYPIN_GNOME_REFUSE_SPAN")=="1":
                attempts=(result/"compositor.log").read_text(errors="replace").count("FlyPin refused desktop positioning")
                assert attempts>0, "Placement fallback not exercised"
                print(f"::notice title=GNOME fallback::{attempts} refused moves, single-output preview and original pixels verified")
            if pixel:
                print("::notice title=GNOME F01-14::"+" / ".join(checks.splitlines()))
                sys.exit(0)
        print(("::notice title=GNOME F04-07::" if unplug else "::notice title=GNOME F01-28::" if field=="tray" else f"::notice title=GNOME F10-26 {field}::" if field else "::notice title=GNOME F02-09::" if case=="ime" else "::notice title=GNOME F04-28::" if batch else "::notice title=GNOME F04-01::" if case in ("second","select") else "::notice title=GNOME F04-07::" if nudge else "::notice title=GNOME F04-05::")+
              " / ".join(checks.splitlines()))
    finally:
        if removable: removable.close()
        if monitor:
            monitor.terminate()
            monitor.wait(timeout=4)
            events=portal_events()
            methods=re.findall(r"interface=([\w.]+); member=(\w+)",events)
            codes=re.findall(r"member=Response\s+uint32 (\d+)",events)
            print(f"::notice title=GNOME portal::{methods[-8:]} codes={codes}")
        if real:
            for path in [result/"authorization.txt",root/"error.txt"]:
                if path.is_file(): print("::notice title=GNOME screenshot::"+path.read_text()[:800].replace("\n"," / "))
        if shell.poll() is None:
            shell.terminate()
            try:
                shell.wait(timeout=4)
            except sp.TimeoutExpired:
                shell.kill()
                shell.wait()
        log=(result/"compositor.log").read_text(errors="replace").splitlines()
        errors=[s for s in log if "ibus" in s.lower() or "flypin" in s.lower() or "JS ERROR" in s or "Unknown option" in s]
        print("::notice title=GNOME session::"+" / ".join((errors or log)[-5:])[:800])
        if (result/"order.txt").is_file():
            print("::notice title=GNOME overlap::"+(result/"order.txt").read_text()[-700:].replace("\n"," / "))

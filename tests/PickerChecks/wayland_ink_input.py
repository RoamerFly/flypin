"""Wayland window-stream annotation. Use real clicks and the real recorder.

The grant and destination come from the same private portal as record-key.
The GTK receiver is separate from the granted green PipeWire test stream.
"""
from pathlib import Path
import shutil
import subprocess as sp

import cv2
import numpy as np
from PIL import Image


def save_portal(bus,root,destination,*,quick=True):
    from gi.repository import Gio,GLib
    schema = Gio.DBusNodeInfo.new_for_xml("""<node>
    <interface name="org.freedesktop.portal.FileChooser">
        <method name="SaveFile"><arg type="s" direction="in"/><arg type="s" direction="in"/>
        <arg type="a{sv}" direction="in"/><arg type="o" direction="out"/></method>
    </interface></node>""")
    calls = []
    def receive(conn,sender,path,interface,method,args,reply):
        try:
            _,title,options = args.unpack()
            assert method=="SaveFile" and not calls and title==("保存快速 MP4" if quick else "导出录屏"),title
            if quick:
                assert options["current_name"].endswith(".mp4")
            else:
                assert options["current_name"].startswith("录屏-") and len(options["filters"])==3,options
            assert not destination.exists()
            calls.append(method)
            request = root+"/request/"+sender[1:].replace(".","_")+"/"+options["handle_token"]
            reply.return_value(GLib.Variant("(o)",(request,)))
            result = {"uris":GLib.Variant("as",[destination.as_uri()])}
            conn.emit_signal(sender,request,"org.freedesktop.portal.Request","Response",
                             GLib.Variant("(ua{sv})",(0,result)))
        except Exception as exc:
            calls.append(repr(exc))
            reply.return_dbus_error("org.freedesktop.portal.Error.Failed",str(exc))
    bus.register_object(root,schema.interfaces[0],receive)
    return calls


def locate(out,part,label,snap,settle):
    path = Path("ink-"+part+".png")
    ref = cv2.imread(str(shutil.copy2(path,out/path.name)))
    top = 28 if part=="bar" else 4  # exclude only the changing timer
    patch = ref[top:-4,4:-4]
    assert patch.std()>2
    for _ in range(7):
        screen = np.ascontiguousarray(np.asarray(snap(label))[:,:,::-1])
        _,score,_,(x,y) = cv2.minMaxLoc(cv2.matchTemplate(screen,patch,cv2.TM_CCOEFF_NORMED))
        actual = screen[y:y+patch.shape[0],x:x+patch.shape[1]]
        agree = np.mean(cv2.absdiff(patch,actual).max(axis=2)<=8)
        if score>.72 and agree>.78:
            return x-4,y-top
        settle(.18)
    raise AssertionError((label,"missing compositor pixels",round(score,3),round(float(agree),3)))


PROBES = [(40,22),(130,22),(50,60),(160,60),(241,90)]
COLORS = [(124,238,192),(255,215,0),(255,255,255),(0,191,255),(216,74,47)]
MASKS = [0,1,3,7,15,31,15,31,0,31,0,31]


def verify_layers(out,layers):
    assert len(layers)==len(MASKS),layers
    frame_numbers = []
    for index,(path,mask) in enumerate(zip(layers,MASKS)):
        frame_numbers.append(int(path.stem[4:]))
        with Image.open(shutil.copy2(path,out/path.name)) as image:
            assert image.size==(420,165) and image.mode=="RGBA",image.size
            pixels = np.asarray(image)
            for i,((x,y),color) in enumerate(zip(PROBES,COLORS)):
                expected = (*color,255) if mask & (1<<i) else (0,0,0,0)
                assert image.getpixel((x,y))==expected,(index,i,image.getpixel((x,y)),expected)
                if i<4 and mask & (1<<i):
                    span = pixels[y-15:y+16,x,3].sum()/255
                    assert abs(span-(3,6,12,5)[i])<.2,(index,i,span)
            if mask==0:
                assert pixels[:,:,3].max()==0,"clear left opaque pixels"
            if mask==31:
                assert image.getpixel((191,25))==(*COLORS[1],255),"arrow head"
                for p in ((50,100),(160,100),(236,90),(266,90),(280,144)):
                    assert image.getpixel(p)[3]==0,("filled or misplaced shape",p)
    assert frame_numbers[0]==0 and all(b-a>=2 for a,b in zip(frame_numbers,frame_numbers[1:])),frame_numbers
    return frame_numbers


def verify_movie(out,movie,frames):
    target = shutil.copy2(movie,out/movie.name)
    raw = sp.check_output(["ffmpeg","-nostdin","-v","error","-xerror","-i",target,"-an",
                           "-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","-"],timeout=15)
    # FFV1 pads the odd 165-pixel crop to an even 166 for H.264.
    rgb = np.frombuffer(raw,np.uint8).reshape(-1,166,420,3)
    assert len(rgb)>=frames[-1]+2,(len(rgb),frames)
    measured = np.zeros(len(rgb),np.int16)
    for bit,((x,y),color) in enumerate(zip(PROBES,COLORS)):
        probe = rgb[:,y,x,:].astype(np.int16)
        green = np.abs(probe-[0,255,0]).max(axis=1)<42
        matched = np.abs(probe-color).max(axis=1)<72
        bad = np.flatnonzero(~green & ~matched)
        assert not len(bad),(bit,int(bad[0]),probe[bad[0]].tolist())
        measured[matched] |= (1<<bit)
    actual = [(i,int(mask)) for i,mask in enumerate(measured) if i==0 or measured[i-1]!=mask]
    expected = list(zip(frames,MASKS))
    (out/"ink-frames.txt").write_text(f"PNG={expected}\nMP4={actual}\n")
    assert actual==expected,("MP4 transition mismatch",actual,expected)
    return len(rgb)


def record(out,bus,root,cast,origin,cx,cy,move,xd,key,click,wait,settle,snap,observed):
    from gi.repository import Gdk
    movie = Path.home()/"ink.mp4"
    chooser = save_portal(bus,root,movie)
    click(cx,cy-52)           # Quick MP4
    click(cx+143,cy)          # Start recording
    wait(lambda:chooser,"private MP4 destination")
    assert chooser==["SaveFile"],chooser
    wait(lambda:"ink bar ready" in observed(),"recording worker and toolbar",20)
    assert observed().count("options start clicked")==1 and "Close" not in cast
    session, = Path.home().glob(".FlyPin-*")
    def layers():
        return sorted(session.glob("ink-??????????.png"))
    def buttons():
        return {r[2]:r[3:] for r in map(str.split,observed()) if r[:2]==["ink","button"]}
    def press(origin,id):
        values = buttons()[id]
        click(origin[0]+int(values[0]),origin[1]+int(values[1]))
    move(30,70)
    bar = locate(out,"bar","recording",snap,settle)
    press(bar,"draw")
    wait(lambda:"ink board ready" in observed(),"actual video reference and ink controls")
    move(30,70)
    settle(.28)
    board = locate(out,"board","drawing",snap,settle)
    controls = buttons()
    names = ["ink-","ink-pen","ink-arrow","ink-box","ink-ellipse","ink-number",
             "inkColor","inkWidth","inkUndo","inkRedo","inkClear"]
    positions = [0,97,161,225,289,353,0,85,181,254,327]
    widths = [94,61,61,61,61,61,82,92,70,70,76]
    ox,oy = map(int,controls["ink-"][:2])
    for i,name in enumerate(names):
        x,y,w,h = map(int,controls[name][:4])
        assert abs((x-ox+47)-positions[i]-widths[i]/2)<=1 and abs(y-oy-(0 if i<6 else 37))<=1,(name,x,y)
        assert (w,h)==(widths[i],33) and controls[name][4]==f"enabled={i<8}",(name,controls[name])
    assert controls["ink-pen"][5]=="active=True"
    canvas, = [s for s in observed() if s.startswith("ink canvas ")]
    left,top,right,bottom,width,height = map(float,canvas.split()[2:])
    assert (width,height)==(420,165) and min((right-left)/width,(bottom-top)/height)>1,canvas
    def at(x,y):
        return (board[0]+round(left+(x+.5)*(right-left)/width),
                board[1]+round(top+(y+.5)*(bottom-top)/height))
    assert not layers()
    for index,(x,y,u,v) in enumerate([(12,22,80,22),(105,22,200,22),(16,60,95,146),
                                       (120,60,200,146),(251,90,280,144)]):
        if index:
            press(board,names[index+1])
        press(board,"inkColor")
        press(board,"inkWidth")
        before = layers()
        move(*at(x,y))
        settle(.09)
        xd("mousedown",1)
        try:
            settle(.18)
            move(*at(u,v))
            settle(.18)
            if index==4:
                wait(lambda:len(layers())==6,"number committed on press")
            else:
                assert layers()==before,("premature commit",index)
        finally:
            xd("mouseup",1)
        wait(lambda:len(layers())==index+2,"completed ink gesture "+names[index+1])
        settle(.25)
    snap("five-tools")
    for index,action in enumerate(("ctrl+z","ctrl+y","inkClear","inkUndo","inkRedo","inkUndo")):
        if action.startswith("ctrl"):
            key(action)
        else:
            press(board,action)
        wait(lambda:len(layers())==index+7,"ink history "+action)
        settle(.25)
    frames = verify_layers(out,layers())
    press(board,"ink-")
    wait(lambda:"ink board hidden" in observed(),"operate desktop hides board")
    settle(.3)
    # A separate GTK application consumes this click. Hide its own window on
    # release so the compositor can return focus to the real recording bar.
    receiver = origin.get_child()
    clicks = []
    receiver.set_above_child(True)
    receiver.add_events(Gdk.EventMask.BUTTON_PRESS_MASK|Gdk.EventMask.BUTTON_RELEASE_MASK)
    receiver.connect("button-press-event",lambda _,e:clicks.append(("down",e.button)))
    def released(_,event):
        clicks.append(("up",event.button))
        origin.hide()
    receiver.connect("button-release-event",released)
    settle(.15)
    desktop = snap("desktop")
    point = next(p for p in ((120,795),(1480,795),(120,190),(1480,190)) if desktop.getpixel(p)==(56,74,98))
    click(*point)
    wait(lambda:len(clicks)>=2,"GTK desktop accepts the next click")
    assert clicks==[("down",1),("up",1)] and "Close" not in cast,clicks
    settle(.25)
    bar = locate(out,"bar","stopping",snap,settle)
    press(bar,"save")
    wait(lambda:movie.is_file() and "Close" in cast,"MP4 export and release shared stream",25)
    count = verify_movie(out,movie,frames)
    return (f"F09-13 shared preview 420x165, 11 controls, five tools, Ctrl+Z/Y, clear and undo/redo, "
            f"GTK 1 click after hide, recording MP4 {count} frames, {len(frames)} exact layer transitions")

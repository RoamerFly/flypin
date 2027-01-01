"""Cross the boundary of two RandR monitors on a private X server."""
from pathlib import Path
import io
import os
import subprocess as sp
import time

from x11_scroll_pointer import tray


def main():
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    assert "xvfb-run." in os.environ["XAUTHORITY"] and not os.getenv("WAYLAND_DISPLAY")
    assert Path.home().parent==Path(os.environ["RUNNER_TEMP"]) and Path.cwd()==Path.home()/"FlyPin"
    def run(*args):
        return sp.check_output(list(map(str,args)),text=True,timeout=5).strip()
    offset=os.environ.get("FLYPIN_OFFSET_TEST")=="1"
    right="1024/181x660/116+1024+108" if offset else "1024/271x768/203+1024+0"
    seam=os.getenv("FLYPIN_SEAM")
    left="1024/271x768/203+0+0"
    if seam=="left":
        left,right="1024/181x660/116+0+108","1024/271x768/203+1024+0"
    for name,rect,port in (("left",left,"screen"),("right",right,"none")):
        run("xrandr","--setmonitor",name,rect,port)
    heads=run("xrandr","--listactivemonitors")
    print("::notice title=X11 RandR::"+" / ".join(heads.splitlines()))
    assert heads.startswith("Monitors: 2") and "right" in heads and "left" in heads
    import gi
    gi.require_version("Gtk","3.0")
    from gi.repository import Gtk,Gdk,GLib
    from PIL import Image,ImageDraw
    bus,icons=tray()
    canvas=Image.new("RGB",(2048,768))
    draw=ImageDraw.Draw(canvas)
    for i in range(2048):
        draw.line((i,0,i,767),fill=(i%251,43 if i<1024 else 203,(i*7)%239))
    for y in range(0,768,11):
        draw.line((0,y,2047,y),fill=(29,y%253,111))
    canvas.save("canvas.png")
    window=Gtk.Window()
    window.set_decorated(False)
    window.move(0,0)
    content=Gtk.Image.new_from_file("canvas.png")
    window.add(content)
    window.show_all()
    trace=Path("scroll-state.txt")
    def state():
        return trace.read_text().splitlines()[-1] if trace.exists() and trace.stat().st_size else "-"
    def wait(check,label):
        end=time.monotonic()+14
        while True:
            while GLib.MainContext.default().iteration(False):
                pass
            if check(): return
            assert time.monotonic()<end,(label,state())
            time.sleep(.02)
    def settle(t):
        end=time.monotonic()+t
        wait(lambda:time.monotonic()>end,"settle")
    def xd(*args):
        return run("xdotool",*args)
    settle(.6)
    run("scrot","reference.png")
    assert Image.open("reference.png").convert("RGB").tobytes()==canvas.tobytes(),"canvas geometry"
    clip=Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    xd("mousemove",490 if seam=="left" else 1500,490)
    app=sp.Popen(["./FlyPin.Save"])
    try:
        wait(lambda:icons and state()=="resident","tray ready")
        settle(.5)
        xd("key","F1")
        wait(lambda:state()=="picker","global F1")
        settle(.5)
        if seam in ("left","right"):
            target=Path(os.environ["FLYPIN_DUAL_OUTPUT"])
            layout=Path("screens.txt").read_text()
            (target/"screens.txt").write_text(heads+"\n"+layout)
            print("::notice::"+layout.replace("\n"," / "))
            active=xd("getactivewindow")
            assert int(xd("getwindowpid",active))==app.pid
            g=dict(s.split("=",1) for s in xd("getwindowgeometry","--shell",active).splitlines())
            assert tuple(int(g[k]) for k in ("X","Y","WIDTH","HEIGHT"))==(0,0,2048,768),g
            if os.getenv("FLYPIN_SEAM_HINT")=="1":
                xd("mousemove",1023,300)
                settle(.5)
                run("scrot",target/"continuous.png")
                across=Image.open(target/"continuous.png").convert("RGB")
                shared=sum(rgb in ((243,248,246),(7,29,32))
                           for rgb in across.crop((1024,326,1500,353)).getdata())
                assert shared>1800,shared
                xd("mousemove",1023,30)
                settle(.5)
                run("scrot",target/"hint.png")
                screen=Image.open(target/"hint.png").convert("RGB")
                def panel(left,right):
                    return sum(rgb in ((243,248,246),(7,29,32))
                               for rgb in screen.crop((left,56,right,83)).getdata())
                visible,gap=panel(650,1024),panel(1024,1500)
                expected="#%02X%02X%02X"%canvas.getpixel((1023,30))
                print(f"::notice::hint visible={visible} gap={gap} expected={expected}")
                assert visible>1800 and gap==0,(visible,gap)
                xd("key","c")
                wait(lambda:clip.wait_for_text()==expected,"edge pixel "+expected)
                (target/"checks.txt").write_text(f"continuous={shared} 1023,30 visible={visible} gap={gap} clipboard={expected}")
                return
            box=(751,109,1318,438)
            x,y,r,b=box
            start,end=((x,y),(r,b)) if seam=="left" else ((r,b),(x,y))
            xd("mousemove",*start,"sleep",.15,"mousedown",1,"sleep",.12,"mousemove",1024,235,
               "sleep",.25,"mousemove",*end,"sleep",.28,"mouseup",1)
            wait(lambda:state().startswith("toolbar "),"selection across offset seam")
            settle(.3)
            run("scrot",target/"selection.png")
            shot=Image.open(target/"selection.png").convert("RGB")
            def surface(left,top,right,bottom):
                # Read the actual light toolbar and label backgrounds from X11.
                pts=[(i,j) for j in range(top,bottom) for i in range(left,right)
                     if shot.getpixel((i,j))==(243,248,246)]
                assert len(pts)>1200,(left,top,len(pts))
                return [(min(axis),max(axis)) for axis in zip(*pts)]
            label=surface(x,70,1010,145)
            bar=surface(1024,b,2048,b+92)
            positions=f"{seam} label={label} toolbar={bar}"
            print("::notice::"+positions)
            (target/"positions.txt").write_text(positions)
            assert label[0][0]==x and (label[1][0]==y+5 if seam=="left" else label[1][1]==y-3),positions
            assert abs(bar[1][0]-b-10)<=1,positions
            (target/"selection.txt").write_text(trace.read_text())
            expected=canvas.crop(box)
            expected.save(target/"expected.png")
            xd("key","Return")
            wait(clip.wait_is_image_available,"mixed scale PNG")
            got=Image.open(io.BytesIO(clip.wait_for_image().save_to_bufferv("png",[],[])[1])).convert("RGB")
            got.save(target/"actual.png")
            report=f"{seam} {start} to {end} {trace.read_text().splitlines()[-2:]} clipboard={got.size}"
            print("::notice::"+report)
            assert f"toolbar {x} {y} {r-x} {b-y}" in (target/"selection.txt").read_text().splitlines(),report
            assert got.size==expected.size and got.tobytes()==expected.tobytes(),report
            screens=[list(map(float,s.split())) for s in layout.splitlines() if not s.startswith("host ")]
            assert len(screens)==2 and sorted(s[-1] for s in screens)==[1.25,1.5],screens
            (target/"checks.txt").write_text(f"PASS F01-03 {report} {(r-x)*(b-y)} pixels exact")
            return
        if os.getenv("FLYPIN_PIN_OFFSET")=="1":
            box=(1660,362,2044,610)
            target=Path(os.environ["FLYPIN_DUAL_OUTPUT"])
            xd("mousemove",1660,362,"sleep",.15,"mousedown",1,"sleep",.15,
               "mousemove",1820,420,"sleep",.2,"mousemove",2044,610,"sleep",.2,"mouseup",1)
            wait(lambda:state()=="toolbar 1660 362 384 248","right edge selection")
            events=Path("opened.txt")
            before=events.read_text().splitlines() if events.exists() else []
            xd("key","ctrl+t")
            wait(lambda:state()=="resident","picker closed")
            xd("mousemove",500,400)
            settle(.9)
            # An undecorated desktop-sized surrogate is treated as fullscreen
            # by Openbox. Use an ordinary foreground window over the pin.
            print("::notice title=Before foreground::"+xd("getactivewindow")+" "+run("xprop","-id",window.get_window().get_xid(),"_NET_WM_STATE"))
            window.hide()
            window=Gtk.Window()
            window.set_decorated(False)
            window.move(1360,225)
            Image.new("RGB",(688,490),"#401941").save("background.png")
            content=Gtk.Image()
            window.add(content)
            content.set_from_file("background.png")
            window.show_all()
            window.present()
            settle(.7)
            def visible():
                matches=xd("search","--onlyvisible","--pid",app.pid).splitlines()
                result=[]
                for win in matches:
                    geom=dict(s.split("=",1) for s in xd("getwindowgeometry","--shell",win).splitlines())
                    x,y,w,h=(int(geom[k]) for k in ("X","Y","WIDTH","HEIGHT"))
                    if w>4 and h>4: result.append((win,(x,y,x+w,y+h)))
                return result
            active=xd("getactivewindow")
            print("::notice title=Foreground::"+active+" "+run("xprop","-id",active,"_NET_WM_STATE"))
            assert int(active)==window.get_window().get_xid()
            if os.getenv("FLYPIN_PIN_MOVE") in ("1","2"):
                def check(label,expected):
                    current=visible()
                    assert len(current)==1 and current[0][1]==expected,(label,current,expected)
                def drag(x,y,dx,dy):
                    xd("mousemove",x,y,"sleep",.15,"mousedown",1,"sleep",.15,
                       "mousemove",x+dx//2,y+dy//2,"sleep",.15,"mousemove",x+dx,y+dy,"sleep",.2,"mouseup",1)
                    settle(.35)
                if os.getenv("FLYPIN_PIN_MOVE")=="1":
                    xd("mousemove",1850,450,"click",1)
                    settle(.55)
                    assert xd("getactivewindow")==visible()[0][0],("focus",xd("getactivewindow"),visible())
                    origin=(1650,352,2054,620)
                    for key,dx,dy in [("Left",-1,0),("Up",-1,-1),("Right",0,-1),("Down",0,0)]:
                        xd("key",key)
                        settle(.3)
                        check(key,(1650+dx,352+dy,2054+dx,620+dy))
                    xd("key","l","sleep",.3,"key","Left")
                    drag(1662,364,-96,-62)
                    check("locked corner",origin)
                    drag(1800,450,-120,-30)
                    check("locked body",origin)
                    xd("key","l")
                    settle(.4)
                    drag(1662,364,-96,-62)
                    scaled=visible()[0][1]
                    print("::notice title=WM hints::"+run("xprop","-id",visible()[0][0],"WM_NORMAL_HINTS").replace("\n"," "))
                    print("::notice title=Pin resize::"+str(scaled))
                    assert scaled==(1554,290,2054,620),scaled
                    drag(1800,450,-120,-30)
                    check("body move",(1434,260,1934,590))
                settle(2.2)
                run("xrandr","--delmonitor","right")
                left=run("xrandr","--listactivemonitors")
                assert left.startswith("Monitors: 1") and "right" not in left,left
                settle(3.1)
                x,y,r,b=visible()[0][1]
                # 1.0.1 Pin.cs:262 uses a 16px visible image threshold.
                # Openbox can clamp the left edge to 50px before the timer runs.
                vx,vy=max(0,x+10),max(0,y+10)
                vw,vh=min(1024,r-10)-vx,min(768,b-10)-vy
                assert min(vw,vh)>=16,(x,y,r,b)
                px,py=vx+vw//2,vy+vh//2
                drag(px,py,160-x,170-y)
                check("recover from visible image",(160,170,160+r-x,170+b-y))
                run("scrot",target/"recovered.png")
                print(f"::notice title=F04-07 X11::After RandR removal {(x,y,r,b)} visible image {vw}x{vh}, dragged to (160,170) on remaining monitor.")
                return
            shown=visible()
            print("::notice title=Pin geometry::"+str(shown))
            opened=events.read_text().splitlines()[len(before):]
            assert opened==["PinWindow"],opened
            assert len(shown)==1 and shown[0][1]==(1650,352,2054,620),shown
            above=run("xprop","-id",shown[0][0],"_NET_WM_STATE")
            assert "_NET_WM_STATE_ABOVE" in above,above
            run("scrot",target/"after.png")
            screen=Image.open(target/"after.png").convert("RGB")
            assert screen.getpixel((1450,415))==(64,25,65)
            inner=box
            from PIL import ImageChops
            print("::notice title=Pin pixels::"+str(ImageChops.difference(screen.crop(box),canvas.crop(box)).getbbox()))
            got=screen.crop(box)
            expected=canvas.crop(box)
            mismatch=[(x,y) for x in range(384) for y in range(248) if got.getpixel((x,y))!=expected.getpixel((x,y))]
            samples=[(x,y,got.getpixel((x,y)),expected.getpixel((x,y))) for x,y in [(0,0),(1,1),(4,4),(180,100),(380,245)]]
            print(f"::notice title=Pin diff::{len(mismatch)} mismatch, max depth {max((min(x,y,383-x,247-y) for x,y in mismatch),default=-1)}, {samples}")
            assert screen.crop(inner).tobytes()==canvas.crop(inner).tobytes(),"offset crop mismatch"
            print("::notice title=F04-01 X11::Ctrl+T 4 px from right monitor edge. Only the above pin visible, 384x248 at (1660,362), 95232 exact pixels after GTK foreground change.")
            return
        if offset:
            def geometry():
                active=xd("getactivewindow")
                owner=int(xd("getwindowpid",active))
                assert owner==app.pid,("wrong foreground",owner,app.pid,state())
                g=dict(s.split("=",1) for s in xd("getwindowgeometry","--shell",active).splitlines())
                return tuple(int(g[k]) for k in ("X","Y","WIDTH","HEIGHT"))
            seen=[geometry()]
            assert seen==[(0,0,2048,768)],seen
            for key,expected in [("ctrl+shift+a",(1024,108,1024,660)),
                                 ("ctrl+Tab",(0,0,1024,768)),
                                 ("ctrl+shift+Tab",(1024,108,1024,660))]:
                xd("key",key)
                settle(1.3)
                wait(lambda:state()=="picker",key)
                seen.append(geometry())
                assert seen[-1]==expected,(key,seen)
            xd("mousemove",1785,535,"sleep",.15,"mousedown",1,"sleep",.15,
               "mousemove",1500,421,"sleep",.12,"mousemove",1170,247,"sleep",.2,"mouseup",1)
            wait(lambda:state()=="toolbar 146 139 615 288","reverse selection on offset display")
            xd("key","Return")
            wait(clip.wait_is_image_available,"offset PNG")
            raw=clip.wait_for_image().save_to_bufferv("png",[],[])[1]
            got=Image.open(io.BytesIO(raw)).convert("RGB")
            expected=canvas.crop((1170,247,1785,535))
            assert got.size==expected.size and got.tobytes()==expected.tobytes(),got.size
            got.save(Path(os.environ["FLYPIN_DUAL_OUTPUT"])/"offset.png")
            print(f"::notice title=F01-03 offset::single, next, previous {seen}. Reversed 177120 exact RGB pixels.")
            return
        xd("mousemove",765,170,"sleep",.15,"mousedown",1,"sleep",.15,"mousemove",985,250,
           "sleep",.2,"mousemove",1325,410,"sleep",.2,"mouseup",1)
        wait(lambda:state()=="toolbar 765 170 560 240","selection across seam")
        xd("key","Return")
        wait(clip.wait_is_image_available,"PNG")
        raw=clip.wait_for_image().save_to_bufferv("png",[],[])[1]
        got=Image.open(io.BytesIO(raw)).convert("RGB")
        ref=canvas.crop((765,170,1325,410))
        assert got.size==ref.size and got.tobytes()==ref.tobytes(),("seam",got.size)
        print("::notice title=F01-03 X11::F1 from right monitor, drag across x=1024, Enter, 134400 exact RGB pixels from (765,170) including both edges.")
    finally:
        if app.poll() is None: app.terminate()
        app.wait(timeout=6)


if __name__=="__main__":
    try:
        main()
    except Exception as error:
        if Path("moves.txt").exists():
            print("::notice title=Pin moves::"+" / ".join(Path("moves.txt").read_text().splitlines())[-1200:])
        print("::error title=X11 multi::"+repr(error)[:400])
        raise

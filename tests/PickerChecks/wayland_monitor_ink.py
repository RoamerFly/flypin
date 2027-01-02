"""GNOME 46, real virtual-seat clicks on the optional shared-monitor overlay.

The private PipeWire source never includes the desktop. The arrow in the
decoded film must therefore come from FlyPin's own timed recording layer.
"""
from pathlib import Path
import os
import re
import shutil
import numpy as np
from PIL import Image


class Overlay:
    def __init__(self,out,origin,move,xd,click,wait,settle,snap,observed):
        from gi.repository import Gdk
        self.out,self.origin,self.move,self.xd,self.click=out,origin,move,xd,click
        self.wait,self.settle,self.snap,self.observed=wait,settle,snap,observed
        self.events=[]
        self.secondary=os.getenv("FLYPIN_GNOME_INK_SECONDARY")=="1"
        self.dual=os.getenv("FLYPIN_MONITOR_DUAL_INK")=="1"
        if self.dual:
            assert self.secondary and os.getenv("FLYPIN_WAYLAND_MONITOR_INK")=="1"
        self.stroke=(2065,262) if self.secondary else (645,383)
        receiver=origin.get_child()
        receiver.set_above_child(True)
        receiver.add_events(Gdk.EventMask.BUTTON_PRESS_MASK|Gdk.EventMask.BUTTON_RELEASE_MASK)
        for edge in ("press","release"):
            receiver.connect("button-"+edge+"-event",lambda _,e,k=edge:self.events.append(
                (k,e.button,round(e.x),round(e.y)) if self.secondary else (k,e.button)))

    def place_receiver(self):
        screen=self.origin.get_screen()
        screens=[screen.get_monitor_geometry(i) for i in range(screen.get_n_monitors())]
        geometry=[(r.x,r.y,r.width,r.height) for r in screens]
        assert sorted(geometry)==[(0,0,1600,1000),(1600,0,1280,720)],geometry
        self.origin.fullscreen_on_monitor(screen,geometry.index((1600,0,1280,720)))
        self.wait(lambda:"receiver=1600,0,1280,720," in (self.out/"shell-state.txt").read_text().splitlines()[-1],
                  "GTK receiver fullscreen on the secondary monitor",5)
        self.settle(.32)
        self.snap("secondary-gtk")

    def state(self):
        line=(self.out/"shell-state.txt").read_text().splitlines()[-1]
        parts=dict(v.split("=",1) for v in line.split() if "=" in v)
        def rect(name):
            return None if parts[name]=="-" else tuple(map(int,parts[name].split(",")))
        return rect("bar"),rect("board"),parts["pair"]=="true"

    def hidden(self):
        assert self.state()==(None,None,False),("controls mapped while recording",self.state())

    def placed(self):
        def valid():
            bar,board,pair=self.state()
            if self.secondary:
                if not pair or board!=(1920,180,420,165,1) or not bar or bar[2:]!=(446,192,1):
                    return False
                x,y=bar[:2]
                return (1600<=x<=2434 and 0<=y<=528 and
                        (x+446<=1920 or y+192<=180 or x>=2340 or y>=345))
            if not pair or board!=(354,218,840,330,1) or bar[2:]!=(446,192,1):
                return False
            x,y=bar[:2]
            return (0<=x<=1154 and 0<=y<=808 and
                    (x+446<=354 or y+192<=218 or x>=1194 or y>=548))
        self.wait(valid,"GNOME positioned overlay and toolbar outside the crop",5)
        self.settle(.25)
        assert valid(),self.state()
        return self.state()[0][:2]

    def toolbar(self,n,position):
        if self.secondary: print(f"::notice title=GNOME pause {n}::position={position} Shell={self.state()}")
        if n==2:
            assert self.placed()==position,("second pause",position,self.state())
        else:
            bar,board,_=self.state()
            if self.secondary:
                x,y=position
                assert 1600<=x<=2434 and 0<=y<=528 and (x>=2340 or y>=345),("first placement",position)
            assert not board and bar[:4]==(*position,446,192),("first pause",position,bar,board)
        buttons=[s.split()[2:] for s in self.observed() if s.startswith(f"inline {n} ")]
        controls={b[0]:b[1:] for b in buttons}
        ids=["ink-","ink-pen","ink-arrow","ink-box","ink-ellipse","ink-number",
             "inkColor","inkWidth","inkUndo","inkRedo","inkClear"]
        assert len(buttons)==11 and set(controls)==set(ids),buttons
        base,top=map(int,controls["ink-"][:2])
        self.points={}
        for i,id in enumerate(ids):
            x,y,w,h=map(int,controls[id][:4])
            left=[0,97,161,225,289,353,0,85,181,254,327][i]
            assert (w,h)==([94,61,61,61,61,61,82,92,70,70,76][i],33),(id,w,h)
            assert abs(x-base+47-left-w/2)<=1 and abs(y-top-(37 if i>=6 else 0))<=1,(id,x,y)
            enabled=i<8 or n==2 and id in ("inkUndo","inkClear")
            assert controls[id][4:]==[f"enabled={enabled}",f"active={i==0}"],(n,id,controls[id])
            self.points[id]=x,y
        self.bar=position

    def press(self,id):
        dx,dy=self.points[id]
        self.click(self.bar[0]+dx,self.bar[1]+dy)
        self.wait(lambda:"inline clicked "+id in self.observed(),"physical "+id)
        self.bar=self.placed()

    def visible_arrow(self,label):
        image=self.snap(label)
        rgb=image.getpixel(self.stroke)
        assert max(abs(a-b) for a,b in zip(rgb,(216,74,47)))<12,(label,rgb,self.state())

    def draw(self):
        session,=Path.home().glob(".FlyPin-*")
        def layers():
            return sorted(session.glob("ink-??????????.png"))
        assert not layers()
        self.press("ink-arrow")
        if os.getenv("FLYPIN_LATE_INK_MAP")=="1":
            calls=(self.out/"placement.log").read_text().count("member=PlaceMonitor")
            log=(self.out/"gnome.log").read_text(errors="replace")
            hits=re.findall(r"FlyPin withheld placement ([1-4]) input=(\w+)",log)
            assert calls>=6 and len(hits)==4 and hits[-1]==("4","false") and all(v!="true" for _,v in hits),(calls,hits)
            (self.out/"late-map.txt").write_text(f"Before drag placement calls={calls}, pending hit checks={hits}")
        # Only the desktop gesture includes the monitor origin. The video
        # and saved annotation must stay in crop-local coordinates.
        self.move(*((2010,262) if self.secondary else (535,383)))
        self.settle(.12)
        self.xd("mousedown",1)
        try:
            self.settle(.15)
            self.move(*((2250,262) if self.secondary else (1015,383)))
            self.settle(.2)
            assert not layers(),"committed during drag"
        finally:
            self.xd("mouseup",1)
        self.wait(lambda:len(layers())==2,"blank first part and paused arrow")
        empty,marked=layers()
        self.cut=int(marked.stem[4:])
        assert empty.stem=="ink-0000000000" and self.cut>=6,(empty,self.cut)
        with Image.open(shutil.copy2(empty,self.out/empty.name)) as blank:
            assert blank.size==(420,165) and not blank.getchannel("A").getbbox()
        with Image.open(shutil.copy2(marked,self.out/marked.name)) as ink:
            assert ink.size==(420,165)
            for p in ((145,82),(280,82),(318,87),(318,77)):
                assert ink.getpixel(p)==(216,74,47,255),(p,ink.getpixel(p))
            assert ink.getpixel((145,87))[3]==ink.getpixel((350,82))[3]==0
        assert not self.events,("GTK received drawing",self.events)
        self.visible_arrow("ink-active")
        self.press("ink-")
        self.visible_arrow("ink-desktop")
        if self.dual:
            self.draw_in_panel(marked)
            assert layers()==[empty,marked],"paused board created another timeline entry"
            return self.bar
        # Click through the actual stroke. Closing the board or using a
        # point outside it would not demonstrate transparent input.
        self.click(*self.stroke)
        self.wait(lambda:len(self.events)>=2 and self.origin.is_active(),"GTK receives click under the arrow")
        expected=[("press",1,465,262),("release",1,465,262)] if self.secondary else [("press",1),("release",1)]
        assert self.events==expected and layers()==[empty,marked],self.events
        self.bar=self.placed()
        self.visible_arrow("ink-passthrough")
        return self.bar

    def draw_in_panel(self,marked):
        from wayland_ink_input import locate
        dx,dy=map(int,next(s for s in self.observed() if s.startswith("monitor action prompts ")).split()[3:5])
        self.click(self.bar[0]+dx,self.bar[1]+dy)
        self.wait(lambda:"ink board ready" in self.observed(),"paused prompts panel")
        self.move(1380,830)
        self.settle(.35)
        bx,by=locate(self.out,"board","dual-panel",self.snap,self.settle)
        buttons={r[2]:r[3:] for r in map(str.split,self.observed()) if r[:2]==["ink","button"]}
        def press(name):
            info=buttons[name]
            assert "enabled=True" in info,(name,info)
            event="ink clicked "+name
            count=self.observed().count(event)
            self.click(bx+int(info[0]),by+int(info[1]))
            self.wait(lambda:self.observed().count(event)==count+1,"panel "+name)
        # Mint ink on the top row cannot be confused with the inline red arrow.
        for name in ("ink-pen","inkColor","inkWidth","inkWidth"):
            press(name)
        canvas,=[s for s in self.observed() if s.startswith("ink canvas ")]
        left,top,right,bottom,width,height=map(float,canvas.split()[2:])
        assert (width,height)==(420,165) and min((right-left)/width,(bottom-top)/height)>1,canvas
        def at(x):
            return bx+round(left+(x+.5)*(right-left)/width),by+round(top+31.5*(bottom-top)/height)
        self.move(*at(226))
        self.settle(.12)
        self.xd("mousedown",1)
        try:
            self.settle(.15)
            self.move(*at(344))
            self.settle(.2)
        finally:
            self.xd("mouseup",1)
        self.settle(.35)
        self.snap("dual-combined")
        press("ink-")
        self.wait(lambda:"ink board hidden" in self.observed(),"return from prompts to paused toolbar")
        self.move(1380,830)
        self.bar=self.placed()
        self.visible_arrow("dual-after-panel")
        mint=self.snap("dual-overlay").getpixel((1920+280,180+31))
        assert max(abs(a-b) for a,b in zip(mint,(124,238,192)))<12,("panel pen absent on overlay",mint)
        with Image.open(self.out/marked.name) as old, Image.open(shutil.copy2(marked,self.out/"dual.png")) as new:
            assert old.size==new.size==(420,165)
            a,b=np.asarray(old.convert("RGBA")),np.asarray(new.convert("RGBA"))
            assert np.array_equal(a[52:],b[52:]),"original inline arrow replaced by panel ink"
            assert not a[:52,:,3].any() and np.all(b[31,230:341]==[124,238,192,255]),"panel pen missing"

    def verify(self,movie,frames):
        shutil.copy2(movie,self.out/movie.name)
        assert len(frames)>=self.cut+6,(len(frames),self.cut)
        before=frames[:self.cut].astype(np.int16)
        after=frames[self.cut:].astype(np.int16)
        assert np.max(np.abs(before-[0,255,0]))<=12,"first clip changed"
        # The complete second clip must be blue with a red shaft and
        # expanded tip. In particular exclude paused magenta and stale green.
        clean=np.ones((165,420),bool)
        clean[62:103,72:352]=False
        if self.dual:
            clean[12:52,206:364]=False
            mint=np.abs(after[:,31,232:338]-[124,238,192]).max(axis=(1,2))
            assert np.all(mint<58),("panel pen missing or late",mint.tolist())
        assert np.max(np.abs(after[:,clean]-[0,0,255]))<=20,"second clip background changed"
        distance=np.abs(after-[216,74,47]).max(axis=3)
        assert distance[:,82,100:308].max()<58,"missing or late shaft"
        red=(after[:,:,:,0]>140)&(after[:,:,:,2]<132)
        head=red[:,69:96,316:322].sum(axis=1).max(axis=1)
        shaft=red[:,69:96,145].sum(axis=1)
        assert np.all((shaft>=6)&(shaft<=10)&(head>=shaft+2)),(shaft.tolist(),head.tolist())
        for n in (0,self.cut-1,self.cut,len(frames)-1):
            Image.fromarray(frames[n]).save(self.out/f"mp4-{n}.png")
        self.hidden()
        display="800x500, crop 354,218 840x330"
        if self.secondary:
            log=(self.out/"placement.log").read_text(errors="replace")
            mapping=[s for s in self.observed() if s.startswith("mapping controls")]
            assert mapping==["mapping controls opacity=0"]*3,mapping
            controls=log.split("member=PlaceControl\n")[1:]
            assert len(controls)>=2,log[-560:]
            queries=log.split("member=PlaceMonitor\n")[1:]
            assert queries and "member=Place\n" not in log,log[-560:]
            for q in controls+queries:
                values=list(map(int,re.findall(r"\bint32 (-?\d+)",q.split("method call")[0])))
                assert values==[1600,0,1280,720,1920,180,420,165],values
            display=f"1280x720+1600, transparent at preparation and both pauses, PlaceMonitor x{len(queries)}, local 320,180 global 1920,180 420x165"
        if self.dual:
            return (f"F09-09/12/13 GNOME monitor {display}, paused inline arrow and prompts panel pen "
                    f"at frame {self.cut}, MP4 green {self.cut} clean + blue {len(after)} frames with both marks, "
                    f"pen peak={mint.max()}, released")
        return (f"F09-12/13 private GNOME 46 monitor {display}, "
                f"446x192 bar {self.bar}, 11 tools, arrow, GTK click through stroke, F1 twice, "
                f"MP4 green {self.cut} clean + blue {len(after)} with arrow, released")

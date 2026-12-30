"""GNOME 46, real virtual-seat clicks on the optional shared-monitor overlay.

The private PipeWire source never includes the desktop. The arrow in the
decoded film must therefore come from FlyPin's own timed recording layer.
"""
from pathlib import Path
import shutil
import numpy as np
from PIL import Image


class Overlay:
    def __init__(self,out,origin,move,xd,click,wait,settle,snap,observed):
        from gi.repository import Gdk
        self.out,self.origin,self.move,self.xd,self.click=out,origin,move,xd,click
        self.wait,self.settle,self.snap,self.observed=wait,settle,snap,observed
        self.events=[]
        receiver=origin.get_child()
        receiver.set_above_child(True)
        receiver.add_events(Gdk.EventMask.BUTTON_PRESS_MASK|Gdk.EventMask.BUTTON_RELEASE_MASK)
        for edge in ("press","release"):
            receiver.connect("button-"+edge+"-event",lambda _,e,k=edge:self.events.append((k,e.button)))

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
        if n==2:
            assert self.placed()==position,("second pause",position,self.state())
        else:
            bar,board,_=self.state()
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
        rgb=image.getpixel((645,383))
        assert max(abs(a-b) for a,b in zip(rgb,(216,74,47)))<12,(label,rgb,self.state())

    def draw(self):
        session,=Path.home().glob(".FlyPin-*")
        def layers():
            return sorted(session.glob("ink-??????????.png"))
        assert not layers()
        self.press("ink-arrow")
        # Logical crop [354,218 840x330] maps 2:1 to 420x165 video pixels.
        self.move(535,383)
        self.settle(.12)
        self.xd("mousedown",1)
        try:
            self.settle(.15)
            self.move(1015,383)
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
        # Click through the actual stroke. Closing the board or using a
        # point outside it would not demonstrate transparent input.
        self.click(645,383)
        self.wait(lambda:len(self.events)>=2 and self.origin.is_active(),"GTK receives click under the arrow")
        assert self.events==[("press",1),("release",1)] and layers()==[empty,marked],self.events
        self.bar=self.placed()
        self.visible_arrow("ink-passthrough")
        return self.bar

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
        return (f"F09-12/13 private GNOME 46 monitor 800x500, crop 354,218 840x330, "
                f"446x192 bar {self.bar}, 11 tools, arrow, GTK click through stroke, F1 twice, "
                f"MP4 green {self.cut} clean + blue {len(after)} with arrow, released")

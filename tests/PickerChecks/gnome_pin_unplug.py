"""Lifetime of one removable Mutter output in the private hosted Shell."""
import subprocess as sp
import time
from pathlib import Path
from gi.repository import Gio, GLib


class VirtualOutput:
    cast = "org.gnome.Mutter.ScreenCast"
    config = "org.gnome.Mutter.DisplayConfig"

    def __init__(self, env, result, root):
        self.env, self.result, self.root = env, result, root
        self.processes = []
        self.bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        self.last = None
        assert env["FLYPIN_GNOME_PIN_UNPLUG"]=="1" and "DISPLAY" not in env
        if result.name=="scroll-mask-secondary-unplug":
            # The scroll fixture owns an already running, isolated PipeWire.
            assert env["GITHUB_ACTIONS"]=="true" and env["RUNNER_ENVIRONMENT"]=="github-hosted"
            assert Path(env["XDG_RUNTIME_DIR"])==Path.home() and Path.home().parent==Path(env["RUNNER_TEMP"])
            assert Path.home().name.startswith("flypin-weston-") and (Path.home()/"pipewire-0").is_socket()
            assert root==Path.home()/"FlyPin" and env["WAYLAND_DISPLAY"]=="flypin-test"
            return
        assert Path(env["XDG_RUNTIME_DIR"])==Path.home()/"run"
        self.start("pipewire",["pipewire"])
        self.wait((Path.home()/"run/pipewire-0").is_socket,"private PipeWire")
        self.start("wireplumber",["wireplumber"])

    def start(self,name,args):
        with (self.result/(name+".log")).open("wb") as log:
            child=sp.Popen(args,env=self.env,stdout=log,stderr=sp.STDOUT)
        self.processes.append(child)
        return child

    def wait(self,check,label,seconds=6):
        deadline=time.monotonic()+seconds
        while time.monotonic()<deadline:
            for _ in range(24):
                if not GLib.MainContext.default().iteration(False): break
            if check(): return
            time.sleep(.06)
        raise RuntimeError((label,self.last,[p.poll() for p in self.processes]))

    def state(self):
        serial,monitors,logical,_=self.bus.call_sync(self.config,"/org/gnome/Mutter/DisplayConfig",
            self.config,"GetCurrentState",None,None,0,3000,None).unpack()
        devices={spec[0]:[(w,h) for _,w,h,*rest in modes if rest[-1].get("is-current")]
                 for spec,modes,props in monitors}
        active=[(spec[0],x,y,scale,primary) for x,y,scale,transform,primary,specs,props in logical
                for spec in specs]
        self.last=(devices,active,len(logical))
        line=f"serial={serial} {self.last}"
        if getattr(self,"prev",None)!=line:
            print("::notice title=Mutter outputs::"+line)
            with (self.result/"outputs.txt").open("a") as log: print(line,file=log)
            self.prev=line
        return self.last

    def call(self,path,suffix,method,args=None):
        return self.bus.call_sync(self.cast,path,self.cast+suffix,method,args,None,0,4500,None).unpack()

    def attach(self):
        devices,active,count=self.state()
        main,=devices
        assert count==1 and active==[(main,0,0,1,True)] and devices[main]==[(1600,1000)]
        self.initial=self.last
        V=GLib.Variant
        self.session,=self.call("/org/gnome/Mutter/ScreenCast","","CreateSession",V("(a{sv})",({},)))
        stream,=self.call(self.session,".Session","RecordVirtual",V("(a{sv})",({"cursor-mode":V("u",0)},)))
        ids=[]
        self.bus.signal_subscribe(self.cast,self.cast+".Stream","PipeWireStreamAdded",stream,None,0,
            lambda *a:ids.append(a[5].unpack()[0]))
        self.call(self.session,".Session","Start")
        self.wait(lambda:ids,"Mutter virtual output node")
        node,=ids
        self.node=node
        print(f"::notice title=Mutter removable::node={node}")
        self.consumer=self.start("consumer",["gst-launch-1.0","-v","pipewiresrc","path="+str(node),
            "!","video/x-raw,width=1280,height=720","!","fakesink","sync=false"])
        def extended():
            devices,active,count=self.state()
            if count!=2 or len(devices)!=2 or len(active)!=2: return False
            other,=set(devices)-{main}
            return (devices[other]==[(1280,720)] and devices[main]==[(1600,1000)]
                    and (main,0,0,1,True) in active and (other,1600,0,1,False) in active)
        self.wait(extended,"new independent 1280x720 output",12)
        assert self.consumer.poll() is None
        self.extended=self.last

    def remove(self):
        assert self.consumer.poll() is None and self.state()==self.extended
        self.call(self.session,".Session","Stop")
        self.wait(lambda:self.state()==self.initial,"virtual connector destruction")

    def detach(self,child):
        self.remove()
        self.wait((self.root/"remaining").is_file,"Shell monitor removal")
        time.sleep(.45)
        def read(name): return tuple(map(int,(self.root/name).read_text().split()))
        auto=read("remaining")
        print(f"::notice title=Mutter after unplug::same,monitor,active,rect={auto}")
        assert auto[:2]==(1,0)
        (self.root/"removed").touch()
        self.wait(lambda:(self.root/"moved.png").is_file() or child.poll() is not None,"recovery drag",14)
        before,after=read("before-drag"),read("moved")
        print(f"::notice title=Mutter recovery::before={before} moved={after}")
        x,y,w,h=after
        assert before[:3]==(1,0,1) and before[5:]==(w,h)==(360,230)
        assert (x-before[3])**2+(y-before[4])**2>100**2
        assert 0<=x<=1600-w and 35<=y<=1000-h and read("remaining")== (1,0,1,*after)
        assert self.state()==self.initial

    def close(self):
        for proc in reversed(self.processes):
            if proc.poll() is None:
                proc.terminate()
                try: proc.wait(timeout=3)
                except sp.TimeoutExpired:
                    proc.kill()
                    proc.wait()
        if not (self.root/"done").exists():
            for path in [self.result/"consumer.log",self.result/"wireplumber.log",self.root/"remaining",
                         self.root/"before-drag",self.root/"error.txt"]:
                if path.is_file():
                    print("::notice title=unplug "+path.name+"::"+path.read_text(errors="replace")[-640:].replace("\n"," / "))

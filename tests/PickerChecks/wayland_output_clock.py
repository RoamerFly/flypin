"""F09-25. Selected Pulse output and a private native PipeWire monitor grant."""
from contextlib import ExitStack
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess as sp
import sys
import tempfile
import time

from gi.repository import Gio,GLib
from pinned_output_clock import levels,seat
from wayland_record_input import active_links,pipewire_snapshot
from wayland_scroll_pointer import grant


LARGE=os.getenv("CLOCK_4K")=="1"
WIDTH,HEIGHT=(3840,2160) if LARGE else (320,200)


class Monitor:
    expected=["CreateSession","SelectSources","Start","OpenPipeWireRemote"]

    def wait(self,test,reason,timeout=12):
        until=time.monotonic()+timeout
        while True:
            for _ in range(30):
                if not GLib.MainContext.default().iteration(False): break
            if test(): return
            assert time.monotonic()<until and (self.app is None or self.app.poll() in (None,0)),(reason,self.calls)
            time.sleep(.025)

    def paint(self,on):
        temporary=Path("state.tmp")
        temporary.write_text((str(HEIGHT) if on else "0")+" 20 20 0\n")
        temporary.replace("state.txt")

    def open(self,home,start):
        self.calls=[]
        self.app=None
        start("weston","weston","--backend=headless-backend.so","--socket=flypin-clock","--no-config",
              "--width=1600","--height=1000","--idle-time=0",stdout=sp.DEVNULL)
        self.wait((home/"flypin-clock").is_socket,"Weston socket")
        self.bus=Gio.bus_get_sync(Gio.BusType.SESSION)
        db="org.freedesktop.DBus"
        assert self.bus.call_sync(db,"/org/freedesktop/DBus",db,"RequestName",
            GLib.Variant("(su)",("org.freedesktop.portal.Desktop",4)),None,0,2500,None).unpack()==(1,)
        start("pipewire","pipewire",stdout=sp.DEVNULL)
        self.wait((home/"pipewire-0").is_socket,"PipeWire socket")
        start("wireplumber","wireplumber",stdout=sp.DEVNULL)
        time.sleep(.8)
        Path("page.bgrx").write_bytes(bytes((234,61,22,0))*WIDTH*HEIGHT+bytes((46,228,18,0))*WIDTH*(HEIGHT if LARGE else 240))
        self.paint(False)
        start("provider",home/"clock-source",home/"page.bgrx",home/"state.txt","--no-cursor",stdout=sp.DEVNULL)
        def connected():
            sources=[n for n in pipewire_snapshot() if n["type"]=="PipeWire:Interface:Node" and
                     n["info"]["props"].get("node.name")=="flypin-cursor-test"]
            if not sources: return False
            src,=sources
            self.node=src["id"]
            self.serial=int(src["info"]["props"]["object.serial"])
            return True
        self.wait(connected,"controlled monitor")
        self.revoke=grant(self.bus,self.node,self.serial,self.calls,"clock-monitor")
        self.app=start("desktop",home/"FlyPin.Save",stdout=sp.DEVNULL)
        self.wait(Path("socket.ready").is_file,"portal crop socket",22)
        self.address=Path("socket.ready").read_text()
        assert Path(self.address).is_socket() and Path(self.address).parent.parent==home
        self.probe()

    def verify_corners(self,out,frames,cut):
        import numpy as np
        data=sp.check_output(["ffmpeg","-nostdin","-v","error","-i",out/"selected.mp4",
            "-map","0:v:0","-vf","scale=40:16:flags=area","-fps_mode","passthrough",
            "-pix_fmt","gray","-f","rawvideo","pipe:1"],timeout=16)
        grid=np.frombuffer(data,np.uint8).reshape(frames,16,40)
        stamps=np.stack([grid[:,y,x:x+14] for y in (0,15) for x in (0,26)],axis=1)
        assert np.all((stamps<65)|(stamps>185)),("corrupt corner",stamps.min(),stamps.max())
        values=(stamps>128)@(1<<np.arange(14))
        assert np.all((values>>12)==np.arange(4)),"wrong corner identity"
        seq=values&4095
        assert np.all(seq==seq[:,:1]),"torn frame"
        step=np.diff(seq[:,0])%4096
        gap=int(step[cut-1]) if cut else 0
        live=np.delete(step,cut-1) if cut else step
        details=dict(corners=frames*4,first=int(seq[0,0]),last=int(seq[-1,0]),pauseSkip=gap,
                     maxLiveStep=int(live.max()),repeats=int((live==0).sum()))
        print(f"::notice title=Wayland four corners::{details}")
        assert live.max()<25 and (not cut or 25<=gap<500),details
        return details

    def probe(self):
        assert self.calls==self.expected and active_links(self.node)==1,self.calls
        src,=[n for n in pipewire_snapshot() if n["id"]==self.node]
        assert int(src["info"]["props"]["object.serial"])==self.serial

    def camera_take(self,worker,reply,routes,folder,out):
        import numpy as np
        # Both segments open a new diagnostic camera. Check actual FFV1
        # fragments and the exported cut, including the first frame of each.
        small=os.getenv("CLOCK_SMALL_PIP")=="1"
        waiting=os.getenv("FLYPIN_CAMERA_WAIT_PAUSE")=="1"
        dropped=os.getenv("CLOCK_CAMERA_DROP")=="1"
        revoke=os.getenv("CLOCK_CAMERA_REVOKE")=="1"
        audio_ready=os.getenv("CLOCK_REVOKE_AUDIO")=="1"
        assert not audio_ready or revoke
        assert not (revoke and dropped)
        corner=int(os.getenv("CLOCK_CORNER","0"))
        assert 0<=corner<=3
        counts=[]
        startup=[]
        revoked={}
        def sealed():
            clip,=folder.glob("*.mkv")
            return (clip.name,clip.stat().st_mtime_ns,hashlib.sha256(clip.read_bytes()).hexdigest())
        def pulse_events():
            assert self.audio_watch.poll() is None
            return [s for s in (out/"pulse-events.txt").read_text().splitlines() if " on source-output #" in s]
        for take in (1,2):
            if take==2:
                Path("prepare").touch()
                self.wait(Path("prepared").is_file,"prepare camera resume")
            started=time.monotonic()
            if revoke and take==2:
                original=sealed()
                self.probe()
                self.wait(lambda:any("'remove'" in e for e in pulse_events()),"first Pulse stream released",3)
                before=pulse_events()
                assert sum("'new'" in e for e in before)==1,before
                # Start the second camera but revoke before the delayed frame
                # arrives. Leave the provider alive and the worker paused.
                print("start-camera",file=worker.stdin,flush=True)
                self.wait(lambda:any(p.is_socket() for p in Path.cwd().glob("flypin-camera-*/v")),
                          "resume camera socket",3)
                if audio_ready:
                    reply(None,"CAMERA_READY")
                    reply("commit","AUDIO_READY")
                    assert len(routes())==1 and sealed()==original
                else:
                    assert (out/"worker.log").read_text().count("CAMERA_CONNECTED")==1
                self.revoke()
                self.bus.flush_sync(None)
                self.wait(Path("revoked").is_file,"WindowCast received Session.Closed",4)
                if not audio_ready:
                    assert (out/"worker.log").read_text().count("CAMERA_CONNECTED")==1,"missed camera warm-up"
                    assert reply(None,"CAMERA_READY")=="CAMERA_READY"
                    assert not routes()
                self.wait(lambda:active_links(self.node)==0,"revoked PipeWire link",4)
                assert sealed()==original
                assert reply("cancel","CAMERA_CANCELLED")=="CAMERA_CANCELLED"
                assert not routes() and sealed()==original
                assert not list(Path.cwd().glob("flypin-camera-*")),"camera socket retained after cancel"
                assert self.calls==self.expected
                Path("end").touch()
                self.wait(lambda:self.app.poll() is not None,"revoked session release")
                assert self.app.returncode==0 and self.calls==self.expected+["Close"],self.calls
                revoked=dict(phase="audio ready" if audio_ready else "camera warm-up",sha256=original[2],calls=self.calls)
                break
            if revoke or small or waiting:
                assert reply("start-camera","CAMERA_READY")=="CAMERA_READY"
                assert not routes() and len(list(folder.glob("*.mkv")))==take-1
                reply("commit","AUDIO_READY")
                reply("encode","RECORDING")
            else:
                reply("start","RECORDING")
            startup.append(round((time.monotonic()-started)*1000))
            assert startup[-1]>=700,startup
            self.probe()
            if dropped and take==1:
                self.wait(lambda:"CAMERA_LOST" in (out/"worker.log").read_text(),"camera disconnect",6)
                self.probe()
                time.sleep(1.5)
            else:
                time.sleep(2)
            total=int(reply("pause",f"PAUSED {take} ").split()[2])
            counts.append(total-sum(counts))
            assert counts[-1]>=20 and not routes(),counts
            assert not list(Path.cwd().glob("flypin-camera-*")),"camera socket retained after pause"
        if not revoke: self.close()
        assert reply("export","EXPORTED ",30)==f"EXPORTED {total}"
        print("quit",file=worker.stdin,flush=True)
        assert worker.wait(timeout=6)==0
        log=(out/"worker.log").read_text().splitlines()
        events=[e for e in log if e.startswith("CAMERA_")]
        expected=["CAMERA_CONNECTED","CAMERA_LOST","CAMERA_CONNECTED"] if dropped else ["CAMERA_CONNECTED"]*2
        if waiting:
            assert startup[0]>=1500
            expected=["CAMERA_WAITING","CAMERA_CONNECTED"]
        assert events==expected,events
        if revoke:
            assert sealed()==original and active_links(self.node)==0
            assert log.count("MONITOR_CONNECTED")==1+int(audio_ready) and not routes(),log
            if audio_ready:
                self.wait(lambda:sum("'remove'" in e for e in pulse_events())==2,"Pulse released",3)
                assert sum("'new'" in e for e in pulse_events())==2,pulse_events()
            else:
                assert pulse_events()==before,pulse_events()
            revoked.update(pulse=pulse_events(),linksAfterExport=0)
        sources=sorted(folder.glob("clip-*.mkv"))
        assert len(sources)==len(counts)
        first=sources[0]
        report=dict(corner=corner,frames=counts,startupMs=startup,delayMs=700,events=events,clips=[])
        if revoke: report["revocation"]=revoked
        for source,n in [*zip(sources,counts),(folder/"output.mp4",total)]:
            movie=out/source.name
            shutil.copy2(source,movie)
            def decode(*args):
                return sp.check_output(["ffmpeg","-nostdin","-v","error","-i",movie,*args,"pipe:1"],timeout=12)
            raw=decode("-map","0:v:0","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo")
            h,w=(44,60) if small else (128,320)
            frames=np.frombuffer(raw,np.uint8).reshape(n,h,w,3)
            # Windows order: lower right, lower left, upper right, upper left.
            # Stay inside the 42x32 camera and clear of the desktop timestamps.
            if small:
                samples=[frames[:,y:y+6,x:x+8].mean(axis=(1,2))
                         for y in (36,2) for x in (50,2)]
            else:
                samples=[frames[:,y:y+18,x:x+26].mean(axis=(1,2))
                         for y in (102,8) for x in (286,8)]
            for index,other in enumerate(samples):
                if index!=corner:
                    assert np.all((other[:,2]>200)&(other[:,0]<50)&(other[:,1]<90)),(movie.name,index,other)
            pip=samples[corner]
            desk=(frames[:,14:30,20:40] if small else frames[:,48:80,128:192]).mean(axis=(1,2))
            red=(pip[:,0]>220)&(pip[:,1]<30)&(pip[:,2]<30)
            if waiting:
                cut=0 if source==sources[1] else counts[0]
                blue=(pip[:,2]>200)&(pip[:,0]<50)&(pip[:,1]<90)
                assert blue[:cut].all() and red[cut:].all(),(movie.name,pip)
            elif dropped and source!=sources[1]:
                blue=(pip[:,2]>200)&(pip[:,0]<50)&(pip[:,1]<90)
                if source==first:
                    # The camera may leave at a different frame on a slow runner.
                    # Demand a continuous red prefix then a transparent overlay.
                    cut=int(red.sum())
                    assert 5<=cut<=n-6,(cut,n)
                    report["lossFrame"]=cut
                cut=report["lossFrame"]
                assert red[:cut].all() and blue[cut:counts[0]].all() and red[counts[0]:].all(),(movie.name,pip)
            else:
                assert red.all(),(movie.name,np.flatnonzero(~red),pip[~red][:3])
            assert np.all((desk[:,2]>200)&(desk[:,0]<50)&(desk[:,1]<90)),movie.name
            audio=json.loads(sp.check_output(["ffprobe","-v","error","-select_streams","a:0",
                "-show_entries","stream=channels,sample_rate","-of","json",movie],timeout=10))["streams"][0]
            assert audio["channels"]==2 and int(audio["sample_rate"])==48000,audio
            stereo=np.frombuffer(decode("-map","0:a:0","-f","s16le"),dtype="<i2").reshape(-1,2)
            assert abs(len(stereo)-4000*n)<=1024,(len(stereo),n)
            # Keep both channels independent across the pause cut.
            tones=[]
            for channel in stereo.T:
                default,chosen,_=np.median(levels(channel.tobytes()),axis=0).round().astype(int).tolist()
                assert chosen>1800 and default<300,(chosen,default)
                tones.append(dict(chosen=chosen,default=default))
            report["clips"].append(dict(name=movie.name,cameraFrames=int(red.sum()),first=pip[0].tolist(),
                last=pip[-1].tolist(),samples=len(stereo),channels=tones))
        (out/"camera.json").write_text(json.dumps(report,indent=2))
        return report

    def close(self):
        self.probe()
        Path("end").touch()
        self.wait(lambda:self.app.poll() is not None,"portal release")
        assert self.app.returncode==0 and self.calls==self.expected+["Close"] and active_links(self.node)==0,self.calls


def launch(binary,provider):
    out=Path.cwd()/"artifacts/parity/wayland-input/wayland-output-clock"
    if os.getenv("CLOCK_CAMERA_REVOKE")=="1":
        assert os.getenv("CLOCK_CAMERA")=="1" and os.getenv("CLOCK_CAMERA_DROP")!="1"
        out=out/"revoke"
    if os.getenv("CLOCK_CORNER") is not None:
        out=out/f"corner-{int(os.environ['CLOCK_CORNER'])}"
    out.mkdir(parents=True)
    with tempfile.TemporaryDirectory(prefix="pinned-",dir=os.environ["RUNNER_TEMP"]) as work:
        home=Path(work)
        shutil.copytree(binary,home,dirs_exist_ok=True,ignore=shutil.ignore_patterns("env"))
        # copytree applies the public build folder's mode even to an existing directory.
        home.chmod(0o700)
        assert home.stat().st_mode & 0o777 == 0o700
        shutil.copytree(binary.parent.parent/"FlyPin.Recording/release",home/"env/recorder")
        (home/"env/bin").mkdir()
        shutil.copy2(binary/"libflypin-portal.so",home/"env/bin")
        shutil.copy2(provider,home/"clock-source")
        shutil.copy2(shutil.which("ffmpeg"),home/"env/bin/ffmpeg")
        pulse=home/"pulse"
        pulse.mkdir(mode=0o700)
        env={k:v for k,v in os.environ.items() if k not in ("DISPLAY","XAUTHORITY","SWAYSOCK") and not
             k.startswith(("PULSE_","DBUS_","XDG_","WAYLAND_","FLYPIN_","PIPEWIRE_"))}
        if os.getenv("FLYPIN_CAMERA_WAIT_PAUSE")=="1" and os.getenv("CLOCK_CAMERA")=="1":
            env["FLYPIN_CAMERA_WAIT_PAUSE"]="1"
        env.update(HOME=work,TMPDIR=work,XDG_RUNTIME_DIR=work,XDG_CONFIG_HOME=work+"/config",XDG_DATA_HOME=work+"/data",
                   XDG_CACHE_HOME=work+"/cache",XDG_SESSION_TYPE="wayland",WAYLAND_DISPLAY="flypin-clock",
                   PULSE_SERVER="unix:"+str(pulse/"native"),PULSE_RUNTIME_PATH=str(pulse),
                   PULSE_STATE_PATH=str(pulse),PULSE_COOKIE=str(pulse/"cookie"),LANG="C.UTF-8",
                   NO_AT_BRIDGE="1",LIBGL_ALWAYS_SOFTWARE="1")
        sp.run(["dbus-run-session","--",sys.executable,"-Bu",Path(__file__).resolve(),"--seat",out],
               cwd=home,env=env,timeout=168,check=True)


if __name__=="__main__":
    assert __debug__ and sys.platform=="linux" and os.geteuid()!=0
    assert os.getenv("GITHUB_ACTIONS")=="true" and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted"
    if sys.argv[1]!="--seat":
        launch(Path(sys.argv[1]).resolve(strict=True),Path(sys.argv[2]).resolve(strict=True))
    else:
        out=Path(sys.argv[2])
        try:
            source=Monitor()
            with ExitStack() as stack:
                result=seat(stack,out,source)
            if os.getenv("CLOCK_CAMERA")=="1":
                print(f"::notice title=F09-08/25 Wayland camera::PipeWire {source.serial}, one grant, {result}")
                sys.exit(0)
            print(f"::notice title=F09-25 Wayland clock::Weston private PipeWire {source.serial}, one grant, "
                  f"{WIDTH}x{HEIGHT} 25fps generated monitor, 12fps output, detached, 800 Hz default, selected 1200 + 1800 Hz. {result}")
        except Exception as exc:
            tail=" / ".join(p.read_text(errors="replace")[-350:] for p in
                [out/"desktop.log",out/"worker.log",out/"provider.log",out/"pulse.log"] if p.exists())
            print(f"::error title=F09-25 Wayland clock::{type(exc).__name__} {exc} {tail}".replace("\n"," / ")[:1500])
            raise

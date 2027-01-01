"""Two selected PulseAudio devices and two deliberately different defaults."""
from array import array
import cmath
import json
from pathlib import Path
import statistics
import subprocess as sp
import sys
import time

from linux_portable_audio import Monitor, SINK, level


VOICE = "flypin_voice"
MIC = "flypin_mic"
OTHER = "flypin_other"
OTHER_VOICE = "flypin_other_voice"
OTHER_MIC = "flypin_other_mic"
ACTIVE = ((600,1800),(1200,3000))
PAUSED = (2400,3600)
DEFAULTS = (4200,4800)
WINDOW = 960  # 20 ms, an exact number of periods for every test carrier


def local_levels(pcm,phase,offset=0):
    """Compare coherent and phase-insensitive levels on exactly the same audio."""
    starts=list(range(0,len(pcm)-WINDOW+1,WINDOW))
    if starts and starts[-1]!=len(pcm)-WINDOW:
        starts.append(len(pcm)-WINDOW)
    result={}
    for hz in ACTIVE[phase]:
        basis=[cmath.exp(1j*cmath.tau*i*hz/48000) for i in range(80)]
        amplitudes=[]
        phases=[]
        low=[]
        for start in starts:
            part=pcm[start:start+WINDOW]
            # Reference even the final overlapping window to segment time.
            z=2*sum(sum(part[i::80])*b for i,b in enumerate(basis))/WINDOW
            amplitudes.append(round(abs(z),2))
            phases.append(round(cmath.phase(z*basis[start%80]),4))
            if amplitudes[-1]<=1000:
                first=offset+start
                if low and low[-1][1]>=first:
                    low[-1][1]=first+WINDOW
                else:
                    low.append([first,first+WINDOW])
        result[hz]=dict(amplitudes=amplitudes,phaseRadians=phases,lowSampleRanges=low,
                        minimum=min(amplitudes),median=statistics.median(amplitudes),
                        mean=round(statistics.mean(amplitudes),2),coherent=level(pcm,hz))
    return dict(windowSamples=WINDOW,startSamples=[offset+i for i in starts],carriers=result)


def verify_join(pcm,phase,segment):
    # PulseInput.Remainder carries unsealed pre-pause samples into the next
    # clip. Both channels must be present, even during that sub-frame tail.
    # Never exempt silence or permit a previous carrier beyond one frame.
    carry={}
    if phase==1:
        for old in ACTIVE[0]:
            if any(level(pcm[n:n+WINDOW],old)>=300 for n in range(4000,len(pcm)-WINDOW+1,WINDOW)):
                return None
    for channel,hz in enumerate(ACTIVE[phase]):
        ranges=segment["carriers"][hz]["lowSampleRanges"]
        if not ranges:
            continue
        origin=segment["startSamples"][0]
        if phase!=1 or len(ranges)!=1 or ranges[0][0]!=origin or ranges[0][1]-origin>4000:
            return None
        duration=ranges[0][1]-origin
        old=ACTIVE[0][channel]
        levels=[level(pcm[n:n+WINDOW],old) for n in range(0,duration,WINDOW)]
        if min(levels)<=1000:
            return None
        carry[hz]=dict(previousHz=old,levels=levels)
    return carry


def tracked_level(samples,hz):
    # Account for the measured PCM clock correction, bounded by PcmClock.Read.
    # Fit a single frequency to the complete interval, never per-block peaks.
    best=(level(samples,hz),0)
    if best[0]>1000:
        return best
    for ppm in (-800,-600,-400,-200,200,400,600,800):
        angle=1j*cmath.tau*hz*(1+ppm/1_000_000)/48000
        value=2*abs(sum(s*cmath.exp(angle*i) for i,s in enumerate(samples)))/len(samples)
        best=max(best,(round(value,2),ppm))
    return best


class MixedMonitor(Monitor):
    def __init__(self, env, running):
        assert Path.cwd().name=="mix" and env["PULSE_SERVER"]=="unix:"+str(Path.cwd()/"runtime/pulse/native")
        super().__init__(env,running)
        for sink,label in [(VOICE,"BVoice"),(OTHER,"COther"),(OTHER_VOICE,"DOtherVoice")]:
            self.command("load-module","module-null-sink","sink_name="+sink,"rate=48000","channels=1",
                         "channel_map=mono","sink_properties=device.description="+label)
        # Remapped sources are selectable microphones. Their backing monitors
        # remain hidden by the product's normal device enumeration.
        for master,mic,label in [(VOICE,MIC,"AMicrophone"),(OTHER_VOICE,OTHER_MIC,"BOtherMic")]:
            self.command("load-module","module-remap-source","master="+master+".monitor","source_name="+mic,
                         "source_properties=device.description="+label)
        self.command("set-default-sink",OTHER)
        self.command("set-default-source",OTHER_MIC)
        sinks=self.list("sinks")
        sources=self.list("sources")
        self.sinks={s["name"]:int(s["index"]) for s in sinks}
        self.sources={s["name"]:int(s["index"]) for s in sources}
        # Both choices are the first explicit item after 'follow default'.
        assert min(sinks,key=lambda s:s["description"])["name"]==SINK,sinks
        microphones=[s for s in sources if not s["name"].endswith(".monitor")]
        assert min(microphones,key=lambda s:s["description"])["name"]==MIC,microphones
        remaps=self.list("source-outputs")
        assert sorted(int(s["source"]) for s in remaps)==sorted(
            self.sources[name+".monitor"] for name in (VOICE,OTHER_VOICE)),remaps
        self.remaps={s["index"] for s in remaps}
        self.report.update(microphone=MIC,defaults=[OTHER,OTHER_MIC],sources=self.sources,
                           sinks=self.sinks,defaultHz=DEFAULTS,pausedHz=PAUSED)
        print("Private mix devices",self.report,flush=True)

    def command(self,*args):
        return sp.check_output(["/usr/bin/pactl",*args],env=self.env,text=True,timeout=5).strip()

    def recording_streams(self):
        return [s for s in self.list("source-outputs") if s["index"] not in self.remaps]

    def play(self,frequency):
        pair=next(pair for pair in (*ACTIVE,PAUSED) if pair[0]==frequency)
        self.tones=dict(zip((SINK,VOICE,OTHER,OTHER_VOICE),pair+DEFAULTS))
        self.players={name:self.start_player(name,hz) for name,hz in self.tones.items()}
        time.sleep(.85)
        self.verify_player()

    def verify_player(self):
        assert self.command("get-default-sink")==OTHER and self.command("get-default-source")==OTHER_MIC
        streams=self.list("sink-inputs")
        assert len(streams)==4 and all(p.poll() is None for p in self.players.values()),streams
        assert {int(s["sink"]):int(s["properties"]["application.process.id"]) for s in streams}=={
            self.sinks[name]:p.pid for name,p in self.players.items()},streams
        return {name:dict(pid=p.pid,hz=self.tones[name]) for name,p in self.players.items()}

    def check_paused(self):
        assert not self.recording_streams(),"Capture streams still open during pause"
        self.report["pause"]=dict(playback=self.verify_player(),recorderStreams=0)
        self.stop()

    def verify_route(self,pid):
        streams=self.recording_streams()
        assert len(streams)==2 and {int(s["source"]) for s in streams}=={self.source,self.sources[MIC]},streams
        assert all(int(s["properties"]["application.process.id"])==pid for s in streams),streams
        assert "libpulse.so.0" in Path(f"/proc/{pid}/maps").read_text()
        self.report["routes"].append(dict(playback=self.verify_player(),recorderPid=pid,
                                          sourceOutputs={s["index"]:s["source"] for s in streams}))
        print("Active mix",self.report["routes"][-1],flush=True)

    def probe(self,label,pcm,phase,offset,start,end):
        samples=pcm[start:end]
        levels={hz:level(samples,hz) for pair in ACTIVE for hz in pair}
        segment=local_levels(pcm,phase,offset)
        probe=local_levels(samples,phase,offset+start)
        self.details[label]=dict(segment=segment,probe=probe,levels=levels)
        for name,data in [("segment",segment),("probe",probe)]:
            print(label,name,{hz:{k:v for k,v in item.items() if k not in ("amplitudes","phaseRadians")}
                              for hz,item in data["carriers"].items()},flush=True)
        carry=verify_join(pcm,phase,segment)
        self.details[label]["carry"]=carry
        if carry is None:
            self.errors.append((label,"low 20ms windows",{hz:c["lowSampleRanges"] for hz,c in segment["carriers"].items()}))
        tracked={hz:tracked_level(samples,hz) for hz in ACTIVE[phase]}
        self.details[label]["tracked"]=tracked
        print("::notice title=Mix continuity::",label,"carry",carry,"fixed",levels,"tracked",tracked,flush=True)
        if min(v[0] for v in tracked.values())<=1000 or max(levels[hz] for hz in ACTIVE[1-phase])>=300:
            self.errors.append((label,"carriers",levels))
        return levels

    def reject_leaks(self,label,pcm):
        # Half-overlapping 50 ms probes, including the final partial stride.
        ends=[*range(2400,len(pcm),1200),len(pcm)]
        peaks={hz:max(level(pcm[end-2400:end],hz) for end in ends) for hz in PAUSED+DEFAULTS}
        if max(peaks.values())>=300:
            self.errors.append((label,"paused or default playback leaked",peaks))
        return peaks

    def save_stats(self):
        # linux_portable_offline.py --seat mix namespace uid archive output commit sha
        assert sys.argv[1:3]==["--seat","mix"]
        report=dict(commit=sys.argv[7],archive=sys.argv[8],pulse=self.report,windows=self.details,errors=self.errors)
        (Path(sys.argv[6])/"mix-windows.json").write_text(json.dumps(report,ensure_ascii=False),encoding="utf8")

    def verify_clips(self,clips,counts,ff):
        self.details={}
        self.errors=[]
        if self.recording_streams() or self.list("sink-inputs"):
            self.errors.append("audio streams still open")
        for i,path in enumerate(clips):
            label=f"clip{i+1}"
            pcm=array("h",ff("-i",path,"-map","0:a:0","-c:a","pcm_s16le","-f","s16le","pipe:1"))
            if len(pcm)!=counts[i]*4000:
                self.errors.append((label,"samples",len(pcm),counts[i]*4000))
            mid=len(pcm)//2
            self.report["clips"].append(dict(samples=len(pcm),frames=counts[i],
                                             levels=self.probe(label,pcm,i,0,mid-12000,mid+12000),
                                             leakMax=self.reject_leaks(label,pcm)))
            self.save_stats()

    def verify_export(self,pcm,cut):
        boundary=cut*4000
        self.report["export"]=dict(boundary=boundary,samples=len(pcm),
                                   before=self.probe("export1",pcm[:boundary],0,0,boundary-12000,boundary-4800),
                                   after=self.probe("export2",pcm[boundary:],1,boundary,4800,12000),
                                   leakMax=self.reject_leaks("export",pcm))
        self.save_stats()
        assert not self.errors,self.errors

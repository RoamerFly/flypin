"""X11 portable test only. A private PulseAudio server with no hardware modules."""
from array import array
from contextlib import contextmanager, ExitStack
import json
import math
import os
from pathlib import Path
import subprocess as sp
import time


SINK = "flypin_test"


def level(pcm, frequency):
    # Test tones have an integer number of periods every 80 samples.
    basis = [complex(math.cos(i*math.tau*frequency/48000),math.sin(i*math.tau*frequency/48000))
             for i in range(80)]
    return round(2*abs(sum(sum(pcm[i::80])*v for i,v in enumerate(basis)))/len(pcm),2)


class Monitor:
    def __init__(self, env, running):
        self.env = env
        self.running = running
        self.playback = ExitStack()
        sink, = self.list("sinks")
        source, = self.list("sources")
        assert sink["name"] == SINK and source["name"] == SINK+".monitor"
        self.sink, self.source = int(sink["index"]), int(source["index"])
        self.report = dict(server="private PulseAudio", sink=SINK, monitor=source["name"],
                           toolPath=["pactl"], routes=[], clips=[])

    def list(self, kind):
        return json.loads(sp.check_output(["/usr/bin/pactl","-f","json","list",kind],env=self.env,timeout=4))

    def recording_streams(self):
        return self.list("source-outputs")

    def start_player(self, sink, frequency):
        data = Path.cwd()/f"{frequency}.pcm"
        cycle = array("h",(round(8400*math.sin(i*math.tau*frequency/48000)) for i in range(80)))
        data.write_bytes(cycle.tobytes()*600*30)
        stream = self.playback.enter_context(data.open("rb"))
        return self.playback.enter_context(self.running(
            ["/usr/bin/pacat","--playback","--raw","--format=s16le","--rate=48000","--channels=1",
             "--device="+sink,"--latency-msec=60","--process-time-msec=15"],stdin=stream,env=self.env))

    def play(self, frequency):
        self.player = self.start_player(SINK,frequency)
        self.frequency = frequency
        time.sleep(.85)
        self.verify_player()

    def verify_player(self):
        assert self.player.poll() is None
        item, = self.list("sink-inputs")
        assert int(item["sink"]) == self.sink and int(item["properties"]["application.process.id"]) == self.player.pid
        return int(item["index"])

    def stop(self):
        self.playback.close()

    def check_paused(self):
        assert not self.list("source-outputs"), "Recorder retained monitor while paused"
        self.report["pause"] = dict(playback=self.verify_player(),frequency=self.frequency,monitorStreams=0)
        self.stop()

    def verify_route(self, pid):
        # Require the live stream to belong to this packaged recorder. The
        # diagnostic tone producer and recorder must be on the same server.
        stream, = self.list("source-outputs")
        assert int(stream["source"]) == self.source and int(stream["properties"]["application.process.id"]) == pid
        assert "libpulse.so.0" in Path(f"/proc/{pid}/maps").read_text()
        self.report["routes"].append(dict(playback=self.verify_player(),frequency=self.frequency,
                                          recorderPid=pid,sourceOutput=stream["index"],source=self.source))

    def verify_clips(self, clips, counts, ff):
        assert not self.list("source-outputs") and not self.list("sink-inputs")
        for i,path in enumerate(clips):
            pcm = array("h",ff("-i",path,"-map","0:a:0","-c:a","pcm_s16le","-f","s16le","pipe:1"))
            assert len(pcm)==counts[i]*4000, (path,len(pcm),counts[i])
            mid = len(pcm)//2
            tone = level(pcm[mid-12000:mid+12000],600+i*600)
            assert tone>1000, (path,tone)
            self.report["clips"].append(dict(samples=len(pcm),level=tone,pauseMax=self.reject_pause(pcm)))

    @staticmethod
    def reject_pause(pcm):
        # A 50 ms window detects short pieces of the paused playback that
        # a whole-track average or a single midpoint probe could miss.
        peak = max(level(pcm[i:i+2400],2400) for i in range(0,len(pcm)-2399,1200))
        assert peak<300, ("paused 2400 Hz leaked",peak)
        return peak

    def verify_export(self, pcm, cut):
        boundary = cut*4000
        # Allow one residual frame at the join. Outside it both sides must
        # have their corresponding carrier, not just an AAC stream header.
        before = level(pcm[boundary-12000:boundary-4800],600)
        after = level(pcm[boundary+4800:boundary+12000],1200)
        assert min(before,after)>1000, (before,after)
        self.report["export"] = dict(boundary=boundary,before=before,after=after,pauseMax=self.reject_pause(pcm))


@contextmanager
def private_monitor(env, running, mix=False):
    root = Path.cwd()
    assert env["XDG_SESSION_TYPE"]=="x11" and not env["PATH"] and not os.geteuid()==0
    assert Path(env["XDG_RUNTIME_DIR"])==root/"runtime" and not env.get("PULSE_SERVER")
    runtime = root/"runtime/pulse"
    runtime.mkdir(mode=0o700)
    tools = root/"audio-tools"
    tools.mkdir()
    (tools/"pactl").symlink_to("/usr/bin/pactl")
    server = dict(env,PULSE_RUNTIME_PATH=str(runtime))
    client = dict(server,PULSE_SERVER="unix:"+str(runtime/"native"),PATH=str(tools),FLYPIN_RECORD_OUTPUT_ID=SINK)
    # -n prevents default.pa, device discovery and any connection to a real
    # output. The socket is in a fresh 0700 directory in the offline seat.
    label = " sink_properties=device.description=ASpeaker" if mix else ""
    with running(["/usr/bin/pulseaudio","-n","--daemonize=no","--use-pid-file=no","--exit-idle-time=-1",
                  "--log-target=stderr","--load=module-null-sink sink_name="+SINK+" rate=48000 channels=1 channel_map=mono"+label,
                  "--load=module-native-protocol-unix"],env=server) as daemon:
        for _ in range(70):
            assert daemon.poll() is None,daemon.returncode
            if (runtime/"native").is_socket() and sp.run(["/usr/bin/pactl","info"],env=client,
                    stdout=sp.DEVNULL,timeout=3).returncode==0:
                break
            time.sleep(.1)
        else:
            raise TimeoutError("Private PulseAudio socket")
        if mix:
            from linux_portable_mix import MixedMonitor
            monitor = MixedMonitor(client,running)
        else:
            monitor = Monitor(client,running)
        try:
            yield monitor
        finally:
            monitor.stop()

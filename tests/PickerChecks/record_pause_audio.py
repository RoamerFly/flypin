"""F09-10. Two pauses, live virtual output clock and MP4 seam checks."""
from contextlib import ExitStack
from pathlib import Path
import array
import cmath
import math
import os
import subprocess as sp
import sys
import time

base = Path(os.environ['GITHUB_WORKSPACE']).resolve(strict=True)
output = Path(sys.argv[-1]).resolve()
mode = {'capture-pauses':1,'capture-pauses-mic':2,'capture-pauses-both':3,'capture-pauses-silent':0,
        'capture-pauses-monitor':1,'capture-pauses-switch':3,'capture-missing-pactl':4,'capture-missing-pacat':5}[output.name]
session = output.parent / ('pa'+str(mode)+('-'+output.name.split('-')[-1] if output.name.endswith(('-monitor','-switch')) else ''))
paired = output.name != 'capture-pauses'
switch = output.name == 'capture-pauses-switch'
assert os.getenv('RUNNER_ENVIRONMENT') == 'github-hosted' and os.getenv('GITHUB_ACTIONS') == 'true'
assert os.getenv('FLYPIN_CHECK_INCREMENT') == output.name
assert output.parent.name in ('x11','wayland') and output.parent.parent == base/'artifacts/parity'
assert not output.exists() and not session.exists() and sys.platform == 'linux'
session.mkdir(mode=0o700)
binary = base/'artifacts/checks/bin/FlyPin.Save/release'
assert sys.argv[1:3] == ['dotnet',str(binary/'FlyPin.Save.dll')]
socket = session/'native'
env = dict(os.environ,PULSE_SERVER='unix:'+str(socket),PULSE_RUNTIME_PATH=str(session),
           PULSE_STATE_PATH=str(session),PULSE_COOKIE=str(session/'cookie'))
for key in ('PULSE_SOURCE','PULSE_SINK'):
    env.pop(key,None)


def run():
    # No startup scripts, device discovery, physical inputs or hardware output.
    with ExitStack() as stack:
        def start(*args):
            p = stack.enter_context(sp.Popen(args,env=env,stdin=sp.DEVNULL))
            stack.callback(p.terminate)
            return p
        daemon = start('pulseaudio','-n','--daemonize=no','--exit-idle-time=-1','--use-pid-file=no',
                       '-L','module-null-sink sink_name=flypin_test rate=48000',
                       '-L','module-native-protocol-unix socket='+str(socket))
        for _ in range(50):
            if socket.exists() and sp.run(['pactl','info'],env=env,stdout=sp.DEVNULL).returncode == 0:
                break
            time.sleep(.1)
        else:
            raise RuntimeError('Private audio socket did not start')
        assert sp.check_output(['pactl','get-default-sink'],env=env).strip() == b'flypin_test'
        if paired:
            for params in (('load-module','module-null-sink','sink_name=flypin_mic','rate=48000'),
                           ('load-module','module-remap-source','master=flypin_mic.monitor','source_name=flypin_capture'),
                           ('set-default-source','flypin_capture'),('set-default-sink','flypin_test')):
                sp.run(['pactl',*params],env=env,check=True)
            assert sp.check_output(['pactl','get-default-source'],env=env).strip() == b'flypin_capture'
            if mode in (4,5):
                result = sp.run(sys.argv[1:],env=env,timeout=38)
                if result.returncode or daemon.poll() is not None:
                    sys.exit(result.returncode or 1)
                return
            mic = session/'mic.raw'
            mic.write_bytes(array.array('h',(round(8400*math.sin(math.tau*1200*n/48000)) for n in range(40))).tobytes()*1200*46)
            voice=start('pacat','--playback','--raw','--format=s16le','--channels=1','--rate=48000',
                        '--latency-msec=70','--device=flypin_mic',str(mic))
        pcm = array.array('h',(round(8400*math.sin(math.tau*800*n/48000)) for n in range(60))).tobytes()
        tone = session/'pulse.raw'
        tone.write_bytes(pcm*800*46)
        player = start('pacat','--playback','--raw','--format=s16le','--channels=1','--rate=48000',
                       '--latency-msec=70','--device=flypin_test',str(tone))
        time.sleep(.6)
        assert player.poll() is None and daemon.poll() is None
        result = sp.run(sys.argv[1:],env=env,timeout=40)
        if result.returncode:
            sys.exit(result.returncode)
        assert player.poll() is None and daemon.poll() is None
        if paired:
            assert voice.poll() is None
    tone.unlink()
    if paired:
        mic.unlink()
    if os.getenv('FLYPIN_BOARD_MIC')=='1':
        assert mode==2 and output.name=='capture-pauses-mic'
        movie,=output.rglob('*.mp4')
        rgb=sp.check_output([binary/'env/bin/ffmpeg','-v','error','-nostdin','-i',movie,
                             '-pix_fmt','rgb24','-f','rawvideo','-'],timeout=10)
        size=320*180*3
        assert len(rgb)%size==0
        visible=[]
        for index in range(len(rgb)//size):
            frame=rgb[index*size:(index+1)*size]
            gold=[(i//3%320,i//960) for i in range(0,size,3)
                  if frame[i]>145 and frame[i+1]>115 and frame[i+1]-frame[i+2]>65]
            if not gold:
                continue
            xs,ys=zip(*gold)
            bounds=min(xs),max(xs),min(ys),max(ys)
            assert len(gold)>150 and max(abs(a-b) for a,b in zip(bounds,(118,150,64,96)))<=2,(index,len(gold),bounds)
            assert all(11<=math.hypot(x-134,y-80)<=19 for x,y in gold),index
            visible.append(index)
        assert len(visible)==6 and visible==list(range(visible[0],visible[0]+6)),visible
        assert visible[0]>0 and visible[-1]+1<len(rgb)//size
        result=f"F09-14 gold ring (134,80) radius 15 frames {visible}, total {len(rgb)//size}"
        (output/'ring.txt').write_text(result)
        print("::notice::"+result)
        return
    segments = list(map(int,(output/'segments.txt').read_text().split()))
    assert len(segments)==3 and min(segments)>=6
    movie, = output.rglob('*.mp4')
    if mode==0:
        print(f'::notice title={output.parent.name} audio cuts::F09-06 silent, no audio stream in {segments}')
        return
    data=sp.check_output([binary/'env/bin/ffmpeg','-v','error','-nostdin','-protocol_whitelist','file',
                          '-i',movie,'-vn','-ac','1','-ar','48000','-f','s16le','pipe:1'],timeout=5)
    samples = array.array('h',data)
    assert abs(len(samples)-4000*sum(segments)) < 2400, (segments,len(samples))
    gaps = []
    for cut in (segments[0],sum(segments[:2])):
        gap=maximum=0
        for start in range(4000*cut-4800,4000*cut+4800,240):
            peak=max(map(abs,samples[start:start+240]))
            gap=gap+5 if peak<400 else 0
            maximum=max(maximum,gap)
        gaps.append(maximum)
    levels=[]
    quiet_mic=[]
    for bit,hz in ((1,800),(2,1200)):
        wave=[cmath.exp(-1j*math.tau*hz*i/48000) for i in range(3600)]
        peaks=[]
        for i in range(1,sum(segments)-1):
            at=4000*i+200
            peaks.append(int(abs(sum(x*y for x,y in zip(wave,samples[at:at+3600])))/1800))
        if switch and bit==2:
            start=segments[0]-1
            end=start+segments[1]
            quiet_mic=peaks[start:end]
            peaks=peaks[:start]+peaks[end:]
        levels.append((min(peaks),max(peaks)))
    result=f'F09-10 mode {mode} {segments} frames, 48 kHz {len(samples)} samples, 800/1200 Hz {levels}, quiet ms {gaps}'
    result += " / " + (output/'pulse.txt').read_text().strip().replace("\n", " / ")
    if switch:
        result+=f", muted all {len(quiet_mic)} frames peak {max(quiet_mic)}"
        if max(quiet_mic)>=300:
            raise RuntimeError(result)
    if max(gaps)>10 or any((low<1000 if mode&bit else high>=300) for bit,(low,high) in zip((1,2),levels)):
        raise RuntimeError(result)
    print('::notice title='+output.parent.name+' audio cuts::'+result)
    (output/'sound.txt').write_text(result)


try:
    run()
except Exception as exc:
    print(f'::error title={output.parent.name} audio cuts::{type(exc).__name__} {str(exc)[:420]}')
    raise

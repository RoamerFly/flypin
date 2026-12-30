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
session = output.parent / 'pa'
assert os.getenv('RUNNER_ENVIRONMENT') == 'github-hosted' and os.getenv('GITHUB_ACTIONS') == 'true'
assert os.getenv('FLYPIN_CHECK_INCREMENT') == output.name == 'capture-pauses'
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
    tone.unlink()
    segments = list(map(int,(output/'segments.txt').read_text().split()))
    assert len(segments)==3 and min(segments)>=6
    movie, = output.rglob('*.mp4')
    data=sp.check_output([binary/'env/bin/ffmpeg','-v','error','-nostdin','-protocol_whitelist','file',
                          '-i',movie,'-vn','-ac','1','-ar','48000','-f','s16le','pipe:1'],timeout=5)
    samples = array.array('h',data)
    assert abs(len(samples)-4000*sum(segments)) < 2400, (segments,len(samples))
    gaps = []
    peaks = []
    for cut in (segments[0],sum(segments[:2])):
        gap=maximum=0
        for start in range(4000*cut-4800,4000*cut+4800,240):
            peak=max(map(abs,samples[start:start+240]))
            gap=gap+5 if peak<400 else 0
            maximum=max(maximum,gap)
        gaps.append(maximum)
    wave=[cmath.exp(-1j*math.tau*800*i/48000) for i in range(3600)]
    for i in range(1,sum(segments)-1):
        at=4000*i+200
        peaks.append(int(abs(sum(x*y for x,y in zip(wave,samples[at:at+3600])))/1800))
    result=f'F09-10 {segments} frames, mono 48 kHz {len(samples)} samples, 800 Hz min {min(peaks)}, quiet ms {gaps}'
    result += " / " + (output/'pulse.txt').read_text().strip().replace("\n", " / ")
    if max(gaps)>10 or min(peaks)<1000:
        raise RuntimeError(result)
    print('::notice title='+output.parent.name+' audio cuts::'+result)
    (output/'sound.txt').write_text(result)


try:
    run()
except Exception as exc:
    print(f'::error title={output.parent.name} audio cuts::{type(exc).__name__} {str(exc)[:420]}')
    raise

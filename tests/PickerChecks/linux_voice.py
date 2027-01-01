"""Measure the private monitor, including silence after Stop and Close."""
from pathlib import Path
from array import array
import os, sys, subprocess as sp, time, traceback, wave

out = Path(sys.argv[1])
assert __debug__ and os.environ['RUNNER_ENVIRONMENT'] == 'github-hosted'
assert os.environ['PULSE_SERVER'] == 'unix:' + os.environ['XDG_RUNTIME_DIR'] + '/voice'
app = Path('artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll').resolve(strict=True)
rate = 22050


def run(case):
    root = out / case
    pcm = out / (case + '.raw')
    env = dict(os.environ, FLYPIN_CHECK_INCREMENT='voice-linux', FLYPIN_SPEECH_CASE=case)
    interrupted = case in ['stop', 'close']
    found = {}
    with pcm.open('xb') as raw, (out / (case + '.log')).open('x') as log:
        meter = sp.Popen(['parec', '-d', 'voice.monitor', '--raw', '--format=s16le',
                          '--rate=22050', '--channels=1', '--latency-msec=20'], stdout=raw)
        child = None
        try:
            start = time.monotonic()
            while pcm.stat().st_size < 4410:
                assert meter.poll() is None and time.monotonic()-start < 6, 'monitor startup'
                time.sleep(.02)
            child = sp.Popen(['dotnet', app, root], env=env, stdout=log, stderr=sp.STDOUT)
            trigger = None
            while child.poll() is None:
                assert time.monotonic()-start < 30, case
                for f in Path('/proc/%d/task' % child.pid).glob('*/children'):
                    try:
                        for pid in f.read_text().split():
                            path = Path('/proc') / pid
                            if pid not in found and (path / 'exe').resolve().name in ['espeak', 'espeak-ng']:
                                found[pid] = (path / 'cmdline').read_bytes().split(b'\0')
                    except (FileNotFoundError, ProcessLookupError, PermissionError):
                        pass
                if interrupted and not trigger and root.exists():
                    samples = array('h', pcm.read_bytes())
                    if sum(abs(v)>300 for v in samples) > 3200:
                        trigger = time.monotonic()
                        (root / 'audible').touch()
                time.sleep(.035)
            elapsed = time.monotonic() - trigger if trigger else 0
            time.sleep(.8)
            assert child.returncode == 0 and (root / 'checks.txt').read_text().strip().endswith('PASS'), case
            assert all(not (Path('/proc') / pid).exists() for pid in found), 'speaker survived'
        finally:
            if child and child.poll() is None:
                child.kill()
                child.wait()
            meter.terminate()
            meter.wait(timeout=3)

    data = array('h', pcm.read_bytes())
    active = [i for i,v in enumerate(data) if abs(v)>300]
    print(f'::notice::{case}: samples={len(data)} active={len(active)} stop={elapsed:.3f}s engines={found}')
    assert not any(abs(v)>300 for v in data[-rate//3:]), case+' output still active'
    if case == 'missing':
        assert not active
        return
    assert len(found) == 1
    args = list(found.values())[0]
    assert args[args.index(b'-v')+1] == (b'zh' if case=='chinese' else b'en')
    assert len(active)>3000 and (interrupted or active[-1]-active[0]>rate)
    if interrupted:
        assert trigger and elapsed<2
    with wave.open(str(out/(case+'.wav')), 'wb') as w:
        w.setparams((1,2,rate,0,'NONE',''))
        w.writeframes(data[max(0,active[0]-2205):active[-1]+2205].tobytes())


failures = []
for case in os.environ.get('VOICE_CASES','english,chinese,stop,close,missing').split(','):
    try:
        run(case)
    except Exception as exc:
        failures.append(case)
        log = out / (case+'.log')
        print('::error::' + case + ' ' + ' '.join((traceback.format_exc()[-310:] +
              (log.read_text(errors='replace')[:450] if log.exists() else '')).split()))
assert not failures, failures

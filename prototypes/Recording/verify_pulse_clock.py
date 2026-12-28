"""Drive the live monitor filter with an independent, timestamped PCM clock."""
from pathlib import Path
import re
import subprocess as sp
import threading

rate = 48000
seconds = 2703
source = Path(__file__).with_name("Program.cs").read_text(encoding="utf8")
# Exercise the exact filter passed to FFmpeg by both live monitor paths.
definition = source.split("const string align =", 1)[1].split(";", 1)[0]
live = "".join(re.findall(r'"([^"]+)"', definition))
reader = Path(__file__).with_name("PulseInput.cs").read_text(encoding="utf8")
assert live and "new PulseInput(output, route, align)" in source and '"-af", filter!' in reader
if not __debug__:
    raise SystemExit("Enable Python assertions")


def measure(ppm, align, jump=False, wall_ppm=0, late=False):
    # Emit 40 ms packets, matching the 3840-byte mono Pulse fragment.
    # Hardware markers arrive on real minute boundaries, not sample minutes.
    factor = (1000000+ppm)/1000000
    # Stretch packet timestamps independently of the source sample clock.
    pts = f"N/SR/TB/{factor}*{1+wall_ppm/1000000}"
    if jump:
        # Simulate 300 ms callback delays inside a tone and a two-second
        # wall-clock change in both directions, without removing any PCM.
        pts += "+0.3/TB*between(T,1.04,1.4)+2/TB*between(T,600,1800)"
    if late:
        # A clock correction can start after 20 minutes of accurate timestamps.
        # Ramp 1% for 90 seconds, then retain the new wall-time offset.
        pts += "+0.01/TB*clip(T-1200,0,90)"
    graph = f"asetnsamples=n=1920:p=0,asetpts='{pts}',{align}"
    command = ["ffmpeg","-v","error","-f","u8","-ar",str(rate),"-ac","1","-i","pipe:0"]
    if jump:
        # A second ideal track has the same 100 ms marks. Only their overlap
        # reaches the high threshold after the live mixer's normalization.
        reference = "aevalsrc='0.25+0.375*between(n,48000,52799)':s=48000:d=60,aloop=loop=-1:size=2880000"
        command += ["-f","lavfi","-i",reference,"-filter_complex",
                    f"[0:a]{graph},aformat=channel_layouts=mono[sys];"
                    "[sys][1:a]amix=inputs=2:duration=first:normalize=1"]
    else:
        command += ["-af",graph]
    command += ["-f","u8","pipe:1"]
    with sp.Popen(command,stdin=sp.PIPE,stdout=sp.PIPE) as process:
        def feed():
            with process.stdin as pipe:
                sent = 0
                for second in range(1,seconds,60):
                    marker = round(second*rate*factor)
                    pipe.write(bytes([160])*(marker-sent))
                    pipe.write(bytes([208])*4800)
                    sent = marker+4800
                pipe.write(bytes([160])*(round(seconds*rate*factor)-sent))

        producer = threading.Thread(target=feed)
        producer.start()
        mask = bytes(int(v > 195) for v in range(256))
        low = bytes(int(v < 150) for v in range(256))
        count = gaps = 0
        edges, ends = [], []
        previous = b"\0"
        while data := process.stdout.read(1<<20):
            bits = previous+data.translate(mask)
            gaps += data.translate(low).count(1)
            edges.extend(count+m.start() for m in re.finditer(b"\0\1",bits))
            ends.extend(count+m.start() for m in re.finditer(b"\1\0",bits))
            previous = bits[-1:]
            count += len(data)
        producer.join()
        assert process.wait(timeout=10)==0
    assert len(edges)==len(ends)==46, (len(edges),len(ends))
    shortest = min(end-start for start,end in zip(edges,ends))/48
    assert shortest > 85, shortest
    errors = [(edge-(i*60+1)*rate)/48 for i,edge in enumerate(edges)]
    drift = errors[-1]-errors[0]
    worst = max(map(abs,errors))
    print(f"ppm={ppm} wall_ppm={wall_ppm} late={late} jump={jump} samples={count} edges={len(edges)} min_ms={shortest:.2f} gaps={gaps} "
          f"first_ms={errors[0]:.2f} last_ms={errors[-1]:.2f} drift_ms={drift:.2f} worst_ms={worst:.2f}",flush=True)
    return worst, gaps, abs(count-rate*seconds)/48


for skew in (200, -200, 0):
    worst, gaps, duration = measure(skew, live, late=True)
    assert worst < 15 and not gaps and duration < 15, (skew, worst, gaps, duration)
# Add both the discontinuities and a separate mixing reference.
worst, gaps, duration = measure(-200, live, jump=True, late=True)
assert worst < 15 and not gaps and duration < 15, (worst, gaps, duration)

for slope in (70000, -70000):
    worst, gaps, duration = measure(0, live, wall_ppm=slope)
    assert worst < 15 and not gaps and duration < 15, (slope, worst, gaps, duration)

for ppm in (200,-200):
    before = measure(ppm, "aresample=48000,asetpts=N/SR/TB")
    assert before[0] > 500
    for jump in (False, True):
        worst, gaps, duration = measure(ppm, live, jump)
        assert worst < 15 and not gaps and duration < 15
worst, gaps, duration = measure(0, live, True)
assert worst < 15 and not gaps and duration < 15
print("PASS independent Pulse clock and discontinuous timestamps")

"""Decode the finished file. Two light pulses must survive capture and encoding."""
import argparse
from array import array
import math
import subprocess


def decode(exe, path, *options):
    return subprocess.check_output([exe, "-nostdin", "-v", "error", "-xerror", "-i", path,
                                    *options, "pipe:1"], timeout=30)


def transitions(samples, frequency):
    events = []
    previous = False
    for index, current in enumerate(samples):
        if previous != current:
            events.append(index / frequency)
            previous = current
    assert len(events) == 4, events
    for start, end in zip(events[::2], events[1::2]):
        assert .30 <= end - start <= .75, events
    assert .9 <= events[2] - events[0] <= 1.55, events
    return events


def verify(exe, path, audio, tail=False):
    frames = decode(exe, path, "-an", "-vf", "fps=20,scale=1:1,format=gray", "-f", "rawvideo")
    if tail:
        # Decode the original last sample as well as checking timeline length.
        # A frame-rate filter can repeat the preceding frame at end-of-file.
        raw = decode(exe, path, "-an", "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray", "-f", "rawvideo")
        print("P05 original samples", len(raw), "last luma", raw[-1], flush=True)
    times = transitions([pixel > 128 for pixel in frames], 20)
    print("P05 decoded video seconds", len(frames)/20, "edges", times, flush=True)
    assert 2.6 <= len(frames)/20 <= 5.0
    if tail:
        assert 60 <= raw[-1] < 122, "tail marker lost"
        assert 2.90 <= len(frames)/20 <= 3.60, "unexpected duration"
        assert len(frames)/20 - times[-1] >= .55, "short final interval"
        print("P05 PASS decoded final marker")
    if audio:
        pcm = array("h", decode(exe, path, "-vn", "-ac", "1", "-ar", "16000", "-f", "s16le"))
        rms = [math.sqrt(sum(x*x for x in pcm[i:i+160])/160) for i in range(0, len(pcm)-159, 160)]
        edges = transitions([volume > 400 for volume in rms], 100)
        print("P05 decoded audio seconds", len(pcm)/16000, "edges", edges, flush=True)
        assert abs(len(pcm)/16000 - len(frames)/20) <= .2
        drift = max(abs(a-b) for a, b in zip(times, edges))
        assert drift <= .15, drift
        print("P05 max audio/video edge difference ms", round(drift*1000))
    print("P05 PASS decoded marker sequence", "with audio" if audio else "video only")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("path")
    parser.add_argument("--tail", action="store_true")
    parser.add_argument("--audio", action="store_true")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    args = parser.parse_args()
    verify(args.ffmpeg, args.path, args.audio, args.tail)

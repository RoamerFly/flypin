"""Read archived Mac SCK stalls without replaying any UI or recording.

python -B tests/PickerChecks/mac_recovery_boundaries.py --output artifacts/verification/restore101/x568-audio-boundaries.json
Omit --output to print JSON. The archives are opened read-only and never replaced.
"""
import argparse
from array import array
from fractions import Fraction
from pathlib import Path
import hashlib
import json
import math
import operator
import re
import subprocess
import sys


RATE, FRAME, WINDOW = 48000, 4000, 960
BASIS = [[fn(math.tau*800*i/RATE) for i in range(WINDOW)] for fn in (math.cos, math.sin)]


def require(ok, message):
    if not ok:
        raise ValueError(message)


def run(*args):
    return subprocess.check_output(args, timeout=60)


def sha(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def quiet(pcm, length):
    # Half-open intervals. An isolated sine zero crossing is not a dropout.
    low, start = [], None
    for i in range(length+1):
        if i < length and abs(pcm[i]) < 400:
            if start is None:
                start = i
        elif start is not None:
            if i-start >= 300:
                low.append([start, i])
            start = None
    return low


def tone(pcm, start):
    block = pcm[start:start+WINDOW]
    require(len(block) == WINDOW, "Incomplete 20 ms block")
    vector = [sum(map(operator.mul, block, axis)) for axis in BASIS]
    return dict(start=start, seconds=start/RATE, zeros=block.count(0),
                amplitude800Hz=round(math.hypot(*vector)*2/WINDOW))


def media(path, tools):
    encoder, probe = tools
    raw = run(encoder, "-nostdin", "-v", "quiet", "-protocol_whitelist", "file", "-i", path,
              "-map", "0:a:0", "-f", "s16le", "pipe:1")
    pcm = array("h", raw)
    if sys.byteorder == "big":
        pcm.byteswap()
    data = json.loads(run(probe, "-v", "quiet", "-protocol_whitelist", "file", "-show_entries",
                          "stream=index,codec_type,codec_name,sample_rate,channels,start_pts,duration_ts,time_base,nb_frames:"
                          "packet=stream_index,pts,duration,size", "-of", "json", path))
    audio, = (s for s in data["streams"] if s["codec_type"] == "audio")
    video, = (s for s in data["streams"] if s["codec_type"] == "video")
    require(audio["sample_rate"] == str(RATE) and audio["channels"] == 1 and pcm, str(path))
    packets = data["packets"]
    track = [p for p in packets if p["stream_index"] == audio["index"]]
    length = len(pcm)
    info = dict(file=path.name, sha256=sha(path), audio=audio["codec_name"], decodedSamples=len(pcm),
                audioPackets=len(track), lastAudioPacketBytes=int(track[-1]["size"]),
                lastMuxPacket="audio" if packets[-1]["stream_index"] == audio["index"] else "video")
    if path.suffix == ".mp4":
        length = int(audio["duration_ts"])
        require(audio["codec_name"] == "aac" and Fraction(audio["time_base"]) == Fraction(1,RATE)
                and audio["start_pts"] == video["start_pts"] == 0
                and Fraction(video["time_base"])*video["duration_ts"]*RATE == length
                and int(video["nb_frames"])*FRAME == length
                and track[-1]["pts"]+track[-1]["duration"] == length and 0 <= len(pcm)-length < 1024,
                "Inconsistent MP4 duration")
        info.update(lastAudioPacketSamples=track[-1]["duration"], decodedOutsideDuration=len(pcm)-length,
                    videoFrames=int(video["nb_frames"]))
    else:
        require(audio["codec_name"] == "pcm_s16le" and sum(int(p["size"]) for p in track) == len(raw),
                "PCM packet sizes differ from decoded bytes")
    info.update(validSamples=length, quietRanges=quiet(pcm, length))
    return pcm, info


def input_trace(path):
    text = path.read_text(encoding="utf-8")
    return dict(file=path.name, sha256=sha(path),
                quiet20msPts=[float(v) for v in re.findall(r"ScreenCaptureKit input quiet for 20ms at ([\d.]+)",text)],
                initialTrim=[int(v) for v in re.findall(r"SCK clock timed=.*? trim=(-?\d+)",text)],
                pauseTransferTimeout="Mac pause transfer: TimeoutException" in text,
                watchdogFrames=[int(v) for v in re.findall(r"Encoder stalled at frame (\d+)",text)])


def examine(base, tools, run_id, rid, route):
    root = base/f"x{run_id}-logs"/f"classic-mac-stall-{rid}"/f"mac-stall-{route}"
    take = root/"take"
    pending, = take.glob("pending-*.part.mkv")
    raw, raw_info = media(pending, tools)
    record = dict(source=root.relative_to(base).as_posix(), stall=input_trace(root/"stall.log"), pending=raw_info)
    if run_id == 563 and route == "pause":
        require(record["stall"]["pauseTransferTimeout"] and not (root/"result.json").exists()
                and not (take/"output.mp4").exists(), "Unexpected X563 pause evidence")
        record["failure"] = "Pause transfer timed out. No completed recovery or export in the archive."
        return record
    reference = json.loads((root/"result.json").read_bytes())
    require(raw_info["sha256"] == reference["original"][0], "Pending clip hash changed")
    first, total = reference["first"], reference["total"]
    a, b = sorted(take.glob("clip-*.mkv"))
    repaired, repaired_info = media(a, tools)
    resumed, resumed_info = media(b, tools)
    output, output_info = media(take/"output.mp4", tools)
    cut = first*FRAME
    require(len(repaired) == cut and len(resumed) == (total-first)*FRAME and
            output_info["validSamples"] == total*FRAME, "Duration differs from original frame counts")
    pad = cut-len(raw)
    require(0 <= pad < FRAME and repaired[:len(raw)] == raw and not any(repaired[len(raw):]),
            "Repair changed the PCM prefix or inserted unexpected samples")
    record.update(repaired=repaired_info, resumed=resumed_info, output=output_info,
                  resumedInput=input_trace(root/"resume.log"), pendingHashMatches=True, pcmPrefixIdentical=True,
                  cutSample=cut, zeroPadSamples=pad, zeroPadMs=round(pad*1000/RATE,3),
                  resumedQuietMappedToOutput=[[cut+i,cut+j] for i,j in resumed_info["quietRanges"]],
                  historicalLow20ms=[r["low20ms"] for r in reference["audio"]])
    if run_id == 563:
        worst = min((tone(raw,i) for i in range(8*WINDOW,len(raw)-9*WINDOW+1,WINDOW)),
                    key=lambda window: window["amplitude800Hz"])
        spans = {name:tone(track,worst["start"]) for name,track in
                 (("pending",raw),("repaired",repaired),("output",output))}
        require(spans["pending"] == spans["repaired"] and worst["amplitude800Hz"] <= 1200
                and spans["output"]["amplitude800Hz"] <= 1200, "X563 failure was not reproduced")
        record.update(failure="Interior low 800 Hz window already present in pending PCM", failedWindow=spans)
    return record


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", type=Path, default=Path(__file__).resolve().parents[2]/"artifacts/verification/restore101")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--ffprobe", default="ffprobe")
    args = parser.parse_args()
    tools = args.ffmpeg,args.ffprobe
    report = dict(schema=1, rate=RATE, samplesPerFrame=FRAME,
                  tools=[run(t,"-version").decode(errors="replace").splitlines()[0] for t in tools],
                  interpretation=[
                      "quietRanges are half-open decoded sample intervals with absolute amplitude below 400 for at least 300 samples. No edge cropping.",
                      "AAC decoder padding beyond the packet timeline is excluded. Its size can vary between decoders.",
                      "Historical low20ms counts used 800 Hz windows and excluded 160 ms per edge.",
                      "Input quiet timestamps refer to SCK callbacks before alignment, not exact output sample offsets.",
                      "The report checks recovery alignment and preserves failures. It does not certify uninterrupted sound."],
                  recovery=[examine(args.base,tools,566,"osx-x64",route) for route in ("idle","pause")] +
                           [examine(args.base,tools,568,"osx-arm64","pause")],
                  historicalFailures=[examine(args.base,tools,563,"osx-x64",route) for route in ("idle","pause")])
    text = json.dumps(report, indent=2, ensure_ascii=False)+"\n"
    if args.output is None:
        print(text,end="")
    elif args.output.exists():
        require(args.output.read_text(encoding="utf-8")==text, "Existing report differs. Choose a new output path.")
        print("Identical report:", args.output)
    else:
        with args.output.open("x",encoding="utf-8",newline="\n") as stream:
            stream.write(text)
        print("Wrote", args.output)


if __name__ == "__main__":
    main()

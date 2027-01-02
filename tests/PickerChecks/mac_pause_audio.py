"""Two ScreenCaptureKit pauses, independent 800 Hz player and 1200 Hz mic fixture."""
from array import array
from pathlib import Path
import cmath
import hashlib
import math
import os
import platform
from statistics import median
import subprocess as sp
import sys
import tempfile
import wave


rid = os.environ.get("RID")
if (sys.platform != "darwin" or os.geteuid() == 0 or
        os.getenv("GITHUB_ACTIONS") != "true" or os.getenv("RUNNER_ENVIRONMENT") != "github-hosted" or
        rid != {"arm64": "osx-arm64", "x86_64": "osx-x64"}.get(platform.machine()) or
        sp.run(["sysctl", "-in", "sysctl.proc_translated"], stdout=sp.PIPE).stdout.strip() == b"1"):
    raise SystemExit("Expected a native GitHub-hosted Mac")
root = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
app = root / "artifacts/checks/bin/FlyPin.Save/release"
tools = app / "env/recorder"
capture = tools / "FlyPin.Capture"
microphone = tools / "FlyPin.Microphone"
stamp = tools / "mac-pause-fixtures.txt"
origin = tools / "mac-record-origin"
modes = {"capture-pauses": 1, "capture-pauses-mic": 2, "capture-pauses-both": 3, "capture-pauses-silent": 0,
         "capture-pauses-switch": 3}
if tools.resolve(strict=True) != tools or not (tools / "FlyPin.Recording").is_file():
    raise SystemExit("Expected a private native recording build")


def signatures():
    inputs = [capture, microphone] + ([origin] if origin.exists() else [])
    return "".join(hashlib.sha256(p.read_bytes()).hexdigest()+"\n" for p in inputs)


def stage():
    if any(p.exists() or p.is_symlink() for p in (capture, microphone, stamp, origin)):
        raise RuntimeError("Capture input already staged")
    sources = root / "prototypes/Recording"
    source = (sources / "mac_capture.m").read_text(encoding="utf-8")
    # Require permission already present on this exact child. Never open a
    # TCC dialog or continue when the native preflight has failed.
    gate = "!CGPreflightScreenCaptureAccess() && !CGRequestScreenCaptureAccess()"
    if source.count(gate) != 1 or source.count("CGRequestScreenCaptureAccess") != 1:
        raise RuntimeError("Unexpected native capture permission check")
    compiler = ["xcrun", "clang", "-fobjc-arc", "-mmacosx-version-min=13.0"]
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as folder:
        source_ci = Path(folder) / "mac_capture.m"
        source = source.replace(gate, "!CGPreflightScreenCaptureAccess()")
        probe = []
        if os.getenv("FLYPIN_MAC_CLOCK_MIX")=="1":
            # With a microphone the recorder consumes stderr for device events.
            # Collect SCK diagnostics from this isolated child independently.
            trace = root / "artifacts/checks/mix-sck.log"
            mark = "if (!CGPreflightScreenCaptureAccess())"
            if trace.exists() or trace.is_symlink() or source.count(mark)!=1:
                raise RuntimeError("Unexpected SCK clock trace location or permission check")
            source = source.replace(mark,'if (!freopen(CLOCK_LOG, "a", stderr)) return 7;\n        '+mark)
            probe = [f'-DCLOCK_LOG="{trace}"']
            if os.getenv("FLYPIN_MAC_CLOCK_STALL")=="1":
                # Identical temporary instrumentation on old and new helpers.
                # Delay the stdout write of picture 151 in the first take only.
                # No manipulation of clocks, audio bytes or screen callbacks.
                begin="static void sendBytes(const uint8_t *bytes, size_t remaining) {"
                end="        bytes+=n;\n    }"
                if source.count(begin)!=1 or source.count(end)!=1:
                    raise RuntimeError("Unexpected native pipe writer")
                source=source.replace(begin,"#include <time.h>\nstatic int firstTake;\n"+begin+r"""
    static int completed;
    int pcm = remaining == 16000;
    int inject = firstTake && !pcm && completed == 150;
    uint64_t before = clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
    if (inject) usleep(550000);
""")
                source=source.replace(end,end+r"""
    uint64_t delay = (clock_gettime_nsec_np(CLOCK_UPTIME_RAW)-before)/1000;
    if (inject || delay>=20000)
        fprintf(stderr,"SCK write completed=%d inject=%d waitUs=%llu\n",
                completed,inject,(unsigned long long)delay);
    if (pcm) completed++;
""")
                source=source.replace("if (!freopen(CLOCK_LOG", "firstTake = access(CLOCK_LOG,F_OK)!=0;\n        if (!freopen(CLOCK_LOG")
                # Preserve SCK input before alignment and mixing. Keep all
                # disk writes outside the measured interval.
                receive="    if (backing) CFRelease(backing);"
                stop="dispatch_async(frames.writer, ^{ exit(0); });"
                if source.count(receive)!=1 or source.count(stop)!=1:
                    raise RuntimeError("Unexpected PCM callback or exit barrier")
                source=source.replace("static int firstTake;", "static int firstTake; static NSMutableData *inPCM;")
                source=source.replace(receive,"""
    if (!inPCM) inPCM = [NSMutableData dataWithCapacity:5760000];
    if (inPCM.length > 9600000) exit(8);
    [inPCM appendBytes:dest length:count*StereoBytes];
"""+receive)
                source=source.replace(stop,"""dispatch_async(frames.writer, ^{
                            NSString *name = firstTake ? @CLOCK_LOG ".one" : @CLOCK_LOG ".two";
                            exit([inPCM writeToFile:name atomically:YES] ? 0 : 9);
                        });""")
        if "capture-pauses" in os.getenv("MAC_CASES", ""):
            output = "[self.pcm replaceBytesInRange:NSMakeRange(0, bytes) withBytes:NULL length:0];"
            if source.count(output) != 1:
                raise RuntimeError("Unexpected ScreenCaptureKit audio boundary")
            source_line = "    size_t pos = self.pcm.length;"
            if source.count(source_line) != 1:
                raise RuntimeError("Unexpected SCK callback boundary")
            source = source.replace(source_line, "probeSource(left,right,stride,count,CMTimeGetSeconds(CMSampleBufferGetPresentationTimeStamp(sample))); " + source_line)
            source = source.replace(output, "probeQueue((const int16_t *)pcm.bytes, bytes/StereoBytes, self.pcm.length/StereoBytes); probeCut((const int16_t *)pcm.bytes, bytes/StereoBytes, self.stopping);\n    " + output)
            probe = ["-include", str(Path(__file__).with_name("mac_pause_probe.h"))]
        # MacNarrowDisplay sets FLYPIN_NATIVE_PORTRAIT only after this build.
        # CheckMacBar verifies a real 390x840 1x secondary before any capture.
        side_stages = (os.getenv("MAC_CASES") == "capture-mac-bar-narrow"
                       and os.getenv("FLYPIN_PORTRAIT_FULL") == "1"
                       and os.getenv("FLYPIN_MAC_BAR_STAGES") == "1"
                       and os.getenv("FLYPIN_MAC_BAR_SCOPE") != "1"
                       and os.getenv("FLYPIN_MAC_BAR_NATIVE_FULLSCREEN") != "1")
        if os.getenv("MAC_CASES") == "capture-mac-bar-full" or side_stages:
            log = root / "artifacts/checks/bar-native.txt"
            if any(p.exists() or p.is_symlink() for p in (log, log.with_suffix(".txt.mask"), log.with_suffix(".txt.rows"))):
                raise RuntimeError("Stale bar trace")
            mark = "self.latest = frame;"
            tick = "if (!audio) {\n                    sendBytes(image.bytes, image.length);"
            if source.count(mark)!=1 or source.count(tick)!=1:
                raise RuntimeError("Unexpected native capture tick")
            source = source.replace(mark, "barDisplay=[metadata.firstObject[SCStreamFrameInfoDisplayTime] unsignedLongLongValue]; " + mark)
            source = source.replace(tick, tick + " barSample(image.bytes,width,height,pw/w);")
            probe = ["-include", str(Path(__file__).with_name("mac_bar_probe.h")), f'-DBAR_LOG="{log}"']
        if os.getenv("FLYPIN_MAC_STALL_TRACE")=="1":
            # Count quiet samples before staging. Do not change PCM, clocks or buffering.
            hit="if (self.silentSamples == 960)"
            assert source.count(hit)==1
            source=source.replace(hit, """if (self.silentSamples == 480)
                fprintf(stderr, "SCK input quiet for 10ms at %.3f\\n",
                        CMTimeGetSeconds(CMSampleBufferGetPresentationTimeStamp(sample)));
            """ + hit)
        source_ci.write_text(source, encoding="utf-8")
        sp.run([*compiler, *probe, "-framework", "Cocoa", "-framework", "CoreMedia", "-framework", "CoreGraphics",
                "-framework", "CoreVideo", "-framework", "ScreenCaptureKit", source_ci, "-o", capture],
               timeout=90, check=True)
    # This build omits the AVFoundation access request and hardware capture.
    sp.run([*compiler, "-DFLYPIN_MIC_FIXTURE", "-framework", "Foundation", "-framework", "AVFoundation",
            "-framework", "CoreMedia", sources / "mac_microphone.m", "-o", microphone], timeout=90, check=True)
    if "capture-origin-mac-" in os.getenv("MAC_CASES", ""):
        build = sp.run([*compiler, "-framework", "AppKit", "-framework", "Foundation", "-framework", "CoreGraphics",
                        Path(__file__).with_name("mac_record_origin.m"), "-o", origin],
                       stdout=sp.PIPE, stderr=sp.STDOUT, timeout=90, text=True)
        if build.returncode:
            print(build.stdout)
            lines = build.stdout.replace(str(root)+"/", "").splitlines()
            details = [line for line in lines if "error:" in line or "undefined" in line.lower() or "ld:" in line]
            reason = " / ".join(details[:3]+lines[-5:])[:740].replace("%", "%25")
            print(f"::error title={rid} AppKit origin clang::{reason}")
            raise SystemExit(build.returncode)
    stamp.write_text(signatures(), encoding="ascii")
    print(f"::notice title={rid} pause inputs::ScreenCaptureKit preflight only, virtual microphone, no camera")


def check_stereo(movie, parts, trace, mic_only=False):
    # No channel override. A mono file or a duplicated downmix must fail.
    pcm = array("h", sp.check_output([app / "env/bin/ffmpeg", "-v", "error", "-nostdin",
        "-protocol_whitelist", "file", "-i", movie, "-map", "0:a:0", "-f", "s16le", "pipe:1"], timeout=10))
    assert abs(len(pcm) - sum(n for _, n in parts)*8000) <= (2048 if movie.suffix == ".mp4" else 0)
    offset = 0
    hz_left, witness = (1200,800) if mic_only else (800,1200)
    basis = [[cmath.exp(-1j*math.tau*hz*i/48000) for i in range(3600)] for hz in (hz_left,1600,1000,witness)]
    for index, frames in parts:
        windows = []
        for frame in range(1, frames-1):
            start = (offset+frame)*8000+400
            left, right = [[sum(a*b for a,b in zip(tone,pcm[start+c:start+7200:2]))/1800
                            for tone in basis] for c in range(2)]
            windows.append([abs(left[0]),abs(right[1]),abs(left[1]),abs(right[0]),
                            abs(left[2]),abs(right[2]),abs(left[2]+right[2]),
                            abs(left[3]),abs(right[3]),abs(left[3]-right[3])])
        values = [round(median(series)) for series in zip(*windows)]
        labels = f"L{hz_left} R1600 L1600 R{hz_left} L1000 R1000 antiSum L{witness} R{witness} diff{witness}"
        print(movie.name,index,labels,values,file=trace,flush=True)
        assert min(values[:2])>2500 and max(values[2:4])<500,values
        assert min(values[4:6])>1500 and values[6]<500,values
        assert (max(values[7:9])<300 if mic_only or index==1 else min(values[7:9])>2500) and values[9]<500,values
        offset += frames


def inspect(output, mode, switching):
    segments = [int(value) for value in (output / "segments.txt").read_text().split()]
    if len(segments) != 3 or min(segments) < 6:
        raise RuntimeError(f"Unexpected pause segments {segments}")
    movie, = output.rglob("*.mp4")
    if mode == 0:
        # RecordingTimelineCase already rejects any audio stream for this case.
        print(f"::notice title={rid} audio cuts::F09-06 silent, decoded {segments}, no audio stream")
        return
    pcm = sp.check_output([app / "env/bin/ffmpeg", "-nostdin", "-v", "error", "-protocol_whitelist", "file",
                           "-i", movie, "-vn", "-af", "pan=mono|c0=c0", "-ar", "48000", "-f", "s16le", "pipe:1"], timeout=8)
    mic_only = os.getenv("FLYPIN_MIC_STEREO_TEST") == "1"
    if mic_only:
        assert mode == 2 and not switching
    if switching or mic_only:
        clips = sorted(output.glob("clip-*.mkv"))
        assert len(clips) == 3
        with (output / "stereo.txt").open("w") as trace:
            for index, clip in enumerate(clips):
                check_stereo(clip, [(index, segments[index])], trace, mic_only)
            check_stereo(movie, list(enumerate(segments)), trace, mic_only)
    samples = array("h", pcm)
    if abs(len(samples)-4000*sum(segments)) >= 2400:
        raise RuntimeError(f"Audio duration {len(samples)} samples vs {segments} frames")
    gaps, offsets = [], []
    for cut in (segments[0], sum(segments[:2])):
        gap = longest = 0
        at = None
        for start in range(cut*4000-4800, cut*4000+4800, 240):
            peak = max(map(abs, samples[start:start+240]))
            gap = gap+5 if peak < 400 else 0
            if gap > longest:
                longest, at = gap, (start-cut*4000)//48+5-gap
        gaps.append(longest)
        offsets.append(at)
    levels = []
    spans = []
    for hz in (800, 1200):
        reference = [cmath.exp(-1j*math.tau*hz*i/48000) for i in range(3600)]
        peaks = []
        for i in range(1, sum(segments)-1):
            at = 4000*i+200
            peaks.append(int(abs(sum(x*y for x,y in zip(reference, samples[at:at+3600])))/1800))
        levels.append((min(peaks), max(peaks)))
        if switching:
            # peaks[0] is frame 1. Exclude each segment's first and last
            # frame from gain estimates to keep AAC cut transients separate.
            start = 0
            parts = []
            for length in segments:
                part = peaks[start:start+length-2]
                parts.append((min(part), median(part), max(part)))
                start += length
            spans.append(parts)
    report = (f"F09-10 mode {mode}, {segments} frames, 48 kHz {len(samples)} samples, "
              f"system 800 / virtual mic 1200 Hz {levels}, quiet ms {gaps}")
    report += " / " + (output / "pulse.txt").read_text().strip().replace("\n", " / ")
    report += f" / starts at ms {offsets}"
    if switching:
        system, mic = spans
        gains = [mid for _, mid, _ in system]
        report += f" / mic on-off-on, min/median/max system {system}, mic {mic}"
        # The middle segment must be muted without doubling the system track.
        failed = (levels[0][0] < 1000 or max(gains) > 1.10 * min(gains) or
                  mic[0][0] < 1000 or mic[1][2] >= 300 or mic[2][0] < 1000)
    else:
        failed = any((low<1000 if mode & bit else high>=300) for bit,(low,high) in zip((1,2), levels))
    if (output / "input.txt").is_file():
        report += (output / "input.txt").read_text()[:200]
    (output / "sound.txt").write_text(report)
    if max(gaps)>10 or failed:
        raise RuntimeError(report)
    print(f"::notice title={rid} audio cuts::{report}")


def run():
    case = os.environ["FLYPIN_CHECK_INCREMENT"]
    if case != "capture-pauses-mic":
        os.environ.pop("FLYPIN_MIC_STEREO_TEST",None)
    is_origin = case == "record-origin-mac"
    if is_origin:
        route = os.environ["FLYPIN_RECORD_ORIGIN_MAC"]
        if route not in {"move", "closed", "covered", "fresh"} or not origin.is_file() or origin.is_symlink():
            raise RuntimeError("Expected a staged AppKit source")
        case = "capture-origin-mac-" + route
    output = root / "artifacts/parity" / rid / case
    if ((not is_origin and case not in modes) or output.exists() or output.resolve() != output or
            sys.argv[1:] != ["dotnet", str(app / "FlyPin.Save.dll"), str(output)] or
            any(p.is_symlink() for p in (stamp, capture, microphone)) or stamp.read_text() != signatures()):
        raise RuntimeError("Expected dedicated, unmodified native pause inputs")
    env = dict(os.environ, FLYPIN_TEST_MIC="tone", FLYPIN_CI_MAC_PAUSE="native")
    if is_origin:
        env["FLYPIN_CI_MAC_ORIGIN"] = "native"
        raise SystemExit(sp.run(sys.argv[1:], env=env, timeout=42, stdin=sp.DEVNULL).returncode)
    if os.getenv("FLYPIN_SCK_COMPARE") == "1":
        env["FLYPIN_SCK_SOURCE_TRACE"] = str(output / "source.txt")
    env["FLYPIN_CUT_TRACE"] = str(output / "input.txt")
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as folder:
        tone = Path(folder) / "input.wav"
        with wave.open(str(tone), "wb") as sound:
            stereo = case == "capture-pauses-switch"
            sound.setparams((2 if stereo else 1, 2, 48000, 0, "NONE", ""))
            block = array("h")
            for i in range(48000):
                tick = math.tau*i/48000
                anti = round(6000*math.sin(tick*1000)) if stereo else 0
                block.append(round(10000*math.sin(tick*800))+anti)
                if stereo:
                    block.append(round(10000*math.sin(tick*1600))-anti)
            sound.writeframes(block.tobytes()*55)
        with sp.Popen(["/usr/bin/afplay", tone], stdin=sp.DEVNULL) as player:
            try:
                result = sp.run(sys.argv[1:], env=env, timeout=42, stdin=sp.DEVNULL)
                if result.returncode:
                    raise SystemExit(result.returncode)
                if player.poll() is not None:
                    raise RuntimeError(f"System tone unavailable, afplay exited {player.returncode}")
            finally:
                if player.poll() is None:
                    player.terminate()
    if "FLYPIN_SCK_SOURCE_TRACE" in env:
        segments = (output / "source.txt").read_text().split("start\n")[1:]
        assert len(segments) == 3
        for seg in segments:
            pairs = [line.split() for line in seg.splitlines() if line.startswith("paired ")]
            assert pairs and all(int(n)==4000 for _, _, n in pairs)
            print("::notice::SCK exact sample pairs", len(pairs)*4000, "offset", pairs[0][1],
                  [line for line in seg.splitlines() if not line.startswith("paired ")][:15])
    inspect(output, modes[case], case == "capture-pauses-switch")


try:
    if sys.argv[1:] == ["--stage", rid, str(app)]:
        stage()
    else:
        run()
except Exception as exc:
    print(f"::error title={rid} native pause::{type(exc).__name__} {str(exc)[:510]}")
    raise

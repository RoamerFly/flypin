"""Restore an interrupted mixed recording without live input devices."""
from array import array
import argparse
import json
import math
from pathlib import Path
import shutil
import subprocess as sp
from concurrent.futures import ThreadPoolExecutor
from threading import Event, Timer
import time
import tempfile

from verify_recording_matrix import digest, env, ff, hashes, install_encoder, rid, suffix


def intervals(flags):
    edges = [i for i, active in enumerate(flags) if active and (i == 0 or not flags[i-1])]
    ends = [i+1 for i, active in enumerate(flags) if active and (i+1==len(flags) or not flags[i+1])]
    return list(zip(edges, ends, strict=True))


def decode_levels(tool, movie):
    # Process both frequencies in one pass, without retaining the full PCM track.
    tables = {hz: [[f(2*math.pi*hz*i/48000) for i in range(960)]
                   for f in (math.cos, math.sin)] for hz in (800, 1200)}
    levels = {hz: [] for hz in tables}
    samples = 0
    args = [tool, "-nostdin", "-v", "error", "-xerror", "-i", movie,
            "-vn", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"]
    with sp.Popen(args, stdout=sp.PIPE, env=env) as decoder:
        watchdog = Timer(120, decoder.kill)
        watchdog.start()
        try:
            while chunk := decoder.stdout.read(1920*50):
                samples += len(chunk)//2
                for offset in range(0, len(chunk)-1919, 1920):
                    raw = chunk[offset:offset+1920]
                    block = array("h", raw) if raw.strip(b"\x00") else None
                    active = block and max(map(abs, block)) > 1000
                    for hz, trig in tables.items():
                        power = 0
                        if active:
                            power = math.hypot(*(sum(v*w for v,w in zip(block,table))
                                                 for table in trig))/480
                        levels[hz].append(power)
            if decoder.wait():
                raise sp.CalledProcessError(decoder.returncode, args)
        finally:
            watchdog.cancel()
            if decoder.poll() is None:
                decoder.kill()
    return samples, levels


def verify_timestamps(tool, movie, frames, samples, channels=1):
    assert channels in (1,2)
    layout = b"stereo" if channels==2 else b"mono"
    # Raw decoding drops the media timeline. Preserve PTS to catch a shifted
    # track or an edit-list gap even when all the marker samples are present.
    args = [tool, "-nostdin", "-v", "error", "-xerror", "-copyts", "-i", movie,
            "-map", "0:v:0", "-map", "0:a:0", "-vf", "scale=1:1,format=gray",
            "-fps_mode", "passthrough", "-enc_time_base:v", "1:48000",
            "-enc_time_base:a", "1:48000", "-f", "framecrc", "-"]
    ticks = [0, 0]
    headers = set()
    with sp.Popen(args, stdout=sp.PIPE, env=env) as decoder:
        watchdog = Timer(120, decoder.kill)
        watchdog.start()
        try:
            for row in decoder.stdout:
                if row.startswith(b"#"):
                    headers.add(row.strip())
                    continue
                stream, _, pts, duration, size = map(int, row.split(b",")[:5])
                assert stream in (0, 1)
                assert pts == ticks[stream], ("presentation timestamp", stream, pts, ticks[stream])
                step = 4000 if stream == 0 else size // (2 * channels)
                assert step > 0 and duration == step, ("packet duration", stream, duration, step)
                ticks[stream] += step
            if decoder.wait():
                raise sp.CalledProcessError(decoder.returncode, args)
        finally:
            watchdog.cancel()
            if decoder.poll() is None:
                decoder.kill()
    assert {b"#tb 0: 1/48000", b"#tb 1: 1/48000", b"#sample_rate 1: 48000",
            b"#channel_layout_name 1: "+layout, b"#codec_id 1: pcm_s16le"} <= headers, headers
    assert ticks == [frames*4000, samples], ticks
    print("PASS continuous video and audio timestamps (48 kHz ticks)", ticks)


def video_intervals(tool, movie, info, markers):
    gray = ff(tool, "-i", movie, "-fps_mode", "passthrough", "-vf", "scale=1:1,format=gray",
              "-f", "rawvideo", "-")
    assert len(gray)==info["frames"]>=markers[-1]*12, (len(gray),info["frames"])
    assert all(v<30 or v>225 for v in gray)
    video = intervals([v>225 for v in gray])
    print("video frames",len(gray),"markers",video)
    assert len(video)==len(markers)
    for (start,end),expected in zip(video,markers,strict=True):
        assert 4<=end-start<=10 and abs(start/12-expected)<1, (start,end,expected)
    return video


def verify(tool, movie, info, markers, channels=1):
    video = video_intervals(tool, movie, info, markers)
    samples, levels = decode_levels(tool, movie)
    assert abs(samples-info["frames"]*4000)<=1024, samples
    verify_timestamps(tool, movie, info["frames"], samples, channels)
    verify_markers(video, levels)
    print("PASS drift recovery",rid,"frames",info["frames"],"samples",samples,
          "SHA256",digest(movie))


def verify_markers(video, levels):
    # Inspect both sources even if one track has already lost the final tone.
    tracks = {hz: intervals([v > 2400 for v in level]) for hz, level in levels.items()}
    for hz, sound in tracks.items():
        print("frequency", hz, "20ms windows", sound)
        if sound and video:
            # A missing interior marker can shift indices. These two offsets
            # describe ordered pairs only, never a substitute for count checks.
            n = min(len(sound), len(video))
            offsets = [(sound[i][0]*.02-video[i][0]/12)*1000 for i in (0, n-1)]
            print("ordered onsets", hz, "found", len(sound), "expected", len(video),
                  "first ms", round(offsets[0], 2), "pair", n, "ms", round(offsets[1], 2))
    for hz, sound in tracks.items():
        level = levels[hz]
        assert len(sound)==len(video), ("audio marker count", hz, len(sound), len(video))
        for start,end in sound:
            assert 21<=end-start<=29, (hz,start,end)
            assert 3000<level[(start+end)//2]<7000
        errors = [(tick*.02-frame/12)*1000 for pair,clip in zip(sound,video,strict=True)
                  for tick,frame in zip(pair,clip,strict=True)]
        print("audio minus video ms",hz,[round(v,2) for v in errors])
        print(hz, "max abs ms", round(max(map(abs,errors)),2),
              "last minus first onset ms", round(errors[-2]-errors[0],2))
        assert max(map(abs,errors))<=150,errors


def measure_restore(command, folder, session, timeout, cancel=False):
    # Logical bytes only. Sample the export volume, excluding the original and
    # the application. A rename or deletion during a scan can invalidate it.
    original = sum(item.stat().st_size for item in session.iterdir())
    done = Event()
    run_env = dict(env, FLYPIN_TEST_CANCEL_EXPORT="1") if cancel else env
    start = time.monotonic()
    peak = scans = 0

    def sample():
        nonlocal peak, scans
        while not done.is_set():
            try:
                files = [p for p in folder.iterdir() if p != session]
                sizes = [item.stat().st_size for p in files
                         for item in (p.iterdir() if p.is_dir() else [p])]
            except (FileNotFoundError, NotADirectoryError, PermissionError):
                done.wait(.05)
                continue
            peak = max(peak, sum(sizes))
            scans += 1
            done.wait(.05)

    with ThreadPoolExecutor(max_workers=1) as pool:
        monitor = pool.submit(sample)
        try:
            result = sp.run(command, env=run_env, capture_output=True, timeout=timeout)
        finally:
            done.set()
        monitor.result()
    assert result.returncode == 0, (result.returncode, result.stderr.decode(errors="replace"))
    assert scans and peak > 0, (scans, peak)
    print("cancel" if cancel else "restore", rid, f"elapsed={time.monotonic()-start:.2f}s",
          f"input={original} sampled_extra={peak} ratio={peak/original:.3f} scans={scans}")


def main(root, package, lecture=False, cancel=False, source_only=False, bundled=False):
    manifest = json.loads((root/"origin.json").read_text())
    markers = [.5, 30, *range(60, 2701, 60)] if lecture else [.5,30,60,90,120]
    assert manifest["markers"] == markers, manifest["markers"]
    original = root/"混录恢复"
    assert hashes(original)==manifest["hashes"]
    if source_only:
        # Interrupted Matroska can have an incomplete last packet. Inspect
        # source content separately from the recovered MP4 timeline.
        tool = shutil.which("ffmpeg")
        if not tool:
            raise FileNotFoundError("ffmpeg required for source diagnosis")
        movie, = original.glob("pending-*.part.mkv")
        video = video_intervals(tool, movie, manifest, markers)
        samples, levels = decode_levels(tool, movie)
        verify_markers(video, levels)
        print("PASS source markers", rid, "frames", manifest["frames"], "samples", samples)
        return
    with tempfile.TemporaryDirectory() as tmp:
        app = Path(tmp)/"FlyPin 测试"
        shutil.copytree(package,app)
        if bundled:
            tool = app / "env/bin" / ("ffmpeg" + suffix)
            if not tool.is_file():
                raise FileNotFoundError(f"Missing bundled encoder: {tool}")
            print("Bundled encoder SHA256", digest(tool))
        else:
            tool = install_encoder(app)
        folder = Path(tmp)/"长录屏 恢复"
        session = folder/(".FlyPin-"+"c"*32)
        shutil.copytree(original,session)
        assert hashes(session)==manifest["hashes"]
        command = [app/("FlyPin.Save"+suffix), "--recovery-smoke", folder]
        timeout = 480 if lecture else 100
        if cancel:
            measure_restore(command, folder, session, timeout, cancel=True)
            assert set(folder.iterdir())=={session}
            assert hashes(session)==manifest["hashes"]
            print("PASS cancelled active export, original intact, no temporary files", rid)
        measure_restore(command, folder, session, timeout)
        assert hashes(session)==hashes(original)==manifest["hashes"]
        movie, = folder.glob("FlyPin_*.mp4")
        assert set(folder.iterdir())=={session,movie}
        profile = (original / "format.txt").read_text().strip() if (original / "format.txt").exists() else ""
        verify(tool,movie,manifest,markers,2 if profile=="ffv1-12-pcm48-stereo" else 1)


if __name__=="__main__":
    if not __debug__:
        raise SystemExit("Run with assertions enabled")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("package", type=Path, nargs="?")
    parser.add_argument("--source-only", action="store_true", help="Check raw markers before recovery")
    parser.add_argument("--lecture", action="store_true", help="Require all 47 markers through 45 minutes")
    parser.add_argument("--cancel", action="store_true", help="Cancel during MP4 encoding before retry")
    parser.add_argument("--bundled", action="store_true", help="Require the package's own FFmpeg for recovery and verification")
    args = parser.parse_args()
    if args.bundled and args.source_only:
        parser.error("--bundled requires a recovery package")
    if args.source_only == bool(args.package) or (args.source_only and args.cancel):
        parser.error("Supply either a recovery package or --source-only without --cancel")
    main(**vars(args))

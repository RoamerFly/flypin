"""F09-09. Diagnose X247 independently, before FFmpeg and without a toolbar.

Success here means the anomaly was reproduced on the input. It never
turns X247's full-frame RGB failure into a pass.
"""
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess as sp
import sys
import tempfile


def layer_diagnostics(rid, frames, expected):
    """Reproduce MacBarCase's four (int) casts without changing its evidence."""
    affected = [r for r in frames if r["spatial"]["bad"]]
    seen = Counter()
    exact = truncated = enclosing = simultaneous = 0
    def historical(layer):
        x, y, w, h, level = layer
        return [int(x), int(y), int(w), int(h), level]
    for row in affected:
        left, top, right, bottom = row["spatial"]["box"]
        def contains(layer):
            x, y, w, h, _ = layer
            return x <= left <= right < x+w and y <= top <= bottom < y+h
        # Count frames separately from the number of overlaid rectangles.
        # A matching layer must itself contain the box in unrounded coordinates.
        layers = row["layers"]
        exact += any(v == expected and contains(v) for v in layers)
        truncated += any(historical(v) == expected for v in layers)
        enclosing += any(contains(v) for v in layers)
        simultaneous += any(historical(v) == expected and contains(v) for v in layers)
        seen.update(sorted(set(map(tuple, layers))))
    for i, (raw, count) in enumerate(seen.most_common(4), 1):
        print(f"::notice title={rid} layer {i}::Raw xywh/level {list(raw)} "
              f"X247 casts {historical(raw)} frames {count}/{len(affected)}.")
    print(f"::notice title={rid} layer attribution::X247 {expected}, frames {len(affected)}, "
          f"exact+contains={exact} cast-match={truncated} single-raw-contains={enclosing} "
          f"cast-match+same-raw-contains={simultaneous}, distinct={len(seen)}. "
          "Geometry only. Strict full-frame test unchanged.")
    return exact, truncated, enclosing, simultaneous


def spatial(rid,frames,layer,colors):
    phases=("blue","green")
    samples=[r["spatial"] for r in frames]
    centers=[Counter(tuple(r["spatial"]["centerRGB"]) for r in frames if r["phase"]==p)
             for p in phases]
    uneven=[(r["phase"],r["n"],r["spatial"]["centerDifferent"]) for r in frames
            if r["spatial"]["centerDifferent"]]
    print(f"::notice title={rid} F09-09 raw center::16x16 RGB x {len(frames)} frames. "
          f"Blue, green RGB frame counts {[dict(c) for c in centers]}. Nonuniform frames {uneven}.")
    if uneven:
        raise RuntimeError("No single central RGB reference. "+str(uneven))
    for i,counts in enumerate(centers):
        for red,g,b in counts:
            assert all(0<=v<=255 for v in (red,g,b))
            if (g<=max(red,b) if i else b<=max(red,g)):
                raise RuntimeError("Unexpected phase color "+str(counts))
    bad=[r for r in frames if r["spatial"]["bad"]]
    affected=[sum(r["phase"]==p for r in bad) for p in phases]
    overlap=[sum(r["spatial"]["insideX247"] for r in bad if r["phase"]==p) for p in phases]
    bounds=[op(r["spatial"]["box"][n] for r in bad) for n,op in enumerate((min,min,max,max))] if bad else []
    def total(name):
        return sum(s[name] for s in samples)
    def peak(name):
        return max(s[name] for s in samples)
    def covered(r):
        # A matching WindowServer layer must enclose all the anomalous
        # pixels on this frame, not just intersect their union over time.
        x,y,w,h,_=layer
        left,top,right,bottom=r["spatial"]["box"]
        return layer in r["layers"] and x<=left<=right<x+w and y<=top<=bottom<y+h
    same=sum(covered(r) for r in bad)
    assert all((s["bad"]>0)==(s["peak"]>12) and (s["barBad"]>0)==(s["barPeak"]>12)
               and 0<=s["insideX247"]<=s["cornerBad"]<=s["bad"] for s in samples)
    result=(f"Raw RGB spatial delta to same-frame center >12, affected={affected}/{colors}, "
            f"bad={total('bad')} bounds={bounds} peak={peak('peak')} upperRight64x48={total('cornerBad')} "
            f"outsideCornerPeak={peak('outsideCornerPeak')} toolbarBad={total('barBad')} toolbarPeak={peak('barPeak')} "
            f"WindowServer={same}/{len(bad)} frames uncovered={total('uncovered')}px "
            f"insideX247 blue/green={overlap} outsideX247Peak={peak('outsidePeak')}. X247 strict RGB FAIL.")
    print(f"::notice title={rid} F09-09 spatial::{result}")
    if (min(affected)<1 or min(overlap)<1 or same!=len(bad) or total("uncovered") or
            total("cornerBad")!=total("bad") or peak("outsideCornerPeak")>12 or peak("barPeak")>12):
        raise RuntimeError("Spatial localization inconclusive. "+result)


def compare(rid,rows):
    intel=rid=="osx-x64"
    old="30/33,1936px,1908,0..1915,15,peak211" if intel else "35/35,2024px,1012,4..1019,11,peak216"
    layer=[1898,-6,28,28,2147483630] if intel else [1011,-1,10,18,2147483630]
    frames=[r for r in rows if "n" in r]
    checks=[r for r in rows if "n" not in r]
    assert [r["phase"] for r in checks]==["before","between","resume","after"]
    assert max(r["backingPeak"] for r in checks)<=12
    for r in checks:
        b,g,red,a,x,y=r["bgraXY"]
        green=r["phase"] in ("resume","after")
        assert 0<=x<64 and 0<=y<48 and r["minAlpha"]==a==255
        assert max(red,abs(g-255*green),abs(b-255*(not green)))==r["backingPeak"]
    print(f"::notice title={rid} X265 reference::View sRGB BGRA peaks {[r['backingPeak'] for r in checks]}, "
          f"blue/green BGRA+xy {[r['bgraXY'] for r in checks[::2]]}. "
          f"NSBitmapImageRep {checks[0]['cacheProfile']} converted RGB peaks {[r['cachePeak'] for r in checks]}, "
          f"blue/green RGB+xy {[r['cacheRGBXY'] for r in checks[::2]]}")
    colors=[sum(r["phase"]==color for r in frames) for color in ("blue","green")]
    assert colors[0]>=(16 if intel else 18) and colors[1]>=17,colors
    assert [r["phase"] for r in frames]==["blue"]*colors[0]+["green"]*colors[1]
    for color,count in zip(("blue","green"),colors):
        assert [r["n"] for r in frames if r["phase"]==color]==list(range(1,count+1))
    bad=[r for r in frames if r["bad"]]
    affected=[sum(r["phase"]==color for r in bad) for color in ("blue","green")]
    layers=[r["layers"].count(layer) for r in frames]
    before=[r["layers"].count(layer) for r in checks]
    bounds=[op(r["box"][n] for r in bad) for n,op in enumerate((min,min,max,max))] if bad else []
    peak=max(r["peak"] for r in frames)
    wrong=sum(r["bad"] for r in bad)
    uncovered=sum(r["uncovered"] for r in bad)
    overlap=sum(r["insideX247"] for r in bad)
    bar=max(r["barPeak"] for r in frames)
    outside=max(r["outsidePeak"] for r in frames)
    same=sum(layer in r["layers"] for r in bad)
    assert all((r["bad"]>0)==(r["peak"]>12) for r in frames)
    print(f"::notice title={rid} X247 layers::WindowServer xywh/level {layer}: before,between,resume,after {before}, "
          f"during {min(layers)}..{max(layers)}, matches {same}/{len(bad)} affected frames. "
          f"Private backing 4x3072px peak {max(r['backingPeak'] for r in checks)}. No second display capture.")
    rgb="FAIL" if bad else "no exceedances on this sample"
    result=(f"X247 MP4 {old}. Independent ScreenCaptureKit raw BGRA 12fps, no toolbar or encoder. "
            f"Strict RGB {rgb} threshold=12 affected={affected}/{colors} bad={wrong} bounds={bounds} peak={peak} "
            f"inside X247={overlap}/{wrong} outsidePeak={outside} toolbarRectPeak={bar} "
            f"outside WindowServer={uncovered} X247 full RGB still FAIL")
    print(f"::notice title={rid} F09-09 reference::{result}")
    layer_diagnostics(rid, frames, layer)
    spatial(rid,frames,layer,colors)
    print(f"::notice title={rid} F09-09 diagnosis::Localized spatial variation to the upper right "
          "on both unencoded colors within the X247 WindowServer layer. No color correction. "
          "Specific indicator unknown. X247 strict RGB FAIL.")


def main(rid):
    if not (__debug__ and sys.platform=="darwin" and os.geteuid() and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and len(sys.argv)==1
            and rid=={"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine())
            and sp.run(["sysctl","-in","sysctl.proc_translated"],stdout=sp.PIPE).stdout.strip()!=b"1"):
        raise RuntimeError("requires an isolated native hosted Mac")
    root=Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    tools=root/"artifacts/checks/bin/FlyPin.Save/release/env/recorder"
    capture=tools/"FlyPin.Capture"
    stamp=tools/"mac-pause-fixtures.txt"
    for path in (stamp,capture):
        assert path.resolve(strict=True)==path and path.is_file(),"expected isolated --stage inputs"
    assert hashlib.sha256(capture.read_bytes()).hexdigest()==stamp.read_text().splitlines()[0],"changed capture"
    output=root/"artifacts/parity"/rid/"capture-mac-corner-reference"
    assert output.resolve()==output and not output.exists()
    output.mkdir(parents=True)
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as temp:
        binary=Path(temp)/"corner-reference"
        source=Path(__file__).resolve().with_name("mac_corner_reference.m")
        build=sp.run(["xcrun","clang","-O2","-fobjc-arc","-mmacosx-version-min=13.0","-framework","AppKit",
                      "-framework","CoreGraphics",source,"-o",binary],text=True,stdout=sp.PIPE,
                     stderr=sp.STDOUT,timeout=60)
        if build.returncode:
            print(build.stdout)
            errors=[s for s in build.stdout.splitlines() if "error:" in s or "ld:" in s or "Undefined symbols" in s]
            raise RuntimeError("clang "+(" / ".join(errors) or build.stdout[-460:]))
        observed=sp.run([binary,capture],cwd=temp,stdin=sp.DEVNULL,stdout=sp.PIPE,stderr=sp.PIPE,text=True,timeout=32)
    (output/"raw-stats.jsonl").write_text(observed.stdout)
    if observed.returncode:
        last=observed.stdout.splitlines()[-1:] or ["no measurements"]
        raise RuntimeError(f"AppKit reference {observed.returncode} {observed.stderr[-360:]} last={last[0][:380]}")
    compare(rid,[json.loads(line) for line in observed.stdout.splitlines()])


if __name__=="__main__":
    rid=os.getenv("RID")
    try:
        main(rid)
    except Exception as error:
        msg=str(error).replace("\n"," / ").replace("%","%25")[:840]
        print(f"::error title={rid} F09-09 source diagnosis::{type(error).__name__} {msg}")
        raise

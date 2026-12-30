"""F09-09. Diagnose X247 independently, before FFmpeg and without a toolbar.

Success here means the anomaly was reproduced on the input. It never
turns X247's full-frame RGB failure into a pass.
"""
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess as sp
import sys
import tempfile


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
    rgb="FAIL" if bad else "PASS"
    result=(f"X247 MP4 {old}. Independent ScreenCaptureKit raw BGRA 12fps, no toolbar or encoder. "
            f"Strict RGB {rgb} threshold=12 affected={affected}/{colors} bad={wrong} bounds={bounds} peak={peak} "
            f"inside X247={overlap}/{wrong} outsidePeak={outside} toolbarRectPeak={bar} "
            f"outside WindowServer={uncovered} X247 full RGB still FAIL")
    print(f"::notice title={rid} F09-09 reference::{result}")
    if (min(affected)<1 or same!=len(bad) or uncovered or overlap!=wrong or outside>12 or bar>12):
        raise RuntimeError("X247 input-side attribution inconclusive. "+result)
    print(f"::notice title={rid} F09-09 diagnosis::Reproduced on unencoded display input in both colors. "
          "System-layer overlap only. Does not identify the specific indicator or clear full-screen RGB.")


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

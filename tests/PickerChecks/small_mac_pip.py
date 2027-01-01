"""F09-08. Real ScreenCaptureKit crops and the isolated Core Image camera fixture."""
import importlib.util
import json
import os
from pathlib import Path
import platform
import re
import subprocess as sp
import sys
import tempfile
import time


# No capture or camera code in the source window. Only the recording worker
# receives the global screen rectangle. Report both point and pixel dimensions.
PEER = r"""
#import <Cocoa/Cocoa.h>
int main(void) {
    @autoreleasepool {
        NSApplication *app = NSApplication.sharedApplication;
        [app setActivationPolicy:NSApplicationActivationPolicyAccessory];
        NSScreen *screen = NSScreen.screens.firstObject;
        NSRect b = screen.frame;
        if (NSScreen.screens.count != 1 || !NSEqualPoints(b.origin,NSZeroPoint) ||
            b.size.width < 640 || b.size.height < 480) return 2;
        NSRect rect = NSMakeRect(100,b.size.height-350,280,250);
        NSWindow *w = [[NSWindow alloc] initWithContentRect:rect
            styleMask:NSWindowStyleMaskBorderless backing:NSBackingStoreBuffered defer:NO];
        w.level = NSFloatingWindowLevel;
        w.opaque = YES;
        w.backgroundColor = [NSColor colorWithSRGBRed:0 green:1 blue:0 alpha:1];
        [w orderFrontRegardless];
        [w display];
        dispatch_after(dispatch_time(DISPATCH_TIME_NOW,NSEC_PER_SEC),dispatch_get_main_queue(),^{
            if (!NSEqualRects(w.frame,rect) || !w.isVisible) exit(3);
            printf("green %.0f %.0f %.0f\n",b.size.width,b.size.height,screen.backingScaleFactor);
            fflush(stdout);
            dispatch_async(dispatch_get_global_queue(QOS_CLASS_UTILITY,0),^{
                getchar();
                dispatch_async(dispatch_get_main_queue(),^{ [app terminate:nil]; });
            });
        });
        [app run];
    }
    return 0;
}
"""


def decode(tool, movie, width, height, corner, count, loss=False):
    # Ignore only chroma boundaries when sampling. The 2x2 minimum really
    # covers the entire crop. No background is visible in that one case.
    w, h = width + width % 2, height + height % 2
    result = sp.run([tool,"-nostdin","-v","info","-xerror","-i",movie,"-map","0:v:0",
                     "-vf","showinfo","-fps_mode","passthrough","-pix_fmt","rgb24","-f","rawvideo","pipe:1"],
                    capture_output=True,check=True,timeout=20)
    stream = result.stderr.decode(errors="replace")
    records = re.findall(r"Parsed_showinfo[^\n]*?\bn:\s*(\d+)\s+pts:.*?pts_time:(\S+).*?\bs:(\d+x\d+)\s",stream)
    assert len(records)==count and len(result.stdout)==count*w*h*3, (movie,len(records),count,len(result.stdout))
    for i,(n,pts,size) in enumerate(records):
        assert int(n)==i and abs(float(pts)-i/12)<.001 and size==f"{w}x{h}", (i,n,pts,size)
    x = 0 if corner in (1,3) else width-1
    y = height-1 if corner < 2 else 0
    # Keep the probes away from the encoding padding on odd-sized selections.
    if width>=32 and height>=32:
        x = 5 if x==0 else width-6
        y = 4 if y==0 else height-5
    samples = []
    peak = 0
    for i in range(count):
        def pixel(px,py):
            offset = ((i*h+py)*w+px)*3
            return tuple(result.stdout[offset:offset+3])
        r,g,b = pixel(x,y)
        # Camera one cycles red/magenta. The identically labelled second
        # camera cycles yellow/white, and would fail the green check.
        if loss and r<35 and g>220 and b<35:
            # Once the lost camera becomes transparent it must stay absent.
            pass
        else:
            assert i==len(samples) and r>205 and g<45, (movie.name,i,x,y,r,g,b)
            samples.append(b)
        if (width,height)!=(2,2):
            for px,py in ((width//2,height//2),(width-1-x,height-1-y)):
                dr,dg,db = pixel(px,py)
                peak = max(peak,dr,255-dg,db)
    if loss:
        assert 7<=len(samples)<=count-7, (movie.name,len(samples),count)
    assert min(samples)<45 and max(samples)>205 and peak<=14, (movie.name,samples,peak)
    return dict(file=movie.name,frames=count,encoded=[w,h],cameraProbe=[x,y],blue=samples,desktopPeak=peak)


def main():
    rid = os.environ.get("RID")
    if not (__debug__ and sys.platform=="darwin" and os.geteuid()!=0 and os.getenv("GITHUB_ACTIONS")=="true"
            and os.getenv("RUNNER_ENVIRONMENT")=="github-hosted" and len(sys.argv)==1
            and rid=={"arm64":"osx-arm64","x86_64":"osx-x64"}.get(platform.machine()) and rid):
        raise SystemExit("Expected a private native Mac runner")
    root = Path(os.environ["GITHUB_WORKSPACE"]).resolve(strict=True)
    tools = root/"artifacts/checks/bin/FlyPin.Save/release/env/recorder"
    ffmpeg = tools.parent/"bin/ffmpeg"
    camera = tools/"FlyPin.Camera"
    assert not camera.exists() and not camera.is_symlink()
    assert all(p.resolve(strict=True)==p for p in (tools/"FlyPin.Recording",tools/"FlyPin.Capture",ffmpeg))
    spec = importlib.util.spec_from_file_location("mac_stall",Path(__file__).with_name("mac_stall.py"))
    helper = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(helper)
    assert (tools/"mac-pause-fixtures.txt").read_text().splitlines()[0]==helper.digest(tools/"FlyPin.Capture")
    out = root/"artifacts/parity"/rid/"small-mac-pip"
    out.mkdir(parents=True)
    compiler = ["xcrun","clang","-fobjc-arc","-mmacosx-version-min=13.0"]
    sp.run([*compiler,"-DFLYPIN_CAMERA_FIXTURE","-framework","Foundation","-framework","AVFoundation",
            "-framework","CoreMedia","-framework","CoreVideo","-framework","CoreImage","-framework","CoreGraphics",
            root/"prototypes/Recording/mac_camera.m","-o",camera],check=True,timeout=90)
    names = json.loads(sp.check_output([camera,"--list"],timeout=8))
    assert names=={"av:b25l":"测试相机","av:dHdv":"测试相机"},names
    loss = os.getenv("FLYPIN_CAMERA_NOTIFICATION")=="1"
    if loss:
        sp.run([*compiler, "-fsyntax-only",root/"prototypes/Recording/mac_camera.m"],check=True,timeout=90)
        signal = out/"signal"
        os.environ["FLYPIN_TEST_DROP"]=str(signal)
    failures = []
    with tempfile.TemporaryDirectory(dir=os.environ["RUNNER_TEMP"]) as tmp:
        source = Path(tmp)/"pip-source"
        sp.run([*compiler,"-framework","Cocoa","-x","objective-c","-","-o",source],
               input=PEER,text=True,check=True,timeout=90)
        with helper.session([source],out/"source.log") as peer:
            _,sw,sh,scale = helper.line(peer,"green",timeout=10)
            s = int(scale)
            assert s in (1,2)
            cases = [(160,120,0)] if loss else [(60,44,0),(4,38,1),(63,47,2),(2,2,3)]
            for width,height,corner in cases:
                label = f"{width}x{height}-corner{corner}"
                folder = out/label
                log = out/(label+".log")
                args = [tools/"FlyPin.Recording",folder,"False","--mac","0","0",sw,sh,
                        str(int(sw)*s),str(int(sh)*s),"--pip",str(corner),"--camera","av:b25l",
                        "--region",str(180*s),str(180*s),str(width),str(height)]
                try:
                    assert peer.poll() is None
                    with helper.session(args,log) as worker:
                        helper.line(worker,"READY 0 0 0")
                        helper.line(worker,"RECORDING","start\n")
                        if loss:
                            time.sleep(1.3)
                            signal.touch(exist_ok=False)
                            start = time.monotonic()
                            while "CAMERA_LOST" not in log.read_text() and time.monotonic()-start < 2:
                                time.sleep(.02)
                            latency = time.monotonic()-start
                            assert latency<1 and "CAMERA_LOST" in log.read_text(),latency
                            time.sleep(1.25)
                        else:
                            time.sleep(1.6)
                        count = int(helper.line(worker,"PAUSED 1","pause\n")[2])
                        assert count>=12,count
                        helper.line(worker,f"EXPORTED {count}","export\n")
                        worker.stdin.write("quit\n")
                        worker.stdin.flush()
                        assert worker.wait(6)==0
                    events = log.read_text(errors="replace").splitlines()
                    assert events.count("CAMERA_CONNECTED")==1 and events.count("CAMERA_LOST")==int(loss),events
                    clip, = folder.glob("clip-*.mkv")
                    proof = [decode(ffmpeg,m,width,height,corner,count,loss) for m in (clip,folder/"output.mp4")]
                    if loss:
                        visible=[len(p["blue"]) for p in proof]
                        assert visible[0]==visible[1],visible
                        (out/"checks.txt").write_text(f"PASS {rid} selected device lost in {latency:.3f}s, "
                            f"camera {visible[0]} frames then desktop only {count-visible[0]}, MKV and MP4")
                    (folder/"decoded.json").write_text(json.dumps(proof))
                    print(f"::notice title=Mac F09-08::{rid} {label} PASS {count} frames per clip and MP4, "
                          f"SCK {sw}x{sh}@{s}, camera frames {[len(p['blue']) for p in proof]}, desktop peak {[p['desktopPeak'] for p in proof]}")
                except Exception as exc:
                    failures.append(label)
                    print(f"::error title=Mac F09-08::{label} {exc!r}"[:650],flush=True)
            peer.stdin.close()
            assert peer.wait(6)==0
    assert not failures,failures


if __name__=="__main__":
    main()

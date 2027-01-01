"""Compare default output render deadlines to raw ScreenCaptureKit gaps on isolated Intel Mac."""
import os
import platform
import subprocess as sp
from pathlib import Path
import time

assert os.environ["RUNNER_ENVIRONMENT"]=="github-hosted" and platform.machine()=="x86_64"
root=Path(os.environ["RUNNER_TEMP"])
source=Path("prototypes/Recording/mac_capture.m").read_text()
gate="!CGPreflightScreenCaptureAccess() && !CGRequestScreenCaptureAccess()"
assert source.count(gate)==1
source=source.replace(gate,"!CGPreflightScreenCaptureAccess()")
source=source.replace("CGRect bounds = CGRectMake(x,y,w,h);",
                      "CGRect bounds = CGDisplayBounds(CGMainDisplayID()); w=pw=bounds.size.width; h=ph=bounds.size.height;")
needle="    if (self.probe) {"
assert source.count(needle)==1
source=source.replace(needle,r"""
    static int quiet;
    static double quietStart, end;
    double pts=CMTimeGetSeconds(CMSampleBufferGetPresentationTimeStamp(sample));
    if (end && fabs(pts-end)>1.5/48000) fprintf(stderr,"jump %.9f %.9f\n",end,pts);
    end=pts+count/48000.;
    for (int i=0;i<count;i++) {
        if (abs(dest[2*i])<400 && abs(dest[2*i+1])<400) {
            if (!quiet) quietStart=pts+i/48000.;
            quiet++;
        } else {
            if (quiet>=480) fprintf(stderr,"gap %.9f %d\n",quietStart,quiet);
            quiet=0;
        }
    }
""" + needle)
(root/"input.m").write_text(source)
sp.run(["clang","-O2","tests/PickerChecks/mac_output_clock.c","-framework","AudioUnit",
        "-framework","AudioToolbox","-o",root/"output-clock"],check=True)
sp.run(["clang","-fobjc-arc","-O2",root/"input.m","-framework","Cocoa","-framework","CoreMedia",
        "-framework","CoreGraphics","-framework","CoreVideo","-framework","ScreenCaptureKit",
        "-o",root/"sck-clock"],check=True)
folder=Path("artifacts/output-clock")
folder.mkdir(parents=True)
with (folder/"sck.txt").open("w") as log, (folder/"render.txt").open("w") as data:
    with sp.Popen([root/"sck-clock","0","0","320","180","320","180","0","0","320","180","12","--monitor-stereo"],
                  stdin=sp.PIPE,stdout=sp.DEVNULL,stderr=log) as cap:
        try:
            time.sleep(1)
            assert cap.poll() is None
            sp.run([root/"output-clock"],stdout=data,timeout=26,check=True)
            cap.communicate(b"q",timeout=8)
            assert cap.returncode==0
        finally:
            if cap.poll() is None:
                cap.kill()

rows=[tuple(map(float,l.split())) for l in (folder/"render.txt").read_text().splitlines()]
lines=(folder/"sck.txt").read_text().splitlines()
gaps=[(float(t),int(n)) for tag,t,n in (l.split() for l in lines if l.startswith("gap "))]
def position(frame):
    return next(host+(frame-first)/48000 for host,_,first,n in rows if first<=frame<first+n)
marks=[]
for frame,duration in [(144000,9600),(768000,14400)]:
    at=position(frame)
    candidates=[(t-at,n) for t,n in gaps if abs(t-at)<.25 and abs(n-duration)<960]
    print("::notice::marker",frame,at,candidates)
    assert len(candidates)==1
    marks.append(candidates[0][0])
offset=sum(marks)/2
holes=[(a+n/48000,c,s+n,u) for (a,b,s,n),(c,d,u,v) in zip(rows,rows[1:])
       if abs(s+n-u)>1 or abs(c-a-n/48000)>.002]
late=[(a,b) for a,b,s,n in rows if b>a]
extras=[(t-offset,n) for t,n in gaps if position(48000)<t<position(900000)
        and all(abs(t-offset-position(m))>.02 for m in [144000,768000])]
report=[f"callbacks {len(rows)}, marker offsets {marks}, sample or host jumps {len(holes)}, missed render deadlines {len(late)}, extra SCK quiet {len(extras)}",
        str([l for l in lines if l.startswith("jump ")])]
for t,n in extras:
    report.append(f"quiet {t:.6f} frames {n}, nearby discontinuities {[h for h in holes if abs(h[0]-t)<.1]}, nearby late callbacks {[h for h in late if abs(h[0]-t)<.1]}")
(folder/"analysis.txt").write_text("\n".join(report))
print("::notice::",report[0],report[1],report[2:5])

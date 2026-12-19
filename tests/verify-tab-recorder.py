"""Windows integration test. Requires Python Playwright, installed Chromium browser and portable FFmpeg."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import time
import uuid
from playwright.sync_api import sync_playwright

repo=Path(__file__).resolve().parents[1]
tag="FlyPinFixture-"+uuid.uuid4().hex[:12]
out=repo/"artifacts"/"verification"/"tab-recorder"/tag
out.mkdir(parents=True)
browser=sys.argv[1] if len(sys.argv)>1 else "chrome"
app=Path(sys.argv[2]) if len(sys.argv)>2 else repo/"FlyPin.exe"
shutil.copyfile(app,out/"FlyPin.exe")
compiler=Path(os.environ["WINDIR"])/"Microsoft.NET"/"Framework64"/"v4.0.30319"/"csc.exe"
probe=out/"TabRecorderSmoke.exe"
subprocess.run([compiler,"/nologo","/platform:x64","/target:exe","/codepage:65001","/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll","/win32manifest:"+str(repo/"app.manifest"),"/out:"+str(probe),
    repo/"tests"/"TabRecorderSmoke.cs"],check=True)
subprocess.run([probe],check=True)
recorder=out/"env"/"tools"/"recorder.html"
assert recorder.read_bytes()==(repo/"assets"/"recorder.html").read_bytes()
lesson=out/"lesson.html"
lesson.write_text(f"""<!doctype html><title>{tag}</title>
<body style="background:#168453;color:white;font:32px Arial">FlyPin lesson test <span></span>
<script>setInterval(()=>document.querySelector('span').textContent=performance.now().toFixed(),100)</script>""")
print(out,flush=True)
with sync_playwright() as pw:
    # Only select the uniquely named test tab in this disposable browser instance.
    b=pw.chromium.launch(channel=browser,headless=False,args=["--auto-select-tab-capture-source-by-title="+tag,
        "--window-position=0,0","--window-size=1200,850","--use-fake-device-for-media-stream"])
    ctx=b.new_context(accept_downloads=True,permissions=["microphone"])
    source=ctx.new_page()
    source.goto(lesson.as_uri())
    page=ctx.new_page()
    page.set_default_timeout(6500)
    page.on("pageerror",lambda e:print("JS error",e))
    page.goto(recorder.as_uri())
    page.screenshot(path=out/"recorder.png")
    def wait(state):
        try: page.locator("body[data-state='"+state+"']").wait_for()
        except Exception:
            print(page.locator("main").inner_text())
            raise
    page.click("#start")
    wait("recording")
    source.bring_to_front()
    overlay=subprocess.Popen([probe,"overlay"])
    try:
        for _ in range(60):
            if (out/"visible.txt").exists():break
            time.sleep(.1)
        assert (out/"visible.txt").exists()
        time.sleep(.9)
        source.evaluate("document.body.style.background='#1965ce'")
        time.sleep(1)
    finally:
        (out/"stop.txt").touch()
        assert overlay.wait(timeout=6)==0
    page.bring_to_front()
    page.click("#pause")
    wait("paused")
    page.click("#pause")
    wait("recording")
    page.wait_for_timeout(400)
    page.click("#stop")
    wait("done")
    with page.expect_download() as download: page.click("#save")
    video=out/"lesson.webm"
    download.value.save_as(video)
    page.set_viewport_size({"width":390,"height":800})
    assert page.evaluate("document.documentElement.scrollWidth<=innerWidth")
    page.set_viewport_size({"width":1152,"height":780})
    page.check("#mic")
    page.click("#start")
    wait("recording")
    page.wait_for_timeout(1400)
    page.click("#stop")
    wait("done")
    with page.expect_download() as download:page.click("#save")
    audio=out/"voice.webm"
    download.value.save_as(audio)
    # Synthetic tab audio and video for deterministic mixing and end-of-share checks.
    page.check("#audio")
    page.evaluate("""() => {
      navigator.mediaDevices.getDisplayMedia=async()=>{
        const canvas=document.createElement('canvas');
        const ink=canvas.getContext('2d');
        const s=canvas.captureStream(12);
        window.testTrack=s.getVideoTracks()[0];
        testTrack.getSettings=()=>({displaySurface:'browser'});
        window.draw=setInterval(()=>ink.fillRect(1,1,200,100),100);
        const context=window.toneContext=new AudioContext();
        const osc=context.createOscillator(),dest=context.createMediaStreamDestination();
        osc.frequency.value=690;osc.connect(dest);osc.start();
        s.addTrack(dest.stream.getAudioTracks()[0]);
        return s;
      }
    }""")
    page.click("#start")
    wait("recording")
    page.wait_for_timeout(1400)
    page.evaluate("testTrack.dispatchEvent(new Event('ended'));clearInterval(draw);toneContext.close()")
    wait("done")
    with page.expect_download() as download:page.click("#save")
    mix=out/"mix.webm"
    download.value.save_as(mix)
    # Reject a non-tab surface before creating a recorder. No actual desktop requested.
    page.evaluate("""() => {
      navigator.mediaDevices.getDisplayMedia=async()=>{
        const s=document.createElement('canvas').captureStream();
        window.testTrack=s.getVideoTracks()[0];
        testTrack.getSettings=()=>({displaySurface:'monitor'});
        return s;
      };
    }""")
    page.click("#start")
    page.wait_for_function("document.getElementById('hint').textContent.includes('仅支持')")
    assert page.evaluate("testTrack.readyState==='ended'")
    b.close()

def decode(path,*args):
    return subprocess.check_output([repo/"env"/"bin"/"ffmpeg.exe","-v","error","-i",path,*args,"pipe:1"])
raw=decode(video,"-an","-vf","scale=64:36","-pix_fmt","rgb24","-fps_mode","passthrough","-f","rawvideo")
frame=64*36*3
colors=set()
assert len(raw)>=8*frame and len(raw)%frame==0
for pos in range(0,len(raw),frame):
    data=raw[pos:pos+frame]
    for r,g,b in zip(data[::3],data[1::3],data[2::3]):
        assert not (r>190 and g<80 and b>190),"desktop overlay in movie"
    r,g,b=data[frame//2:frame//2+3]
    if g>100 and g>b:colors.add("green")
    if b>150 and b>g:colors.add("blue")
assert len(colors)==2,colors
sound=decode(audio,"-vn","-ar","8000","-ac","1","-f","s16le")
assert len(sound)>8000 and any(sound)
from array import array
from cmath import exp
from math import pi
samples=array('h',decode(mix,"-vn","-ar","8000","-ac","1","-f","s16le"))
assert len(samples)>8000
tone=abs(sum(value*exp(-2j*pi*690*k/8000) for k,value in enumerate(samples)))/len(samples)
assert tone>1000,tone
result=f"PASS {browser}: {len(raw)//frame} decoded frames, both lesson colors, no magenta overlay ({(out/'samples.txt').read_text()} positive hit tests), pause/resume, mock microphone audio, mixed test tone, end-of-share save, non-tab rejection."
print(result)
(out/"result.txt").write_text(result)

"""Real Chrome/Edge entire-screen getDisplayMedia: visible pin must reveal the green window beneath it."""
from pathlib import Path
import os
import shutil
import subprocess
import sys
import time
import uuid
from playwright.sync_api import sync_playwright

repo = Path(__file__).resolve().parents[1]
browser = sys.argv[1] if len(sys.argv)>1 else 'chrome'
scenario = sys.argv[2] if len(sys.argv)>2 else 'pin'
out = repo/'artifacts'/'verification'/'capture-privacy'/(browser+'-'+scenario+'-'+uuid.uuid4().hex[:8])
out.mkdir(parents=True)
shutil.copyfile(repo/'FlyPin.exe',out/'FlyPin.exe')
compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
probe=out/'CapturePrivacySmoke.exe'
subprocess.run([compiler,'/nologo','/platform:x64','/codepage:65001','/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll','/win32manifest:'+str(repo/'app.manifest'),'/out:'+str(probe),
    repo/'tests'/'CapturePrivacySmoke.cs'],check=True)
html=out/'capture.html'
html.write_text('''<!doctype html><button id="start">Start test screen share</button><script>
start.onclick=async()=>{try{
window.stream=await navigator.mediaDevices.getDisplayMedia({video:true,audio:false});
window.video=document.createElement('video');video.muted=true;video.srcObject=stream;await video.play();
window.ready=true;
}catch(e){window.failure=String(e)}};</script>''')
print(out,flush=True)
with sync_playwright() as pw:
    b=pw.chromium.launch(channel=browser,headless=False,args=[
        '--auto-select-screen-capture-source','--enable-usermedia-screen-capturing',
        '--window-position=1000,0','--window-size=800,700'])
    try:
        page=b.new_page(viewport={'width':700,'height':550})
        page.goto(html.as_uri())
        page.click('#start')
        page.wait_for_function('window.ready || window.failure',timeout=12000)
        assert page.evaluate('window.failure || null') is None,page.evaluate('window.failure')
        assert page.evaluate("stream.getVideoTracks()[0].getSettings().displaySurface")=='monitor'
        fixture=subprocess.Popen([probe,str(out),scenario])
        try:
            # Native common dialogs can need several seconds on first COM startup.
            for _ in range(240):
                if (out/'ready.txt').exists(): break
                if fixture.poll() is not None: raise RuntimeError('Native fixture failed: '+str(fixture.returncode))
                time.sleep(.1)
            x,y,w,h=map(int,(out/'ready.txt').read_text().split(','))
            print(page.evaluate('stream.getVideoTracks()[0].getSettings()'), [x,y,w,h], flush=True)
            time.sleep(.7)
            page.keyboard.press('F11')
            time.sleep(.3)
            colors=page.evaluate('''async ([x,y,w,h])=>{
                const c=document.createElement('canvas');c.width=video.videoWidth;c.height=video.videoHeight;
                x=Math.round(x*c.width/w);y=Math.round(y*c.height/h);
                const ctx=c.getContext('2d');let colors=[];
                for(let i=0;i<8;i++){
                    await new Promise(r=>video.requestVideoFrameCallback(r));
                    ctx.drawImage(video,0,0);
                    colors.push([...ctx.getImageData(x,y,1,1).data]);
                }
                const crop=document.createElement('canvas');crop.width=60;crop.height=40;
                crop.getContext('2d').drawImage(c,x-30,y-20,60,40,0,0,60,40);
                window.frame=crop.toDataURL('image/png');return colors;
            }''',[x,y,w,h])
            # Green underlay, rather than magenta pin or a black capture rectangle.
            import base64
            (out/'captured-screen.png').write_bytes(base64.b64decode(page.evaluate('frame').split(',')[1]))
            assert all(abs(r-22)<18 and abs(g-132)<18 and abs(bl-83)<18 for r,g,bl,a in colors),colors
            # Negative control proves that the same browser stream sees this pin
            # when OS capture exclusion is removed, without changing its visibility.
            (out/'control.txt').touch()
            time.sleep(.5)
            control=page.evaluate('''async ([x,y,w,h])=>{
                await new Promise(r=>video.requestVideoFrameCallback(r));
                const c=document.createElement('canvas');c.width=video.videoWidth;c.height=video.videoHeight;
                const ctx=c.getContext('2d');ctx.drawImage(video,0,0);
                return [...ctx.getImageData(Math.round(x*c.width/w),Math.round(y*c.height/h),1,1).data];
            }''',[x,y,w,h])
            assert control[0]>200 and control[1]<40 and control[2]>200,control
        finally:
            (out/'stop.txt').touch()
            assert fixture.wait(timeout=8)==0
        page.evaluate('stream.getTracks().forEach(t=>t.stop())')
        result=f'PASS {browser} {scenario}: real entire-screen browser stream with F11 fullscreen, 8 green underlay samples {colors}, magenta negative control {control}; '+(out/'native.txt').read_text()
        (out/'result.txt').write_text(result)
        print(result)
    finally:
        b.close()

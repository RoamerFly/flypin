"""Exercise the real AppKit language dialog and system say; report signal, not listening quality."""
from array import array
import os
from pathlib import Path
import platform
import re
import subprocess as sp
import sys
import traceback
import wave

env=os.environ
if not __debug__ or sys.platform!="darwin" or os.getuid()==0:
    raise SystemExit("Hosted unprivileged Mac runner with assertions required")
assert env.get("GITHUB_ACTIONS")=="true" and env.get("RUNNER_ENVIRONMENT")=="github-hosted"
assert env.get("RUNNER_OS")=="macOS" and env["RID"]=={"arm64":"osx-arm64","x86_64":"osx-x64"}[platform.machine()]
assert sp.check_output(["/usr/sbin/sysctl","-in","sysctl.proc_translated"],text=True).strip()!="1"
workspace=Path(env["GITHUB_WORKSPACE"]).resolve(strict=True)
assert workspace==Path.cwd()
app=workspace/"artifacts/checks/bin/FlyPin.Save/release/FlyPin.Save.dll"
out=workspace/"artifacts/parity"/env["RID"]/"mac-voice"
assert app.is_file() and not out.exists() and not out.is_symlink()
out.mkdir(parents=True)
cases=["english","chinese","play-en","play-zh","stop","close","missing"]
requested=env.get("VOICE_CASES",",".join(cases)).split(",")
assert requested and set(requested)<=set(cases) and len(requested)==len(set(requested))
inventory=sp.check_output(["/usr/bin/say","-v","?"],timeout=15,text=True)
known=re.findall(r"^(.+?)[ \t]+([a-z]{2,3})[_-]([A-Z]{2})[ \t]+#",inventory,re.MULTILINE)
assert known,"No recognizable native voices"
print("::notice title=Mac F08-08 inventory::"+", ".join(
    locale+"="+str(sum(lang+"-"+country==locale for _,lang,country in known)) for locale in ("en-US","zh-CN","ja-JP")))


def measure(root):
    src=root/"sample.aiff"
    wav=root/"sample.wav"
    assert src.is_file() and not src.is_symlink() and not wav.exists()
    with src.open("rb") as handle:
        header=handle.read(12)
    assert header[:4]==b"FORM" and header[8:] in (b"AIFF",b"AIFC"),header
    sp.run(["/usr/bin/afconvert","-f","WAVE","-d","LEI16@22050","-c","1",src,wav],check=True,timeout=12)
    with wave.open(str(wav),"rb") as file:
        assert (file.getframerate(),file.getnchannels(),file.getsampwidth())==(22050,1,2)
        samples=array("h",file.readframes(file.getnframes()))
    active=[i for i,value in enumerate(samples) if abs(value)>300]
    assert len(active)>3000 and active[-1]-active[0]>22050,"Missing sustained signal"
    print(f"::notice title=Mac F08-08 signal::{root.name} AIFF seconds={len(samples)/22050:.3f} "
          f"active={len(active)} peak={max(map(abs,samples))} no listening claim")


def exercise(case):
    root=out/case
    assert not root.exists() and not root.is_symlink()
    child=dict(env,FLYPIN_CHECK_INCREMENT="voice-mac",FLYPIN_SPEECH_CASE=case)
    with (out/(case+".log")).open("x") as log:
        result=sp.run(["dotnet",app,root],env=child,stdin=sp.DEVNULL,stdout=log,stderr=sp.STDOUT,timeout=46)
    checks=(root/"checks.txt").read_text().splitlines() if (root/"checks.txt").is_file() else []
    print(f"::notice title=Mac F08-08 {case}::"+" / ".join(checks)[:900])
    assert result.returncode==0 and checks[-1:]==["PASS"],f"{case} exit={result.returncode}"
    if case=="missing":
        assert not (root/"selected.txt").exists() and not (root/"sample.aiff").exists()
        return
    name=(root/"selected.txt").read_text()
    expected="zh-CN" if case in ("chinese","play-zh","close") else "en-US"
    assert any(voice.strip()==name and lang+"-"+country==expected for voice,lang,country in known),(name,expected)
    if case in ("english","chinese"):
        measure(root)
    else:
        assert not (root/"sample.aiff").exists()


failures=[]
for case in requested:
    try:
        exercise(case)
    except Exception:
        failures.append(case)
        details=traceback.format_exc()[-450:]
        for path in (out/case/"error.txt",out/(case+".log")):
            if path.is_file():
                details+=" "+path.read_text(errors="replace")[:460]
        print(f"::error title=Mac F08-08 {case}::"+" ".join(details.split()))
assert not failures,failures

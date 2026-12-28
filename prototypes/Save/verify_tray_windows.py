"""Windows 11 interactive tray test. Use an idle, unlocked desktop with one display.
Opens a temporary editor and its notification menu. Never saves the display or
changes the clipboard. Inputs are scoped to the test windows and tray icon.
"""
import json
import os
import shutil
from xml.etree import ElementTree as ET
import subprocess as sp
import tempfile
from pathlib import Path
import sys
from PIL import Image

if os.name != "nt" or not __debug__:
    sys.exit("Run Windows Python with assertions enabled")
with tempfile.TemporaryDirectory(prefix="FlyPin-tray-") as tmp:
    app=Path(tmp)/"便携 测试"
    shutil.copytree(sys.argv[1],app,ignore=shutil.ignore_patterns("env"))
    shutil.copytree(Path(sys.argv[1])/"env/recorder",app/"env/recorder")
    (app/"env/bin").mkdir()
    shutil.copy2(shutil.which("ffmpeg"),app/"env/bin/ffmpeg.exe")
    (app/"env/data").mkdir()
    folder=Path(tmp)/"录屏 恢复"
    session=folder/(".FlyPin-"+"d"*32)
    session.mkdir(parents=True)
    damaged=session/"clip-000000-0000000001.mkv"
    damaged.write_bytes(b"incomplete")
    settings=ET.Element("ImageSaveHistory")
    ET.SubElement(settings,"LastFolder").text=str(folder)
    ET.ElementTree(settings).write(app/"env/data/image-save.xml",encoding="utf-8")
    Image.new("RGB",(184,112),"teal").save(app/"测试.png")
    store=app/"env/data/pin-prototype"
    store.mkdir()
    source=app/"末图 #2%.PNG"
    Image.new("RGBA",(138,94),(0,255,0,128)).save(source)
    bad=app/"坏图.png"
    bad.write_bytes(b"not an image")
    paths=[app/"测试.png",bad,folder,app/"已删除.png",app/"env/data/image-save.xml",source]
    record=store/("a"*32+".files")
    record.write_text(json.dumps(list(map(str,paths))),encoding="utf-8")
    record.with_suffix(".json").write_text(json.dumps(dict(X=80,Y=100,Scale=1,Selected=5)),encoding="utf-8")
    for key,value in (("b","文字贴图回归 & Notes"),("c","#0f08"),("d","x"*12001)):
        text=store/(key*32+".text")
        text.write_text(value,encoding="utf-8")
        text.with_suffix(".json").write_text(json.dumps(dict(X=590,Y=100,Scale=1)),encoding="utf-8")
    animation=store/("e"*32+".gif")
    frames=[Image.new("RGB",(152,96),color) for color in ("red","lime","blue")]
    frames[0].save(animation,save_all=True,append_images=frames[1:],duration=350,loop=0)
    animation.with_suffix(".json").write_text(json.dumps(dict(X=220,Y=520,Scale=1,PausedFrame=1)),encoding="utf-8")
    sp.run(["pwsh","-NoProfile","-NonInteractive","-File",Path(__file__).with_name("tray_windows.ps1").resolve(),app],
           cwd=app,check=True,timeout=90)
    assert not record.exists() and not record.with_suffix(".json").exists()
    assert list(store.glob("*.text"))==[text] and text.read_text()=="x"*12001
    print("PASS valid text records removed, rejected record unchanged")
    assert not any(animation.with_suffix(ext).exists() for ext in (".gif",".png",".json"))
    print("PASS frozen pin metadata removed")
    assert source.is_file() and bad.read_bytes()==b"not an image"
    print("PASS file card metadata removed without touching originals")
    assert damaged.read_bytes()==b"incomplete" and list(folder.iterdir())==[session]
    print("PASS damage fixture unchanged")

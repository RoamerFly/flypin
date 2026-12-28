"""Check portable favorite paths and the real desktop shortcut on private X11."""
from pathlib import Path
import subprocess as sp
import xml.etree.ElementTree as ET

from PIL import Image
import office_x11 as ui


home = ui.launch()
desktop = home/"Desktop"
desktop.mkdir()
(home/"config").mkdir(exist_ok=True)
(home/"config/user-dirs.dirs").write_text('XDG_DESKTOP_DIR="$HOME/Desktop"\n')
app = Path.cwd()
sample = home/"source.png"
Image.new("RGB",(94,36),"orange").save(sample)


def history():
    xml = ET.parse(app/"env/data/image-save.xml")
    return (xml.findtext("LastFolder"),[p.text for p in xml.findall("Favorites/string")],
            [p.text for p in xml.findall("Recent/string")])


def keys(*names):
    sp.run(["xdotool","key","--delay","85",*names],check=True,timeout=5)
    ui.flush(.3)


for stage in range(5):
    if stage==4:
        original_app = app
        app = app.rename(home/"移动后的 FlyPin")
        data = app/"env/data"
    if stage==3:
        data = app/"env/data"
        (data/"输出 测试").mkdir()
        (data/"收藏").mkdir()
        config = data/"image-save.xml"
        config.write_text(r"""<ImageSaveHistory><LastFolder>env/data/输出 测试</LastFolder>
            <LastFormat>.jpg</LastFormat><Favorites><string>env\data\收藏</string></Favorites></ImageSaveHistory>""")
        original = config.read_bytes()
    with sp.Popen([app/"FlyPin.Save",sample],cwd=home) as process:
        try:
            editor,w,h,x,y = ui.window("保存图片")
            ui.flush(.8)
            sp.run(["xdotool","windowfocus",str(editor)],check=True)

            def click(right,top=160):
                ui.click(x+w-right,y+top)
                ui.flush(.3)

            def check(path):
                click(240,115)
                keys("ctrl+a","ctrl+c")
                actual = sp.check_output(["xclip","-selection","clipboard","-o"],timeout=3).decode()
                print(stage,path,actual,history())
                assert actual==str(path)

            if stage==0:
                check(app)
                click(135)
                check(desktop)
                click(60)
                print(history())
                assert history()==(str(app),[str(desktop)],[])
            elif stage==1:
                check(app)
                click(210)
                keys("Down","Return")
                check(desktop)
                click(150,h-44)
                saved, = desktop.glob("FlyPin_*.png")
                with Image.open(saved) as img:
                    assert img.size==(94,36)
                assert history()==(str(desktop),[str(desktop)],[str(desktop)])
                click(60)
                assert history()==(str(desktop),[],[str(desktop)])
            elif stage==2:
                check(desktop)
                keys("BackSpace")
                click(60)
                assert history()==(str(desktop),[],[str(desktop)])
                click(210)
                keys("Down","Return")
                check(desktop)
                print("PASS desktop add restart choose save remove restart invalid recent")
            elif stage==3:
                check(data/"输出 测试")
                click(210)
                keys("Down","Return")
                check(data/"收藏")
                assert config.read_bytes()==original
                click(150,h-44)
                saved, = (data/"收藏").glob("FlyPin_*.jpg")
                with Image.open(saved) as image:
                    assert image.format=="JPEG" and image.size==(94,36)
                assert history()[1]==[r"env\data\收藏"]
                click(60)
                assert history()[1]==[]
                print("PASS portable relative history, untouched until save, JPEG and unpin")
                assert history()==("env/data/收藏",[],["env/data/收藏"])
            else:
                check(data/"收藏")
                click(60)
                click(150,h-44)
                assert history()==("env/data/收藏",["env/data/收藏"],["env/data/收藏"])
                outputs = list((data/"收藏").glob("FlyPin_*.jpg"))
                assert len(outputs)==2 and not original_app.exists()
                for saved in outputs:
                    with Image.open(saved) as image:
                        image.load()
                        assert image.format=="JPEG" and image.size==(94,36)
                print("PASS moved application, recalled path, JPEG format and favorite after restart")
        finally:
            process.terminate()

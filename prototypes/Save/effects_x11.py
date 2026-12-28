"""Check each rendered clipboard result against an independent image transform."""
from io import BytesIO
import shutil
import subprocess as sp

from PIL import Image, ImageOps
from file_card_x11 import key
import office_x11 as ui


def read(pin):
    key(pin,"ctrl+c")
    png = sp.check_output(["xclip","-selection","clipboard","-t","image/png","-o"],timeout=5)
    with Image.open(BytesIO(png)) as img:
        return img.convert("RGBA")


def exact(pin,expected):
    actual = read(pin)
    assert actual.size==expected.size,(actual.size,expected.size)
    assert actual.tobytes()==expected.tobytes(),(actual.getpixel((7,7)),expected.getpixel((7,7)))


def check(home,click):
    original = Image.new("RGBA",(137,92),(255,0,0,255))
    original.paste((0,255,0,128),(29,11,90,60))
    original.paste((0,0,0,0),(88,29,118,81))
    original.paste((9,53,247,255),(19,64,64,89))
    path = home/"图像处理.png"
    original.save(path)
    sp.run(["xclip","-selection","clipboard","-t","image/png","-i",str(path)],check=True)
    click("贴出剪贴板内容")
    pin,*_ = ui.window("FlyPin 贴图")
    exact(pin,original)
    ops = [Image.Transpose.ROTATE_270,Image.Transpose.ROTATE_90,
           Image.Transpose.FLIP_LEFT_RIGHT,Image.Transpose.FLIP_TOP_BOTTOM]
    expected = original
    for n in (1,3,1,4,2,3):
        key(pin,str(n))
        expected = expected.transpose(ops[n-1])
        exact(pin,expected)
    print("PASS sequential rotations and flips including transparent pixels")
    key(pin,"0")
    exact(pin,original)
    key(pin,"5","6","7")
    gray = read(pin)
    assert gray.getchannel("A").tobytes()==original.getchannel("A").tobytes()
    for point in [(7,7),(35,23),(42,70)]:
        r,g,b,_ = original.getpixel(point)
        target = min(255,round(255-(.299*r+.587*g+.114*b)+25.5))
        actual = gray.getpixel(point)
        assert actual[0]==actual[1]==actual[2] and abs(actual[0]-target)<=2,(point,actual,target)
    key(pin,"8")
    assert abs(read(pin).getpixel((7,7))[0]-179)<=1
    key(pin,"0","1","3","6","ctrl+s")
    expected = original.transpose(ops[0]).transpose(ops[2])
    inverted = ImageOps.invert(expected.convert("RGB")).convert("RGBA")
    inverted.putalpha(expected.getchannel("A"))
    inverted.paste((0,0,0,0),mask=expected.getchannel("A").point(lambda a:255 if a==0 else 0))
    exact(pin,inverted)
    print("PASS composed luminance, inverse, brightness and alpha")
    return original,inverted


def restore(state):
    original,expected = state
    pin,w,h,x,y = ui.window("FlyPin 贴图")
    assert (w,h)==(expected.width+2,expected.height+2),(w,h)
    exact(pin,expected)
    if shutil.which("ffmpeg"):
        sample = ui.grab_area(x+6,y+6,8,8)
        assert sample.getpixel((2,2))==expected.getpixel((7,7))[:3]
    key(pin,"0")
    exact(pin,original)
    key(pin,"Escape")
    print("PASS pin effect restart, oriented geometry, rendered color and lossless reset")

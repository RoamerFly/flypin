"""Render a private local scroll fixture with the browser's native scrolling."""
from io import BytesIO
from pathlib import Path
import argparse
from PIL import Image
from playwright.sync_api import sync_playwright

HTML = """
<style>
* {margin:0;padding:0}
body {overflow:hidden}
#viewport {overflow:auto;width:330px;height:194px;scrollbar-width:none}
#viewport::-webkit-scrollbar {display:none}
header,footer {position:sticky;background:#123456;color:white;font:14px/20px sans-serif}
header {top:0;height:20px}
footer {bottom:0;height:18px;line-height:18px;overflow:hidden}
canvas {display:block}
</style>
<div id="viewport"><header>FlyPin / Height profile</header>
<canvas width="330" height="620"></canvas><footer>Station A</footer></div>
<script>
const ctx = document.querySelector("canvas").getContext("2d");
for (let i=0; i<620; i++){
    ctx.fillStyle = 'rgb(' + (i*17%251) + ',' + (i*13%241) + ',110)';
    ctx.fillRect(0,i,330,1);
}
ctx.fillStyle = "white";
ctx.font = "bold 16px sans-serif";
for (let i=20; i<620; i+=30) ctx.fillText("Sample " + i, 25, i);
</script>"""


HORIZONTAL = """
<style>
#viewport {display:flex;width:194px;height:330px}
#viewport > * {flex:none}
header,footer {height:330px;overflow:hidden;writing-mode:vertical-rl}
header {left:0;width:20px}
footer {right:0;width:18px}
</style>
<script>
const canvas = document.querySelector("canvas");
const copy = document.createElement("canvas");
copy.width=330; copy.height=620;
copy.getContext("2d").drawImage(canvas,0,0);
canvas.width=620; canvas.height=330;
ctx.translate(0,330);
ctx.rotate(-Math.PI/2);
ctx.drawImage(copy,0,0);
</script>"""


def snap(page, out, name, horizontal):
    with Image.open(BytesIO(page.screenshot())) as png:
        image = png.convert("RGBA")
        image.save(out / (name + ".png"))
        if horizontal:
            image = image.transpose(Image.Transpose.ROTATE_270)
        (out / (name + ".rgba")).write_bytes(image.tobytes())


def generate(out, channel):
    out.mkdir(exist_ok=False, parents=True)
    with sync_playwright() as driver:
        with driver.chromium.launch(channel=channel) as browser:
            for horizontal in (False, True):
                folder = out / ("horizontal" if horizontal else "vertical")
                folder.mkdir()
                def size(length):
                    return {"width": length, "height": 330} if horizontal else {"width": 330, "height": length}

                page = browser.new_page(viewport=size(194))
                page.set_content(HTML + (HORIZONTAL if horizontal else ""))
                element = page.locator("#viewport")
                axis = "scrollLeft" if horizontal else "scrollTop"
                for offset in (0, 93, 186, 279, 372, 464):
                    element.evaluate(f"(v, value) => v.{axis} = value", offset)
                    page.evaluate("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(r)))")
                    assert element.evaluate(f"v => v.{axis}") == offset
                    snap(page, folder, str(offset), horizontal)
                page.set_viewport_size(size(658))
                dimension = "width" if horizontal else "height"
                element.evaluate(f"v => v.style.{dimension} = '658px'")
                assert element.evaluate(f"v => v.{axis}") == 0
                assert element.evaluate(f"v => v.scroll{dimension.title()}") == 658
                snap(page, folder, "reference", horizontal)
                print(channel, browser.version, folder.name, "six frames and expanded reference")
                page.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("out", type=Path)
    parser.add_argument("--channel", default="msedge")
    args = parser.parse_args()
    generate(args.out, args.channel)

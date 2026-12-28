"""Desktop and shared MIME entries for Linux package staging trees only."""
from pathlib import Path

MIME_TYPES = (
    "application/x-flypin", "image/png", "image/jpeg", "image/webp", "image/bmp",
    "image/gif", "image/tiff", "image/vnd.microsoft.icon", "image/x-icon", "video/mp4", "video/webm",
)

DESKTOP = """[Desktop Entry]
Type=Application
Name=FlyPin
Comment=Capture, annotate and pin screenshots
Comment[zh_CN]=截图、标注、贴图与录屏
Exec={command} %F
Icon=flypin
Terminal=false
Categories=Graphics;Photography;
MimeType={types};
"""

# FlyPin records are ZIP containers. Match only the dedicated extension, not
# arbitrary archives. The desktop entry never sets a default application.
MIME_XML = """<?xml version="1.0" encoding="UTF-8"?>
<mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
  <mime-type type="application/x-flypin">
    <comment>FlyPin screenshot</comment>
    <comment xml:lang="zh_CN">FlyPin 截图记录</comment>
    <sub-class-of type="application/zip"/>
    <glob pattern="*.flypin"/>
    <icon name="flypin"/>
    <generic-icon name="image-x-generic"/>
  </mime-type>
</mime-info>
"""


def write_desktop(root: Path, *, appimage=False):
    command = "FlyPin.Save" if appimage else "/usr/bin/flypin"
    entry = DESKTOP.format(command=command, types=";".join(MIME_TYPES))
    documents = {"usr/share/applications/flypin.desktop": entry, "usr/share/mime/packages/flypin.xml": MIME_XML}
    if appimage:
        # AppImage integration tools read the top-level entry and substitute
        # the actual image path. Do not register its transient mount point.
        documents["flypin.desktop"] = entry
    for name, content in documents.items():
        path = root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("x", encoding="utf-8", newline="\n") as output:
            output.write(content)

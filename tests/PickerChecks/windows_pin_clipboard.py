"""F04-29. Run after other clipboard tests, only on a disposable hosted Windows VM.

Publish FlyPin.Save with DesktopCase.targets and FlyPinCase=PinClipboardWinCase
into RUNNER_TEMP/flypin-pin-publish. Requires Pillow. No desktop capture or
keyboard injection. Only checks.txt is intended for uploading.
"""

import ctypes as c
from ctypes import wintypes as w
import io
import os
from pathlib import Path
import struct
import subprocess
import sys
import time


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


require(sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
        and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
        and os.getenv("GITHUB_RUN_ID", "").isdigit(), "Only hosted Windows Actions VMs are supported")
from PIL import Image

base = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
exe = base / "flypin-pin-publish" / "FlyPin.Save.exe"
require(exe.resolve(strict=True) == exe and not (exe.parent / "env").exists(), "Expected fresh isolated publish")
session = base / "flypin-pin-session"
session.mkdir()
inputs = session / "inputs"
inputs.mkdir()
proof = base / "flypin-pin-proof"
proof.mkdir()

u = c.WinDLL("user32", use_last_error=True)
k = c.WinDLL("kernel32", use_last_error=True)
u.GetClipboardOwner.restype = u.CreateWindowExW.restype = u.SetClipboardData.restype = w.HANDLE
u.GetClipboardSequenceNumber.restype = w.DWORD
u.CreateWindowExW.argtypes = (w.DWORD, w.LPCWSTR, w.LPCWSTR, w.DWORD, c.c_int, c.c_int, c.c_int,
                              c.c_int, w.HWND, w.HMENU, w.HINSTANCE, w.LPVOID)
k.GlobalAlloc.argtypes = (w.UINT, c.c_size_t)
k.GlobalAlloc.restype = k.GlobalLock.restype = w.HANDLE


def note(line):
    with (proof / "checks.txt").open("a", encoding="utf-8") as report:
        report.write(line + "\n")
    print(line, flush=True)


def put(fmt, data):
    # On success, ownership of the moveable block passes to the system.
    block = k.GlobalAlloc(2, len(data))
    require(block, "GlobalAlloc failed")
    try:
        dest = k.GlobalLock(w.HANDLE(block))
        require(dest, "GlobalLock failed")
        try:
            c.memmove(dest, data, len(data))
        finally:
            k.GlobalUnlock(w.HANDLE(block))
        require(u.SetClipboardData(fmt, w.HANDLE(block)), "Cannot publish test format")
    except BaseException:
        k.GlobalFree(w.HANDLE(block))
        raise


def publish(hwnd, formats):
    deadline = time.monotonic() + 2
    while not u.OpenClipboard(w.HWND(hwnd)):
        require(time.monotonic() < deadline, "Clipboard remained busy")
        time.sleep(.02)
    try:
        require(u.EmptyClipboard(), "Cannot reset hosted test clipboard")
        for fmt, content in formats:
            put(fmt, content)
    finally:
        require(u.CloseClipboard(), "Cannot close hosted test clipboard")
    require(u.GetClipboardOwner() == hwnd, "Hosted clipboard changed hands")
    return u.GetClipboardSequenceNumber()


def png_bytes(image):
    data = io.BytesIO()
    image.save(data, format="PNG")
    return data.getvalue()


def dibv5(image):
    # Positive height is bottom-up. The semitransparent sample is black, so
    # there is no ambiguity between straight and premultiplied components.
    data = image.tobytes("raw", "BGRA", 0, -1)
    head = bytearray(124)
    struct.pack_into("<IiiHHII", head, 0, 124, image.width, image.height, 1, 32, 3, len(data))
    struct.pack_into("<IIIII", head, 40, 0xff0000, 0xff00, 0xff, 0xff000000, 0x73524742)
    struct.pack_into("<I", head, 108, 4)
    return bytes(head) + data


def fixtures():
    png = u.RegisterClipboardFormatW("PNG")
    require(png, "Cannot register PNG clipboard format")
    image = Image.new("RGBA", (130, 90), (16, 112, 192, 255))
    image.putpixel((0, 0), (0, 0, 0, 0))
    image.putpixel((70, 55), (0, 0, 0, 128))
    photo = inputs / "半透明 样图.png"
    photo.write_bytes(png_bytes(image))
    text = inputs / "说明.txt"
    text.write_text("FlyPin", encoding="utf-8")
    folder = inputs / "样例 目录"
    folder.mkdir()

    def words(value):
        return 13, (value + "\0").encode("utf-16-le")  # CF_UNICODETEXT

    def files(*paths):
        paths = "\0".join(map(str, paths)) + "\0\0"
        return 15, struct.pack("<IiiII", 20, 0, 0, 0, 1) + paths.encode("utf-16-le")  # CF_HDROP

    fallback = words("低优先级文字")
    # A file manager may offer the same list as text and a smaller preview.
    # Put those first so choosing the first advertised format cannot pass.
    thumbnail = (png, png_bytes(image.resize((26, 18))))
    return {
        "alpha": [fallback, (png, png_bytes(image)), (17, dibv5(image))],
        "file": [fallback, thumbnail, files(photo)],
        "multi": [fallback, thumbnail, files(photo, text)],
        "folder": [fallback, thumbnail, files(folder)],
        "text": [words("FlyPin 清单\r\n第二行")],
        "color": [words("#147FC2")],
    }


def run(hwnd, name, formats):
    target = session / name
    env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC", "GITHUB_RUN_ID",
                                             "GITHUB_ACTIONS", "RUNNER_OS", "RUNNER_ENVIRONMENT") if key in os.environ}
    sequence = publish(hwnd, formats)
    env.update(RUNNER_TEMP=str(base), TEMP=str(session), TMP=str(session), USERPROFILE=str(session),
               LOCALAPPDATA=str(session), APPDATA=str(session), PATH=str(Path(env["SystemRoot"]) / "System32"),
               DOTNET_EnableDiagnostics="0", FLYPIN_TEST_OWNER_PID=str(os.getpid()), FLYPIN_TEST_SEQUENCE=str(sequence))
    with subprocess.Popen([str(exe), str(target)], cwd=exe.parent, env=env, stdin=subprocess.DEVNULL,
                          stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as reader:
        try:
            deadline = time.monotonic() + 32
            msg = w.MSG()
            while reader.poll() is None:
                while u.PeekMessageW(c.byref(msg), None, 0, 0, 1):
                    u.TranslateMessage(c.byref(msg))
                    u.DispatchMessageW(c.byref(msg))
                require(time.monotonic() < deadline, "Clipboard reader timed out")
                time.sleep(.02)
        finally:
            if reader.poll() is None:
                reader.kill()
    require(u.GetClipboardOwner() == hwnd and u.GetClipboardSequenceNumber() == sequence,
            "Hosted clipboard changed during read")
    report = target / "result.txt"
    require(report.is_file(), f"No reader report, exit {reader.returncode}")
    result = report.read_text(encoding="utf-8")
    require(reader.returncode == 0 and result.startswith(f"PASS F04-29 {name} "),
            f"Reader exit {reader.returncode} " + result.splitlines()[0][:240])
    note(result)


def main():
    cases = fixtures()
    selected = sys.argv[1:] or list(cases)
    require(set(selected) <= cases.keys() and len(set(selected)) == len(selected), "Unknown or duplicate input")
    # A message-only STATIC window owns immediate, synthetic HGLOBAL data.
    hwnd = u.CreateWindowExW(0, "STATIC", "FlyPin clipboard fixture", 0, 0, 0, 0, 0,
                             w.HWND(-3), None, None, None)
    require(hwnd, "Cannot create clipboard owner")
    failures = []
    try:
        for name in selected:
            try:
                run(hwnd, name, cases[name])
            except Exception as error:
                failures.append(name)
                note(f"FAIL {name} {error}")
            if u.GetClipboardOwner() != hwnd:
                raise RuntimeError("Unexpected clipboard owner, no more test writes")
    finally:
        u.DestroyWindow(w.HWND(hwnd))
    require(not failures, "Failed clipboard routes " + ", ".join(failures))
    note(f"PASS F04-29 {len(selected)}/{len(selected)} hosted Windows external inputs")


if __name__ == "__main__":
    main()

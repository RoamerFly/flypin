"""External Edge document for the two Windows Actions question/focus checks.

The only page telemetry is its unique window title. No web server, browser
automation protocol, shared profile or persistent browser preferences.
"""
from contextlib import contextmanager
import ctypes as c
from ctypes import wintypes as w
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import uuid


def _require(ok, message):
    if not ok:
        raise RuntimeError(message)


def _hosted():
    _require(sys.platform == "win32" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
             and os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_OS") == "Windows"
             and os.getenv("GITHUB_RUN_ID", "").isdigit(), "Only hosted Windows Actions VMs are supported")


_hosted()
_u, _k = (c.WinDLL(name, use_last_error=True) for name in ("user32", "kernel32"))
_ptr = c.c_void_p
for _fn in (_u.GetForegroundWindow, _u.GetShellWindow, _u.GetThreadDesktop, _u.OpenInputDesktop,
            _u.GetProcessWindowStation, _u.GetAncestor, _u.WindowFromPoint, _u.SetThreadDpiAwarenessContext,
            _k.CreateJobObjectW):
    _fn.restype = _ptr
_u.WindowFromPoint.argtypes = (w.POINT,)
_u.GetAsyncKeyState.restype = c.c_short
_enum = c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)


def _desktop():
    def name(handle):
        result, count = c.create_unicode_buffer(128), w.DWORD()
        _require(handle and _u.GetUserObjectInformationW(_ptr(handle), 2, result, c.sizeof(result),
                                                         c.byref(count)), "Cannot query desktop")
        return result.value.lower()

    _hosted()
    active = _u.OpenInputDesktop(0, False, 1)
    _require(active, "No unlocked desktop")
    try:
        _require(name(active) == name(_u.GetThreadDesktop(_k.GetCurrentThreadId())) == "default"
                 and name(_u.GetProcessWindowStation()) == "winsta0" and _u.GetShellWindow()
                 and _u.GetSystemMetrics(80) == 1, "Expected one monitor on unlocked WinSta0/Default")
    finally:
        _u.CloseDesktop(_ptr(active))


def _wait(condition, step, seconds=8):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        message = w.MSG()
        while _u.PeekMessageW(c.byref(message), None, 0, 0, 1):
            _u.TranslateMessage(c.byref(message))
            _u.DispatchMessageW(c.byref(message))
        result = condition()
        if result:
            return result
        time.sleep(.035)
    raise RuntimeError("Timed out waiting for Edge " + step)


# Win32 job membership is established before the browser can start children.
# On timeout or a failed assertion the private job also closes any helpers.
class _BasicLimits(c.Structure):
    _fields_ = [("process_time", c.c_longlong), ("job_time", c.c_longlong), ("flags", w.DWORD),
                ("min_working_set", c.c_size_t), ("max_working_set", c.c_size_t),
                ("active_limit", w.DWORD), ("affinity", c.c_size_t),
                ("priority", w.DWORD), ("scheduling", w.DWORD)]


class _Limits(c.Structure):
    _fields_ = [("basic", _BasicLimits), ("io", c.c_ulonglong * 6), ("memory", c.c_size_t * 4)]


class _Members(c.Structure):
    _fields_ = [("total", w.DWORD), ("listed", w.DWORD), ("pids", c.c_size_t * 128)]


class _Start(c.Structure):
    _fields_ = [("size", w.DWORD), ("strings", _ptr * 3), ("options", w.DWORD * 8),
                ("show", w.WORD), ("reserved", w.WORD), ("handles", _ptr * 4)]


class _Process(c.Structure):
    _fields_ = [("process", _ptr), ("thread", _ptr), ("pid", w.DWORD), ("tid", w.DWORD)]


def _members(job):
    data = _Members()
    _require(_k.QueryInformationJobObject(job, 3, c.byref(data), c.sizeof(data), None)
             and data.total == data.listed <= 128, "Cannot confirm Edge process membership")
    return set(data.pids[:data.listed])


def _start(job, directory, document):
    limits = _Limits()
    limits.basic.flags = 0x2000  # JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not _k.SetInformationJobObject(job, 9, c.byref(limits), c.sizeof(limits)):
        raise c.WinError(c.get_last_error())
    paths = [Path(os.environ[key]) / "Microsoft/Edge/Application/msedge.exe"
             for key in ("ProgramFiles(x86)", "ProgramFiles") if key in os.environ]
    exe = next((path for path in paths if path.is_file()), None)
    _require(exe is not None, "Microsoft Edge is not installed on this runner")
    profile = directory / "profile"
    profile.mkdir()
    args = [str(exe), "--user-data-dir=" + str(profile), "--no-first-run", "--no-default-browser-check",
            "--disable-background-networking", "--disable-component-update", "--disable-sync",
            "--disable-default-apps", "--disable-extensions", "--no-proxy-server",
            "--host-resolver-rules=MAP * ~NOTFOUND", "--start-maximized", "--new-window", document.as_uri()]
    # Pass only desktop/runtime variables to Edge, excluding workflow secrets.
    env = {key: os.environ[key] for key in ("SystemRoot", "WINDIR", "SystemDrive", "COMSPEC", "PATH",
           "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData", "LOCALAPPDATA", "APPDATA",
           "USERPROFILE", "USERNAME", "USERDOMAIN", "PROCESSOR_ARCHITECTURE") if key in os.environ}
    env.update(TEMP=str(directory), TMP=str(directory))
    block = c.create_unicode_buffer("".join(f"{key}={env[key]}\0" for key in sorted(env, key=str.upper)))
    command = c.create_unicode_buffer(subprocess.list2cmdline(args))
    startup, child = _Start(c.sizeof(_Start)), _Process()
    # CREATE_UNICODE_ENVIRONMENT | CREATE_SUSPENDED. No inherited handles.
    if not _k.CreateProcessW(str(exe), command, None, None, False, 0x404, block, str(directory),
                            c.byref(startup), c.byref(child)):
        raise c.WinError(c.get_last_error())
    try:
        if not _k.AssignProcessToJobObject(job, _ptr(child.process)):
            error = c.get_last_error()
            _k.TerminateProcess(_ptr(child.process), 1)  # still suspended, never joined our job
            raise c.WinError(error)
        if _k.ResumeThread(_ptr(child.thread)) == -1:
            raise c.WinError(c.get_last_error())
    finally:
        _k.CloseHandle(_ptr(child.thread))
        _k.CloseHandle(_ptr(child.process))


_HTML = """<!doctype html>
<html lang="en"><head><meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline';
  script-src 'unsafe-inline'; connect-src 'none'; base-uri 'none'; form-action 'none'">
<style>
html { scroll-behavior: auto; background: #f2efe7; }
body { margin: 0; font: 20px 'Segoe UI', sans-serif; color: #18374b; }
header { background: #18374b; color: #faf5e6; padding: 22px 8vw; font-size: 30px; }
section { margin: 26px 7vw; padding: 22px; height: 240px; border-left: 16px solid #127161;
          background: linear-gradient(118deg,#c9e4dc 0 45%,#468eb4 45% 72%,#e8a535 72%); }
section:nth-child(even) { background: linear-gradient(62deg,#f1be77 0 34%,#bc6244 34% 55%,#efd6c0 55%);
                          border-color: #18374b; }
</style></head>
<body><header>Field notebook</header>
<script>
for (let i=1; i<=36; i++) {
    const page = document.createElement("section");
    page.textContent = "Observation " + i;
    document.body.append(page);
}
let enter = 0, esc = 0;
function report() {
    document.title = "__MARKER__ y=" + Math.round(scrollY) + " enter=" + enter + " esc=" + esc + ".";
}
window.addEventListener("scroll", report, {passive:true});
window.addEventListener("keydown", event => {
    if (event.key === "Enter") enter++;
    else if (event.key === "Escape") esc++;
    else return;
    report();
});
report();
</script></body></html>"""


def _pid(hwnd):
    pid = w.DWORD()
    _u.GetWindowThreadProcessId(_ptr(hwnd), c.byref(pid))
    return pid.value


class _EdgePage:
    def __init__(self, job, marker):
        self._job = job
        self._pattern = re.compile(re.escape(marker) + r" y=(\d+) enter=(\d+) esc=(\d+)\.")
        self.hwnd = 0

    def _title(self, hwnd, members):
        if not hwnd or _pid(hwnd) not in members:
            return None
        kind, caption = c.create_unicode_buffer(80), c.create_unicode_buffer(512)
        if not _u.GetClassNameW(_ptr(hwnd), kind, len(kind)) or kind.value != "Chrome_WidgetWin_1":
            return None
        _u.GetWindowTextW(_ptr(hwnd), caption, len(caption))
        return self._pattern.search(caption.value)

    def _find(self):
        members = _members(self._job)
        _require(members, "Edge exited before the local page became visible")
        matches = []

        @_enum
        def collect(hwnd, _):
            if _u.IsWindowVisible(_ptr(hwnd)) and self._title(hwnd, members):
                matches.append(hwnd)
            return True

        _require(_u.EnumWindows(collect, 0) and len(matches) <= 1, "Ambiguous Edge test window")
        return matches[0] if matches else None

    def _read(self):
        match = self._title(self.hwnd, _members(self._job))
        _require(match, "Edge no longer displays the isolated test document")
        return tuple(map(int, match.groups()))

    def position(self):
        return self._read()[0]

    def counts(self):
        return self._read()[1:]

    def _bounds(self):
        self._read()
        area, origin = w.RECT(), w.POINT()
        _require(_u.GetClientRect(_ptr(self.hwnd), c.byref(area))
                 and _u.ClientToScreen(_ptr(self.hwnd), c.byref(origin)),
                 "Edge client geometry unavailable")
        return origin.x, origin.y, area.right, area.bottom

    def _covers(self):
        x, y, width, height = self._bounds()
        return (x <= 0 and y <= 0 and x+width >= _u.GetSystemMetrics(0)
                and y+height >= _u.GetSystemMetrics(1))

    def _active(self):
        return _u.GetForegroundWindow() == self.hwnd and not _u.IsIconic(_ptr(self.hwnd))

    def _settled(self, full):
        # Require a stable geometry across the browser's fullscreen animation.
        last, since = None, None

        def ready():
            nonlocal last, since
            bounds = self._bounds()
            if (not self._active() or self._covers() != full
                    or (not full and not _u.IsZoomed(_ptr(self.hwnd)))):
                last = None
                return False
            if bounds != last:
                last, since = bounds, time.monotonic()
            return time.monotonic()-since >= .4

        _wait(ready, "fullscreen client" if full else "ordinary maximized client")

    def activate(self):
        _desktop()
        self._read()
        if _u.IsIconic(_ptr(self.hwnd)):
            _u.ShowWindow(_ptr(self.hwnd), 9)  # SW_RESTORE
        if not self._active():
            _u.SetForegroundWindow(_ptr(self.hwnd))
        if not self._active():
            # Windows may decline programmatic activation. Click only inside
            # the left half of our own unobscured, non-interactive document.
            x, y, width, height = self._bounds()
            _require(width >= 640 and height >= 420, "Unexpected browser size")
            target = x+width//6, y+height*3//5

            def check():
                self._read()
                hit = _u.WindowFromPoint(w.POINT(*target))
                _require(hit and _u.GetAncestor(_ptr(hit), 2) == self.hwnd
                         and _pid(hit) in _members(self._job), "Edge document obscured, refusing click")

            check()
            _require(_u.SetCursorPos(*target), "Cannot position cursor over Edge")
            time.sleep(.08)
            point = w.POINT()
            _require(_u.GetCursorPos(c.byref(point)) and (point.x, point.y) == target,
                     "Cursor missed the Edge document")
            check()
            _u.mouse_event(2, 0, 0, 0, 0)
            _u.mouse_event(4, 0, 0, 0, 0)
        _wait(self._active, "foreground document")
        self._read()

    def toggle_fullscreen(self):
        self.activate()
        full = self._covers()
        _require(full or _u.IsZoomed(_ptr(self.hwnd)), "Expected maximized Edge before F11")
        scan = _u.MapVirtualKeyW(0x7a, 0)
        _require(0 < scan < 256 and all(not (_u.GetAsyncKeyState(key) & 0x8000)
                                        for key in (0x10, 0x11, 0x12, 0x5b, 0x5c, 0x7a)),
                 "Unexpected modifier or F11 state")
        self._read()
        _require(self._active(), "Unexpected foreground before F11")
        _u.keybd_event(0x7a, scan, 0, 0)
        try:
            time.sleep(.06)
        finally:
            _u.keybd_event(0x7a, scan, 2, 0)
        self._settled(not full)

    def _close(self):
        if self.hwnd and self._title(self.hwnd, _members(self._job)):
            _u.PostMessageW(_ptr(self.hwnd), 0x10, 0, 0)  # WM_CLOSE
            deadline = time.monotonic()+3
            while time.monotonic() < deadline and _members(self._job):
                time.sleep(.05)


@contextmanager
def edge_page(workdir):
    """Open one ordinary Edge document in a fresh RUNNER_TEMP subdirectory."""
    _desktop()
    root = Path(os.environ["RUNNER_TEMP"]).resolve(strict=True)
    workdir = Path(workdir).resolve()
    _require(workdir.is_relative_to(root), "Edge fixtures must stay in RUNNER_TEMP")
    workdir.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="question-page-", dir=workdir,
                                     ignore_cleanup_errors=True) as temp:
        directory = Path(temp)
        marker = "FlyPinEdge" + uuid.uuid4().hex
        document = directory / "document.html"
        document.write_text(_HTML.replace("__MARKER__", marker), encoding="utf-8")
        previous = _u.SetThreadDpiAwarenessContext(_ptr(-4))
        _require(previous, "Cannot use physical Edge window coordinates")
        job = _ptr(_k.CreateJobObjectW(None, None))
        try:
            _require(job, "Cannot create isolated Edge job")
            _start(job, directory, document)
            page = _EdgePage(job, marker)
            try:
                page.hwnd = _wait(page._find, "unique local test page", 22)
                if not _u.IsZoomed(_ptr(page.hwnd)):
                    _u.ShowWindow(_ptr(page.hwnd), 3)  # SW_SHOWMAXIMIZED
                page.activate()
                page._settled(False)
                _require(page._read() == (0, 0, 0), "Unexpected initial test-page state")
                yield page
            finally:
                page._close()
        finally:
            if job:
                _k.CloseHandle(job)
            _u.SetThreadDpiAwarenessContext(_ptr(previous))

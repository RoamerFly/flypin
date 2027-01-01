"""F12-12. Offline Windows portable Host --apply, using only a temporary test key.

  python windows_host_revert.py prepare <new-root> [--old ZIP] [--new ZIP]
  # Populate <new-root>/FlyPin/env/data with the synthetic profile.
  python windows_host_revert.py run <new-root> [--case busy,exit,timeout]

The restored editor is never started here. A separate reader can verify its
profile after each run. The original archives and production key are untouched.
"""
import argparse
import ctypes as c
from ctypes import wintypes as w
from contextlib import contextmanager, nullcontext
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
import zipfile

sys.dont_write_bytecode = True
from windows_installer_rollback import Startup, Process, isolated_desktop, require, sha

REPO = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(REPO / "prototypes/Updates"))
from portable_metadata import metadata

TEMP = Path(tempfile.gettempdir()).resolve()
BUILD = TEMP / "FlyPin-restore101-win-w056"
OLD, NEW = "0.0.55", "0.0.56"
ARCHIVE = "FlyPin-Desktop-{}-Windows-x64-portable.zip"
CASES = ("busy", "exit", "timeout")
ENTRY = ("FlyPin.exe", "FlyPin.Save.dll")

# A genuine net10 apphost and entry assembly, built separately from the product.
# Reference the packaged Core to preserve the real Host's dependency validation.
DUMMY = r'''
using System.Text.Json;
var live = new DirectoryInfo(AppContext.BaseDirectory);
var root = live.Parent;
string? mode = Environment.GetEnvironmentVariable("FLYPIN_REVERT_CASE");
string? seal = Environment.GetEnvironmentVariable("FLYPIN_REVERT_SEAL");
if (args.Length != 0 || root == null || live.Name != "FlyPin" ||
    !root.FullName.Equals(Environment.GetEnvironmentVariable("FLYPIN_REVERT_ROOT"), StringComparison.OrdinalIgnoreCase) ||
    !Guid.TryParseExact(seal,"N",out _) || File.ReadAllText(Path.Combine(root.FullName,".host-check-fixture")) != seal ||
    mode is not ("exit" or "timeout") ||
    !Guid.TryParseExact(Environment.GetEnvironmentVariable("FLYPIN_PORTABLE_READY"),"N",out _)) return 30;
var id = File.ReadAllText(Path.Combine(live.FullName,".flypin-switch"));
var core = typeof(FlyPin.Core.PinLabel).Assembly.GetName();
var marker = new { id, mode, pid=Environment.ProcessId, entered=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
    version=typeof(Program).Assembly.GetName().Version!.ToString(3), core=core.Version!.ToString(3) };
using (var output = new FileStream(Path.Combine(root.FullName,"evidence",mode+".entered"),FileMode.CreateNew))
{
    JsonSerializer.Serialize(output,marker);
    output.Flush(true);
}
if (mode == "exit") return 47;
// Deliberately do not connect to the ready pipe. The real host must abort
// this process after 25 seconds. Bound its lifetime even if the host exits.
Thread.Sleep(TimeSpan.FromSeconds(60));
return 48;
'''

SIGNER = r'''
using System.Security.Cryptography;
using System.Text.Json;
using var key = RSA.Create(2048);
byte[] payload = File.ReadAllBytes("payload.json");
byte[] signature = key.SignData(payload,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
File.WriteAllText("fixture.xml",key.ToXmlString(false));
File.WriteAllText("catalog.json",JsonSerializer.Serialize(new {payload,signature}));
'''


def write(path, value):
    with path.open("x", encoding="utf-8") as stream:
        json.dump(value, stream, ensure_ascii=False, indent=2)


def plain(path):
    require(path.resolve(strict=True) == path and not (path.stat().st_file_attributes & 0x400),
            f"expected local non-linked fixture: {path.name}")
    return path


def package(revision, version, choice):
    name = ARCHIVE.format(version)
    path = TEMP / ("FlyPin-restore101-win-" + revision) / "packages" / name
    require(choice is None or choice.absolute() == path, "unexpected input package location")
    digest = sha(plain(path))
    ledger = REPO / "artifacts/verification/restore101" / ("win-" + revision) / "SHA256SUMS.txt"
    require(digest + "  " + name in ledger.read_text(encoding="utf-8-sig").splitlines(), "package digest")
    return path, digest


def tree(root, program=False):
    """Fail closed on links and hash every file, including the synthetic profile."""
    digest = hashlib.sha256()
    count = 0
    for base, dirs, names in os.walk(plain(root)):
        dirs.sort()
        for folder in dirs:
            plain(Path(base) / folder)
        for name in sorted(names):
            file = plain(Path(base) / name)
            relative = file.relative_to(root).as_posix()
            if program and relative.startswith(("env/data/", "env/temp/")):
                continue
            require(file.stat().st_nlink == 1, "unexpected hard link")
            digest.update((sha(file) + "  " + relative + "\n").encode())
            count += 1
    return {"files": count, "sha256": digest.hexdigest()}


def environment(root):
    # No signing credentials, personal profile, startup hooks or launcher
    # settings are inherited by the builds, signer, host or its candidate.
    system = Path(os.environ["SystemRoot"])
    sdk = Path(shutil.which("dotnet.exe") or "").resolve(strict=True)
    require(sdk.is_file() and sdk.name.lower() == "dotnet.exe", "missing .NET 10 SDK")
    home = plain(root / "build/home")
    env = {"SystemRoot": str(system), "WINDIR": str(system), "DOTNET_ROOT": str(sdk.parent),
           "PATH": os.pathsep.join(map(str, (sdk.parent, system / "System32", system))),
           "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
           "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "true", "NUGET_PACKAGES": str(home / "nuget")}
    # NuGet builds its configuration paths even when packageSources is empty.
    for key in ("ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "PROCESSOR_ARCHITECTURE"):
        if key in os.environ:
            env[key] = os.environ[key]
    for key in ("TMP", "TEMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "DOTNET_CLI_HOME",
                "ProgramData", "ALLUSERSPROFILE"):
        env[key] = str(home)
    return sdk, env


def prepare(root, old_zip, new_zip):
    old, old_sha = package("2666d20", OLD, old_zip)
    new, new_sha = package("w056", NEW, new_zip)
    root.mkdir()
    build = root / "build"
    (build / "home").mkdir(parents=True)
    incoming = root / "incoming"
    incoming.mkdir()
    evidence = root / "evidence"
    evidence.mkdir()
    live = root / "FlyPin"
    (root / ".host-check-fixture").write_text(uuid.uuid4().hex, encoding="ascii")
    sdk, env = environment(root)
    config = build / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")

    def dotnet(*args):
        result = subprocess.run([sdk, *args], cwd=build, env=env, timeout=150, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW)
        if result.returncode:
            print(result.stdout.decode("utf-8", errors="replace"), flush=True)
            result.check_returncode()

    def compile_project(project, output, *options):
        dotnet("build", project, "-c", "Release", "-o", output, "--nologo", "--disable-build-servers",
               "-p:RestoreConfigFile=" + str(config), "-p:NuGetAudit=false", *options)

    def tool(name, source, extra=""):
        folder = build / name
        folder.mkdir()
        project = folder / (name + ".csproj")
        project.write_text(
            '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
            '<OutputType>Exe</OutputType><UseAppHost>true</UseAppHost><PlatformTarget>x64</PlatformTarget>'
            '<ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable>'
            f'<Version>{NEW}</Version><AssemblyName>{name}</AssemblyName></PropertyGroup>{extra}</Project>',
            encoding="utf-8")
        (folder / "Program.cs").write_text(source, encoding="utf-8")
        output = build / (name + "-bin")
        compile_project(project, output)
        return output

    # Both archives must match the local package ledgers before extraction.
    with zipfile.ZipFile(old) as source:
        source.extractall(live)
    for folder in ("data", "temp"):
        path = live / "env" / folder
        path.mkdir(exist_ok=True)
        require(not any(plain(path).iterdir()), "old package contains user data")
    (live / "env/temp/host-locked-fixture.bin").write_bytes(b"F12-12")
    candidate = incoming / new.name
    with zipfile.ZipFile(new) as source:
        (build / "FlyPin.Core.dll").write_bytes(source.read("FlyPin.Core.dll"))
        dummy = tool("FlyPin.Save", DUMMY,
                     '<ItemGroup><Reference Include="FlyPin.Core"><HintPath>../FlyPin.Core.dll</HintPath>'
                     '<Private>false</Private></Reference></ItemGroup>')
        replacements = {"FlyPin.exe": dummy / "FlyPin.Save.exe", "FlyPin.Save.dll": dummy / "FlyPin.Save.dll"}
        require(all(source.namelist().count(k) == 1 for k in ENTRY), "ambiguous desktop entry")
        with zipfile.ZipFile(candidate, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=1) as target:
            for item in source.infolist():
                if item.filename in replacements:
                    target.write(replacements[item.filename], item.filename)
                elif item.is_dir():
                    target.mkdir(item.filename)
                else:
                    with source.open(item) as src, target.open(item.filename, "w") as dst:
                        shutil.copyfileobj(src, dst, 1024 * 1024)
    package_info = metadata(candidate)
    write(build / "payload.json", dict(schema=2, product="FlyPin", channel="stable", version=NEW,
          minimumVersion=OLD, notes="Offline F12-12 fixture only", packages=[package_info]))
    signer = tool("FixtureSigner", SIGNER)
    dotnet(signer / "FixtureSigner.dll")
    shutil.copyfile(build / "catalog.json", incoming / "catalog.json")
    # Build outside the repository so even obj/bin and the embedded test
    # public key stay private to this one scratch directory.
    for folder in ("Host", "Updates", "Save"):
        dest = build / folder
        dest.mkdir()
        source = REPO / "prototypes" / folder
        files = [source / "DesktopActivation.cs"] if folder == "Save" else [
            *source.glob("*.cs"), *source.glob("*.csproj")]
        for file in files:
            shutil.copyfile(file, dest / file.name)
    compile_project(build / "Host/FlyPin.Host.csproj", root / "host",
                    "-p:HostPublicKey=" + str(build / "fixture.xml"))
    state = dict(root=str(root), original={OLD: old_sha, NEW: new_sha},
                 editor=tree(live, program=True), host=tree(root / "host"),
                 catalog=sha(incoming / "catalog.json"), archive=package_info["sha256"],
                 dummy={name: sha(path) for name, path in replacements.items()})
    write(evidence / "prepared.json", state)
    print("Prepared isolated signed candidate. Synthetic profile location:", live / "env/data", flush=True)


@contextmanager
def exclusive(kernel, file):
    kernel.CreateFileW.argtypes = [w.LPCWSTR, w.DWORD, w.DWORD, c.c_void_p, w.DWORD, w.DWORD, w.HANDLE]
    kernel.CreateFileW.restype = w.HANDLE
    handle = kernel.CreateFileW(str(plain(file)), 0x80000000, 0, None, 3, 0x80, None)
    if handle == w.HANDLE(-1).value:
        raise c.WinError(c.get_last_error())
    try:
        yield
    finally:
        kernel.CloseHandle(handle)


def apply(root, case, log, env):
    import msvcrt
    kernel = c.WinDLL("kernel32", use_last_error=True)
    kernel.CreateProcessW.argtypes = [w.LPCWSTR, w.LPWSTR, c.c_void_p, c.c_void_p, w.BOOL, w.DWORD,
                                     c.c_void_p, w.LPCWSTR, c.POINTER(Startup), c.POINTER(Process)]
    kernel.CloseHandle.argtypes = [w.HANDLE]
    kernel.WaitForSingleObject.argtypes = [w.HANDLE, w.DWORD]
    kernel.GetExitCodeProcess.argtypes = [w.HANDLE, c.POINTER(w.DWORD)]
    exe = plain(root / "host/FlyPin.Host.exe")
    env.update(FLYPIN_REVERT_ROOT=str(root), FLYPIN_REVERT_CASE=case,
               FLYPIN_REVERT_SEAL=plain(root / ".host-check-fixture").read_text(encoding="ascii"))
    block = c.create_unicode_buffer("\0".join(k+"="+v for k, v in sorted(env.items(), key=lambda pair: pair[0].upper()))+"\0")
    lock = exclusive(kernel, root / "FlyPin/env/temp/host-locked-fixture.bin") if case == "busy" else nullcontext()
    with isolated_desktop() as desktop, log.open("xb") as transcript, open(os.devnull, "rb") as empty, lock:
        si, pi = Startup(), Process()
        si.cb, si.desktop, si.flags = c.sizeof(si), desktop, 0x101
        si.stdin = msvcrt.get_osfhandle(empty.fileno())
        si.stdout = si.stderr = msvcrt.get_osfhandle(transcript.fileno())
        command = c.create_unicode_buffer(f'"{exe}" --apply')
        try:
            for h in (si.stdin, si.stdout):
                os.set_handle_inheritable(h, True)
            if not kernel.CreateProcessW(str(exe), command, None, None, True, 0x08000400,
                                         block, str(root), c.byref(si), c.byref(pi)):
                raise c.WinError(c.get_last_error())
        finally:
            for h in (si.stdin, si.stdout):
                os.set_handle_inheritable(h, False)
        try:
            require(kernel.WaitForSingleObject(pi.process, 150000) == 0, "isolated Host did not exit")
            code = w.DWORD()
            if not kernel.GetExitCodeProcess(pi.process, c.byref(code)):
                raise c.WinError(c.get_last_error())
            return code.value
        finally:
            kernel.CloseHandle(pi.thread)
            kernel.CloseHandle(pi.process)


def run(root, cases):
    plain(root)
    _, env = environment(root)
    evidence, live = plain(root / "evidence"), plain(root / "FlyPin")
    state = json.loads(plain(evidence / "prepared.json").read_text(encoding="utf-8"))
    require(state["root"] == str(root) and tree(root / "host") == state["host"], "unexpected test host")
    require(re.fullmatch("[0-9a-f]{32}", plain(root / ".host-check-fixture").read_text(encoding="ascii")),
            "not a host rollback fixture")
    archive = plain(root / "incoming" / ARCHIVE.format(NEW))
    require(sha(archive) == state["archive"] and sha(plain(root / "incoming/catalog.json")) == state["catalog"],
            "signed fixture changed")
    with zipfile.ZipFile(archive) as candidate:
        for name in ENTRY:
            require(hashlib.sha256(candidate.read(name)).hexdigest() == state["dummy"][name] != sha(plain(live / name)),
                    "candidate must have both test entry points")
    require(tree(live, program=True) == state["editor"], "not the prepared portable program")
    data = tree(live / "env/data")
    require(data["files"] > 0, "create synthetic profile before running")
    old = tree(live)
    pending = root / ".FlyPin.flypin-pending"
    for case in cases:
        report = evidence / (case+".json")
        log = evidence / (case+".log")
        receipt = evidence / (case+".entered")
        require(not any(p.exists() for p in (pending, report, log, receipt)), "pending operation or duplicate case")
        before = set(root.glob(".FlyPin.flypin-*.reverted"))
        started = time.monotonic()
        result = apply(root, case, log, env.copy())
        elapsed = time.monotonic()-started
        finished = time.time()
        text = log.read_bytes()
        reverted = set(root.glob(".FlyPin.flypin-*.reverted")) - before
        require(result == 1 and len(reverted) == 1 and not pending.exists(), f"expected rollback, see {log}")
        record = reverted.pop()
        stamp = plain(record).read_text(encoding="ascii")
        require(re.fullmatch("[0-9a-f]{32}", stamp) and record.name == ".FlyPin.flypin-"+stamp+".reverted",
                "invalid rollback receipt")
        stem = ".FlyPin.flypin-" + stamp
        require(not any((root / (stem+suffix)).exists() for suffix in (".old", ".committed")), "unfinished switch")
        failed = root / (stem+".failed")
        marker = None
        if case == "busy":
            require(b"IOException" in text and b"host-locked-fixture.bin" in text and
                    b"Started candidate" not in text and not failed.exists() and not receipt.exists(),
                    "locked fixture did not stop the snapshot")
        else:
            marker = json.loads(plain(receipt).read_bytes())
            require(marker["id"] == stamp and marker["mode"] == case and marker["version"] == marker["core"] == NEW and
                    f'Started candidate {marker["pid"]}'.encode() in text, "candidate not launched by this Host")
            require(all(sha(plain(failed / name)) == state["dummy"][name] for name in ENTRY) and
                    tree(failed / "env/data") == data, "rejected candidate or snapshot missing")
            after_entry = finished - marker["entered"]/1000
            require(23 <= after_entry < 55 if case == "timeout" else 0 <= after_entry < 20,
                    f"unexpected {case} duration after candidate entry: {after_entry:.3f}")
            marker["secondsUntilHostExit"] = round(after_entry,3)
        restored = tree(live)
        require(restored == old and tree(live / "env/data") == data, "old program or synthetic data changed")
        write(report, dict(case=case, hostExit=result, seconds=round(elapsed,3), rollback=stamp, candidate=marker,
                           before=old, restored=restored, data=data, original=state["original"], status="PASS"))
        print(f"PASS {case} restored {restored['files']} files in {elapsed:.2f}s: {report}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="action", required=True)
    setup = sub.add_parser("prepare")
    setup.add_argument("root", type=Path)
    setup.add_argument("--old", type=Path)
    setup.add_argument("--new", type=Path)
    check = sub.add_parser("run")
    check.add_argument("root", type=Path)
    check.add_argument("--case", default=",".join(CASES))
    args = parser.parse_args()
    root = args.root.absolute()
    require(os.name == "nt" and root.parent == plain(BUILD) and re.fullmatch(r"host-rollback(?:-[a-z0-9]+)?", root.name),
            "use a private host-rollback folder in the temporary Windows 0.0.56 package workspace")
    if args.action == "prepare":
        prepare(root, args.old, args.new)
    else:
        cases = args.case.split(",")
        require(set(cases).issubset(CASES) and len(set(cases)) == len(cases), "unknown or repeated case")
        run(root, cases)

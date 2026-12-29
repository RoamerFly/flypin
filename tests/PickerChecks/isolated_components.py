"""Test the actual unpacked native application in a throwaway hosted runner directory."""
import hashlib
import json
import os
from pathlib import Path
import platform
import subprocess as sp
import sys
import tempfile


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def main(products, version, rid):
    systems = {"linux-x64": ("Linux", "x86_64"), "osx-x64": ("Darwin", "x86_64"),
               "osx-arm64": ("Darwin", "arm64")}
    require(os.getenv("GITHUB_ACTIONS") == "true" and os.getenv("RUNNER_ENVIRONMENT") == "github-hosted"
            and systems[rid] == (platform.system(), platform.machine()), "Native hosted job required")
    if rid.startswith("osx"):
        require(sp.run(["sysctl", "-in", "sysctl.proc_translated"], stdout=sp.PIPE).stdout.strip() != b"1",
                "Translated runner")
    base = Path(tempfile.mkdtemp(prefix="便携 示例 ", dir=os.environ["RUNNER_TEMP"])).resolve()
    out = Path("artifacts/parity") / rid / "components"
    out.mkdir(parents=True)
    name = "FlyPin-" + version + "-" + rid
    if rid == "linux-x64":
        sp.run(["tar", "--no-same-owner", "-xzf", products/(name+".tar.gz"), "-C", base], check=True)
        root = base/"flypin"
        repair = products/(name+"-components.zip")
    else:
        sp.run(["/usr/bin/ditto", "-x", "-k", products/(name+".zip"), base], check=True)
        root = base/"FlyPin.app/Contents/MacOS"
        repair = products/(name+".zip")
    root = root.resolve(strict=True)
    require(root.is_relative_to(base), "Outside isolated application")
    manifest = json.loads((root/"env/runtime-manifest.json").read_bytes())
    require(manifest["rid"] == rid, "Unexpected architecture")
    relative = "env/ocr/models/eng.traineddata"
    model = root/relative
    entry, = (row for row in manifest["files"] if row["path"] == relative)
    require(model.resolve(strict=True) == model and model.stat().st_nlink == 1, "Unsafe test file")
    clean = model.read_bytes()
    require(hashlib.sha256(clean).hexdigest() == entry["sha256"], "Model already damaged")

    # Reference only the Core DLL inside this extracted application, never build a replacement.
    project = base/"check"
    project.mkdir()
    (project/"Check.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
<PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
<ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
</Project>""")
    (project/"Program.cs").write_text('''
using System.Reflection;
string root=args[0];
var core=Assembly.LoadFrom(Path.Combine(root,"FlyPin.Core.dll")).GetType("FlyPin.Core.RuntimeRepair",true)!;
var scan=core.GetMethod("ScanDesktop")!.Invoke(null,[root,CancellationToken.None])!;
string[] Get(string property)=>(string[])scan.GetType().GetProperty(property)!.GetValue(scan)!;
if (!Get("Damaged").SequenceEqual(new[]{args[1]}) || Get("Unlisted").Any() || Get("Application").Any())
    throw new Exception("Unexpected affected paths "+System.Text.Json.JsonSerializer.Serialize(scan));
Console.WriteLine("identified "+Get("Damaged").Single());
try {
    var count=(int)core.GetMethod("Repair")!.Invoke(null,[root,args[2],CancellationToken.None])!;
    if (OperatingSystem.IsMacOS() || count!=1) throw new Exception("Unexpected repair count "+count);
    Console.WriteLine("repaired one file from matching ZIP");
}
catch(TargetInvocationException ex) when(OperatingSystem.IsMacOS() && ex.InnerException is IOException e &&
    e.Message.Contains("FlyPin.app")) { Console.WriteLine("whole app replacement required"); }
''')
    sp.run(["dotnet", "build", "-c", "Release", "-p:NuGetAudit=false"], cwd=project, check=True)
    damaged = bytes([clean[0] ^ 1]) + clean[1:]
    model.write_bytes(damaged)
    probe = sp.run(["dotnet", project/"bin/Release/net10.0/Check.dll", root, relative, repair.resolve()],
                   capture_output=True, text=True, timeout=65)
    require(probe.returncode == 0, (probe.stdout + probe.stderr)[:680])
    if rid.startswith("osx"):
        require(model.read_bytes() == damaged, "App contents changed on refusal")
        # Restore only this disposable test input before running OCR. No in-place app repair on Mac.
        model.write_bytes(clean)
    require(model.read_bytes() == clean, "Model not restored")
    print(f"::notice title={rid} damage::PASS " + " ".join(probe.stdout.splitlines()), flush=True)
    (out/"repair.txt").write_text(probe.stdout)

    image = Path(__file__).with_name("ocr-cell-sample.png").resolve()
    cells = base/"单元格.json"
    cells.write_text(json.dumps([[[180*x,90*y,180,90] for x in range(3)] for y in range(2)]))
    def run(*extra):
        return sp.check_output([root/"env/bin/node",root/"env/ocr/ocr.cjs",image,*extra],cwd=base,
                               env={"PATH":"","HOME":str(base),"LANG":"en_US.UTF-8"},
                               timeout=40).decode("utf-8")
    plain, table = run(), json.loads(run(cells))
    expected = [["120","350","814"],["720","560","948"]]
    (out/"ocr.json").write_text(json.dumps([plain, table],ensure_ascii=False),encoding="utf8")
    require("".join(plain.split()) == "120350814720560948" and table == expected, repr((plain,table)))
    print(f"::notice title={rid} OCR::PASS bundled node, plain text and six cells, empty PATH")


if __name__ == "__main__":
    try:
        main(Path(sys.argv[1]).resolve(strict=True), *sys.argv[2:])
    except Exception as error:
        print(f"::error title=component check::{type(error).__name__} {str(error)[:580]}")
        raise

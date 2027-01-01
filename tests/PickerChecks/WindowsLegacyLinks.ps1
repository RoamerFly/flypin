# Run the shipping legacy cleanup macro in a silent, payload-free NSIS child.
# Only the private application hive is opened, never a system registration.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Compiler,[Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$compilerFile = (Resolve-Path -LiteralPath $Compiler).Path
$base = [IO.Path]::GetFullPath($OutDir)
if ($base.Length -gt 160 -or $base -match '[$"\r\n]' -or (Test-Path -LiteralPath $base)) {
    throw 'Use a new short fixture directory'
}
$null = New-Item -ItemType Directory -Path $base
$base = (Resolve-Path -LiteralPath $base).Path
$hive = Join-Path $base 'links.hiv'
$folder = Join-Path $base '旧版 迁移'
$challenge = [guid]::NewGuid().ToString('N')
$proof = "FlyPinTest\$challenge"
$log = Join-Path $base 'checks.txt'
$trace = Join-Path $base 'trace.txt'
trap {
    if ($trace) { "$($_.Exception.Message) $($_.ScriptStackTrace)" | Add-Content -LiteralPath $trace -Encoding utf8 }
    exit 1
}
$run = 'Software\Microsoft\Windows\CurrentVersion\Run'
$classes = 'Software\Classes\SystemFileAssociations'
$extensions = 'jpg','jpeg','bmp','png','gif','tif','tiff','ico'
$exe = '"'+$folder+'\FlyPin.exe"'
$command = $exe+' --pin-file "%1"'
$startup = $exe+' --tray'

Add-Type -TypeDefinition @'
using System;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
public static class FlyPinLegacyLinkFixture {
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr desktop,int field,StringBuilder name,int bytes,out int used);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr desktop,int field,out int value,int bytes,out int used);
    public static void RequirePrivateDesktop() {
        var desktop=GetThreadDesktop(GetCurrentThreadId());
        var name=new StringBuilder(256);
        if (desktop==IntPtr.Zero || !GetUserObjectInformation(desktop,2,name,512,out _) ||
            !name.ToString().StartsWith("FlyPin-Parity-",StringComparison.Ordinal) ||
            !GetUserObjectInformation(desktop,6,out int active,4,out _) || active!=0)
            throw new InvalidOperationException("Expected private non-input FlyPin desktop");
    }
    [DllImport("advapi32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string path, out SafeRegistryHandle handle, int rights, int options, int reserved);
    public static RegistryKey Open(string path) {
        int status=RegLoadAppKeyW(path,out var handle,0x2001f,1,0);
        if (status!=0 || handle.IsInvalid) throw new InvalidOperationException("Private link hive status "+status);
        return RegistryKey.FromHandle(handle);
    }
    public static string Snapshot(RegistryKey hive) {
        var result=new StringBuilder();
        Append(result,hive,"");
        return result.ToString();
    }
    private static void Append(StringBuilder result,RegistryKey item,string path) {
        result.AppendLine(path);
        var names=item.GetValueNames();
        Array.Sort(names,StringComparer.Ordinal);
        foreach (string name in names) {
            result.Append(name).Append("|").Append(item.GetValueKind(name)).Append("|");
            result.AppendLine((string)item.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames));
        }
        var children=item.GetSubKeyNames();
        Array.Sort(children,StringComparer.Ordinal);
        foreach (string child in children)
            using (var key=item.OpenSubKey(child)) Append(result,key,path+"\\"+child);
    }
}
'@
[FlyPinLegacyLinkFixture]::RequirePrivateDesktop()
'Private non-input desktop' | Set-Content -LiteralPath $trace -Encoding utf8

function Set-FixtureText([string]$Path,[string]$Name,[string]$Value,[Microsoft.Win32.RegistryValueKind]$Kind='String') {
    $item = $root.CreateSubKey($Path)
    try { $item.SetValue($Name,$Value,$Kind) }
    finally { $item.Dispose() }
}
function Set-FixtureVerb([string]$Extension) {
    $path = "$classes\.$Extension\shell\FlyPin.PinImage"
    Set-FixtureText $path '' '用 FlyPin 置顶图片'
    Set-FixtureText $path 'Icon' ($exe+',0')
    Set-FixtureText $path 'MultiSelectModel' 'Single'
    Set-FixtureText "$path\command" '' $command
}

$scripts = (Resolve-Path -LiteralPath "$PSScriptRoot/../../scripts").Path
$source = Get-Content -LiteralPath "$scripts/FlyPin.nsi" -Encoding utf8
$first = [Array]::IndexOf($source,'!macro DesktopTextMatches path value expected result')
if ($first -lt 0) { throw 'Missing product registry matcher' }
$last = [Array]::IndexOf($source,'!macroend',$first)
if ($last -le $first) { throw 'Incomplete product registry matcher' }
$matcher = $source[$first..$last] -join [Environment]::NewLine
Copy-Item -LiteralPath "$scripts/LegacyLinks.nsh" -Destination $base
$template = @'
Unicode true
RequestExecutionLevel user
SilentInstall silent
!include "LogicLib.nsh"
!define DESKTOP_BUILD
!ifndef DEVELOPMENT
  !define CLASSIC_IDENTITY
!endif
Var InstallMode
@MATCHER@
!include "LegacyLinks.nsh"
OutFile "Probe${PHASE}.exe"
Section
  SetRegView 32
  SetErrorLevel 21
  System::Call 'advapi32::RegLoadAppKeyW(w "${HIVE}", *p .r8, i 0x2001f, i 1, i 0) i.r0'
  StrCmp $0 0 +2
  Quit
  StrCmp $8 0 0 +2
  Quit
  SetErrorLevel 22
  System::Call 'advapi32::RegOverridePredefKey(p 0x80000001, p r8) i.r0'
  StrCmp $0 0 +2
  Quit
  SetErrorLevel 23
  ; All registry operations below are now local to the child. Verify the
  ; one-time challenge with both the production matcher and NSIS before any deletion.
  ReadRegStr $4 HKCU "FlyPinTest\${PROOF}" "Proof"
  StrCmp $4 "${PROOF}" +2
  Quit
  SetErrorLevel 24
  !insertmacro DesktopTextMatches "FlyPinTest\${PROOF}" "Proof" "${PROOF}" $3
  StrCmp $3 1 +2
  Quit
  ReadRegStr $InstallMode HKCU "FlyPinTest\${PROOF}" "Mode"
  StrCpy $INSTDIR "${FOLDER}"
  !insertmacro RemoveLegacyLinks
  SetErrorLevel 0
SectionEnd
'@
$scriptPath = Join-Path $base 'PrivateLegacyLinks.nsi'
$template.Replace('@MATCHER@',$matcher) | Set-Content -LiteralPath $scriptPath -Encoding utf8BOM
foreach ($phase in 'Classic','Development') {
    $flags = @('/V2',"/DHIVE=$hive","/DPROOF=$challenge","/DFOLDER=$folder","/DPHASE=$phase")
    if ($phase -eq 'Development') { $flags += '/DDEVELOPMENT' }
    & $compilerFile @flags $scriptPath
    if ($LASTEXITCODE) { throw "NSIS private $phase link check compilation failed" }
}

function Confirm-FixtureCleanup([string]$Phase,[string]$Expected,[string]$Detail) {
    [FlyPinLegacyLinkFixture]::RequirePrivateDesktop()
    "Checking $Phase $Detail" | Add-Content -LiteralPath $trace -Encoding utf8
    foreach ($path in $base,$hive) {
        if ((Get-Item -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Unexpected fixture link'
        }
    }
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $base "Probe$Phase.exe"))
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.WorkingDirectory = $base
    $process = [Diagnostics.Process]::Start($start)
    if (!$process.WaitForExit(12000) -or $process.ExitCode -ne 0) {
        throw "Private link check failed with $($process.ExitCode)"
    }
    $snapshot = [FlyPinLegacyLinkFixture]::Open($hive)
    try {
        $actual = [FlyPinLegacyLinkFixture]::Snapshot($snapshot)
        if ($actual -cne $Expected) {
            Compare-Object ($Expected -split '\r?\n') ($actual -split '\r?\n') -CaseSensitive |
                Out-String | Add-Content -LiteralPath $trace -Encoding utf8
            throw "Unexpected private hive change during $Detail"
        }
    }
    finally { $snapshot.Dispose() }
    "F12-02 $Detail" | Add-Content -LiteralPath $log -Encoding utf8
}

$root = [FlyPinLegacyLinkFixture]::Open($hive)
try {
    Set-FixtureText $proof 'Proof' $challenge
    Set-FixtureText $proof 'Mode' 'registered'
    Set-FixtureText $run 'Other' 'unrelated startup'
    Set-FixtureText "$classes\image\shell\FlyPin.OpenImage" 'Owner' 'separate menu'
    foreach ($extension in $extensions) {
        Set-FixtureText "$classes\.$extension\shell\Other" '' 'unrelated verb'
    }
    $clean = [FlyPinLegacyLinkFixture]::Snapshot($root)
    Set-FixtureText $run 'FlyPin' $startup
    foreach ($extension in $extensions) { Set-FixtureVerb $extension }
    $all = [FlyPinLegacyLinkFixture]::Snapshot($root)
}
finally { $root.Dispose() }
Confirm-FixtureCleanup 'Development' $all 'development identity preserves all legacy integrations'
$root = [FlyPinLegacyLinkFixture]::Open($hive)
try {
    Set-FixtureText $proof 'Mode' 'isolated'
    $isolated = [FlyPinLegacyLinkFixture]::Snapshot($root)
}
finally { $root.Dispose() }
Confirm-FixtureCleanup 'Classic' $isolated 'isolated identity preserves all legacy integrations'
$root = [FlyPinLegacyLinkFixture]::Open($hive)
try { Set-FixtureText $proof 'Mode' 'registered' }
finally { $root.Dispose() }
Confirm-FixtureCleanup 'Classic' $clean 'registered uninstall removes its --tray and eight 1.0.1 pin verbs only'

$root = [FlyPinLegacyLinkFixture]::Open($hive)
try {
    Set-FixtureText $run 'FlyPin' $startup 'ExpandString'
    foreach ($extension in $extensions) { if ($extension -ne 'jpg') { Set-FixtureVerb $extension } }
    Set-FixtureText "$classes\.jpeg\shell\FlyPin.PinImage\command" '' ($command+' --custom')
    Set-FixtureText "$classes\.bmp\shell\FlyPin.PinImage" 'Icon' ($exe+',1')
    Set-FixtureText "$classes\.png\shell\FlyPin.PinImage" '' '自定义菜单'
    Set-FixtureText "$classes\.gif\shell\FlyPin.PinImage" 'MultiSelectModel' 'Player'
    Set-FixtureText "$classes\.tif\shell\FlyPin.PinImage" 'Owner' 'another copy'
    Set-FixtureText "$classes\.tiff\shell\FlyPin.PinImage\command\Extra" '' 'another application'
    Set-FixtureText "$classes\.ico\shell\FlyPin.PinImage\command" '' $command 'ExpandString'
    $mixed = [FlyPinLegacyLinkFixture]::Snapshot($root)
    Set-FixtureVerb 'jpg'
}
finally { $root.Dispose() }
Confirm-FixtureCleanup 'Classic' $mixed 'one owned verb removed, seven custom or wrongly typed verbs and expandable startup preserved'
$root = [FlyPinLegacyLinkFixture]::Open($hive)
try {
    Set-FixtureText $run 'FlyPin' ('"'+$folder+'\other\FlyPin.exe" --tray')
    Set-FixtureVerb 'jpg'
    Set-FixtureText "$classes\.jpg\shell\FlyPin.PinImage\command" 'Extra' 'another application'
    Set-FixtureVerb 'jpeg'
    Set-FixtureText "$classes\.jpeg\shell\FlyPin.PinImage\Other" '' 'custom subkey'
    $foreign = [FlyPinLegacyLinkFixture]::Snapshot($root)
}
finally { $root.Dispose() }
Confirm-FixtureCleanup 'Classic' $foreign 'other startup target, additional command values and custom subkeys preserved'
'PASS' | Add-Content -LiteralPath $log -Encoding utf8
Get-Content -LiteralPath $log

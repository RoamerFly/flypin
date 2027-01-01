#Requires -Version 7.0
# Compile only the production NSIS mode and version gate. The probe contains
# no installation payload, transaction helper, shell links or registry writes.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Compiler,[Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$base = [IO.Path]::GetFullPath($OutDir)
$parent = (Resolve-Path -LiteralPath "$PSScriptRoot/../../artifacts/verification/restore101").ProviderPath
if ([IO.Path]::GetDirectoryName($base) -ine $parent -or
    [IO.Path]::GetFileName($base) -cnotmatch '^increment-84h[0-9]*-legacy-route$' -or
    $base -match '[$"\r\n]' -or (Test-Path -LiteralPath $base)) { throw 'New private legacy route directory required' }
$compilerFile = (Resolve-Path -LiteralPath $Compiler).ProviderPath
$sourceFile = (Resolve-Path -LiteralPath "$PSScriptRoot/../../scripts/FlyPin.nsi").ProviderPath
$null = New-Item -ItemType Directory -Path $base
$trace = Join-Path $base 'trace.txt'
$checks = Join-Path $base 'checks.txt'
trap {
    if ($trace) { "$($_.Exception.Message) $($_.ScriptStackTrace)" | Add-Content -LiteralPath $trace -Encoding utf8 }
    exit 1
}
Add-Type -TypeDefinition @'
using System;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
public static class FlyPinLegacyRoute {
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
        if (status!=0 || handle.IsInvalid) throw new InvalidOperationException("Private route hive status "+status);
        return RegistryKey.FromHandle(handle);
    }
}
'@
[FlyPinLegacyRoute]::RequirePrivateDesktop()
"Private non-input desktop, source SHA256 $((Get-FileHash -LiteralPath $sourceFile).Hash)" |
    Set-Content -LiteralPath $trace -Encoding utf8
$hive = Join-Path $base 'route.hiv'
$challenge = [guid]::NewGuid().ToString('N')
$key = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin'
$registered = Join-Path $base '旧版 目录'
$isolated = Join-Path $base '隔离 目录'
$null = New-Item -ItemType Directory -Path $registered,$isolated
$root = [FlyPinLegacyRoute]::Open($hive)
try {
    $proof = $root.CreateSubKey("FlyPinTest\$challenge")
    try { $proof.SetValue('Proof',$challenge) } finally { $proof.Dispose() }
    $record = $root.CreateSubKey($key)
    try {
        $record.SetValue('DisplayVersion','1.0.1')
        $record.SetValue('InstallLocation',$registered)
    } finally { $record.Dispose() }
} finally { $root.Dispose() }

# Extract the actual decision block. Fail closed if it gains new operations.
$source = [string[]](Get-Content -LiteralPath $sourceFile)
$first = [Array]::IndexOf($source,'  !macro ReadInstallMode')
$end = [Array]::IndexOf($source,'  !macroend',$first)
$start = [Array]::IndexOf($source,'      StrCpy $LegacyUpgrade ""')
$ready = [Array]::IndexOf($source,'        classicReady:')
if ($first -lt 0 -or $end -le $first -or $start -le $end -or $ready -le $start -or
    $source[$ready+1].Trim() -cne '${EndIf}' -or
    $source -cnotcontains '  !define MODEARG " classic-$InstallMode"' -or
    $source -cnotcontains '  !define PRODUCT "FlyPin"' -or
    $source -cnotcontains '!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT}"') {
    throw 'Recheck installer mode and identity'
}
$macro = $source[$first..$end]
$route = $source[$start..($ready+1)]
foreach ($line in $macro + $route) {
    if ($line.Trim() -cnotmatch '^(?:!macro(?:end)?|StrCpy|ClearErrors|SetErrorLevel|ReadRegStr|MessageBox|Abort|IfFileExists|Goto|classicReady:|\$\{(?:If|ElseIf|EndIf|IfNot|GetOptions|GetParameters|VersionCompare)\})(?:\s|$)' -and
        $line.Trim() -cnotmatch '^System::Call ''advapi32::Reg(?:OpenKeyExW|CloseKey)\(') {
        throw "Unreviewed instruction $line"
    }
}
$compare = '            ${VersionCompare} "${VERSION}" "1.0.1" $3'
if (@($route | Where-Object { $_ -ceq $compare }).Count -ne 1) { throw 'Missing version gate' }
# Record the comparison before the production Abort can exit the child.
$nl = [Environment]::NewLine
$fragment = ($route -join $nl).Replace($compare,$compare+$nl+'            FileWrite $7 "compare=$3$\r$\n"')
$template = @'
Unicode true
RequestExecutionLevel user
SilentInstall silent
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!include "WordFunc.nsh"
Var InstallMode
Var LegacyUpgrade
!define PRODUCT "FlyPin"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT}"
!define MODEARG " classic-$InstallMode"
@MODE@
OutFile "route-${VERSION}.exe"
Section
  SetRegView 32
  SetErrorLevel 21
  System::Call 'advapi32::RegLoadAppKeyW(w "${HIVE}", *p .r8, i 0x20019, i 1, i 0) i.r0'
  StrCmp $0 0 +2
  Quit
  StrCmp $8 0 0 +2
  Quit
  SetErrorLevel 22
  System::Call 'advapi32::RegOverridePredefKey(p 0x80000001, p r8) i.r0'
  StrCmp $0 0 +2
  Quit
  SetErrorLevel 23
  ReadRegStr $6 HKCU "FlyPinTest\${PROOF}" "Proof"
  StrCmp $6 "${PROOF}" +2
  Quit
  !insertmacro ReadInstallMode
  SetErrorLevel 24
  ReadRegStr $2 HKCU "${KEY}" "DisplayVersion"
  StrCmp $2 "1.0.1" +2
  Quit
  StrCpy $INSTDIR "${REGISTERED}"
  StrCmp $InstallMode "isolated" 0 +2
  StrCpy $INSTDIR "${ISOLATED}"
  ClearErrors
  FileOpen $7 "$EXEDIR\route-${VERSION}-$InstallMode.txt" w
  IfErrors 0 +2
  Quit
  FileWrite $7 "proof=$6$\r$\n"
  FileWrite $7 "mode=$InstallMode$\r$\n"
  FileWrite $7 "source=$2$\r$\n"
@ROUTE@
  FileWrite $7 "args=${MODEARG}$LegacyUpgrade$\r$\n"
  FileClose $7
  SetErrorLevel 0
SectionEnd
'@
$probe = Join-Path $base 'route.nsi'
$template.Replace('@MODE@',($macro -join $nl)).Replace('@ROUTE@',$fragment) |
    Set-Content -LiteralPath $probe -Encoding utf8BOM
function Invoke-RouteChild([string]$File, [string[]]$Options) {
    [FlyPinLegacyRoute]::RequirePrivateDesktop()
    foreach ($path in $base,$hive,$File) {
        if ((Get-Item -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw 'Unexpected linked fixture'
        }
    }
    $start = [Diagnostics.ProcessStartInfo]::new($File)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $base
    $start.Environment['TEMP'] = $base
    $start.Environment['TMP'] = $base
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    foreach ($option in $Options) { $start.ArgumentList.Add($option) }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $out = $child.StandardOutput.ReadToEndAsync()
        $err = $child.StandardError.ReadToEndAsync()
        if (!$child.WaitForExit(12000)) { throw 'Private route probe timed out' }
        "$([IO.Path]::GetFileName($File)) exit=$($child.ExitCode) $($out.Result) $($err.Result)" |
            Add-Content -LiteralPath $trace -Encoding utf8
        return $child.ExitCode
    } finally { $child.Dispose() }
}
function Confirm-LegacyRoute([string]$Version,[string]$Mode,[int]$ExpectedExit,[string[]]$Expected) {
    $binary = Join-Path $base "route-$Version.exe"
    if (!(Test-Path -LiteralPath $binary)) {
        $options = @('/V2',"/DHIVE=$hive","/DPROOF=$challenge","/DREGISTERED=$registered",
            "/DISOLATED=$isolated","/DVERSION=$Version",$probe)
        if ((Invoke-RouteChild $compilerFile $options) -ne 0) { throw 'Cannot compile the routing probe' }
    }
    $argsForProbe = if ($Mode -eq 'isolated') { @('/S','/NOREG') } else { @('/S') }
    $result = Invoke-RouteChild $binary $argsForProbe
    $observed = Get-Content -LiteralPath (Join-Path $base "route-$Version-$Mode.txt")
    $wanted = @("proof=$challenge","mode=$Mode",'source=1.0.1') + $Expected
    if ($result -ne $ExpectedExit -or ($observed -join '|') -cne ($wanted -join '|')) {
        throw "$Version $Mode got $result $($observed -join '|')"
    }
    "F12-01 private 1.0.1 registration $Version $Mode exit=$result $($Expected -join ' ')" |
        Add-Content -LiteralPath $checks -Encoding utf8
}
Confirm-LegacyRoute '0.0.69' 'registered' 1 @('compare=2')
Confirm-LegacyRoute '1.0.2' 'registered' 0 @('compare=1','args= classic-registered --from-1.0.1')
Confirm-LegacyRoute '1.0.2' 'isolated' 0 @('args= classic-isolated')
'PASS' | Add-Content -LiteralPath $checks -Encoding utf8

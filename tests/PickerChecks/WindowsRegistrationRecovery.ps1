# Exercise the seven production uninstall values in a disposable app hive.
# The silent probe has no payload, installer actions, shortcuts or deletion.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Compiler,[Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$compilerFile = (Resolve-Path -LiteralPath $Compiler).Path
$base = [IO.Path]::GetFullPath($OutDir)
if ($base.Length -gt 160 -or $base -match '[$"\r\n]' -or (Test-Path -LiteralPath $base)) {
    throw 'Use a fresh, short fixture directory'
}
$source = Get-Content -LiteralPath "$PSScriptRoot/../../scripts/FlyPin.nsi"
$fields = @($source | Where-Object { $_.StartsWith('  WriteRegStr HKCU "${KEY}" ') })
$key = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'
$app = 'FlyPin Desktop'
if ($fields.Count -ne 7 -or $source -notcontains '  !define PRODUCT "FlyPin Desktop"' -or
    $source -notcontains '!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT}"') {
    throw 'Installer fields or destination changed'
}
$null = New-Item -ItemType Directory -Path $base
$base = (Resolve-Path -LiteralPath $base).Path
$folder = Join-Path $base '图片 测试'
$null = New-Item -ItemType Directory -Path $folder
$hive = Join-Path $base 'private.hiv'
$challenge = [guid]::NewGuid().ToString('N')
Add-Type -TypeDefinition @'
using System;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
public static class UninstallFixture {
    [DllImport("advapi32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern int RegLoadAppKeyW(string path, out SafeRegistryHandle handle, int rights, int options, int reserved);
    public static RegistryKey Open(string path) {
        int result = RegLoadAppKeyW(path, out var handle, 0x2001f, 1, 0);
        if (result != 0 || handle.IsInvalid) throw new InvalidOperationException("Private registry status "+result);
        return RegistryKey.FromHandle(handle);
    }
}
'@
function Write-PrivateValue([Microsoft.Win32.RegistryKey]$Root,[string]$Subkey,[string]$Name,[string]$Value) {
    $item = $Root.CreateSubKey($Subkey)
    try { $item.SetValue($Name, $Value, [Microsoft.Win32.RegistryValueKind]::String) }
    finally { $item.Dispose() }
}
$root = [UninstallFixture]::Open($hive)
try {
    Write-PrivateValue $root "FlyPinTest\$challenge" 'Proof' $challenge
    Write-PrivateValue $root "$key\FlyPin" 'DisplayVersion' '1.0.1'
    Write-PrivateValue $root "$key\$app" 'DisplayVersion' '0.0.62'
    Write-PrivateValue $root "$key\$app" 'InstallLocation' $folder
}
finally { $root.Dispose() }

# Only this child process redirects HKCU. Before any WriteRegStr instruction,
# verify a random marker written through the independent private hive handle.
$template = @'
Unicode true
RequestExecutionLevel user
SilentInstall silent
!include "LogicLib.nsh"
!define PRODUCT "FlyPin Desktop"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${PRODUCT}"
!define VERSION "0.0.63"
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
  ReadRegStr $1 HKCU "FlyPinTest\${PROOF}" "Proof"
  StrCmp $1 "${PROOF}" +2
  Quit
  SetErrorLevel 24
  StrCpy $INSTDIR "${FOLDER}"
  ClearErrors
@WRITES@
  IfErrors registrationFailed
  SetErrorLevel 0
registrationFailed:
SectionEnd
'@
function New-RegistrationProbe([string]$Name,[int]$Count) {
    $script = Join-Path $base "$Name.nsi"
    $template.Replace('@WRITES@',($fields[0..($Count-1)] -join [Environment]::NewLine)) |
        Set-Content -LiteralPath $script -Encoding utf8BOM
    & $compilerFile /V2 "/DHIVE=$hive" "/DFOLDER=$folder" "/DPROOF=$challenge" "/DPHASE=$Name" $script
    if ($LASTEXITCODE) { throw 'Registration fixture compilation failed' }
}
function Invoke-RegistrationProbe([string]$Phase) {
    if ((Get-Item -LiteralPath $base).Attributes -band [IO.FileAttributes]::ReparsePoint -or
        (Get-Item -LiteralPath $hive).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Unexpected registration fixture'
    }
    $p = Start-Process -FilePath (Join-Path $base "Probe$Phase.exe") -WorkingDirectory $base -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(12000) -or $p.ExitCode -ne 0) { throw "Private registration $Phase failed with $($p.ExitCode)" }
}
function Confirm-Registration([string]$Phase) {
    $expected = [ordered]@{DisplayName=$app;Publisher='RoamerFly';DisplayVersion='0.0.63';InstallLocation=$folder;
        DisplayIcon="$folder\FlyPin.exe";UninstallString=('"'+$folder+'\Uninstall.exe"');QuietUninstallString=('"'+$folder+'\Uninstall.exe" /S')}
    $count = if ($Phase -eq 'partial') { 4 } else { 7 }
    $root = [UninstallFixture]::Open($hive)
    try {
        $list = $root.OpenSubKey($key)
        $old = $list.OpenSubKey('FlyPin')
        $entry = $list.OpenSubKey($app)
        try {
            if ($list.SubKeyCount -ne 2 -or $old.ValueCount -ne 1 -or $old.GetValue('DisplayVersion') -ne '1.0.1' -or
                $entry.SubKeyCount -ne 0 -or $entry.ValueCount -ne $count) { throw 'Unexpected registration count or legacy change' }
            foreach ($name in $entry.GetValueNames()) {
                if ($entry.GetValueKind($name) -ne 'String' -or $entry.GetValue($name) -cne $expected[$name]) {
                    throw "Incorrect registration value $name"
                }
            }
            $names = ($entry.GetValueNames() | Sort-Object) -join ','
            "F12-03 $Phase private hive, one Desktop entry, 1.0.1 preserved, $count values $names" |
                Add-Content -LiteralPath "$base/checks.txt" -Encoding utf8
        }
        finally { $entry.Dispose(); $old.Dispose(); $list.Dispose() }
    }
    finally { $root.Dispose() }
}
New-RegistrationProbe 'partial' 3
New-RegistrationProbe 'full' 7
Invoke-RegistrationProbe 'partial'
Confirm-Registration 'partial'
Invoke-RegistrationProbe 'full'
Confirm-Registration 'recover'
Invoke-RegistrationProbe 'full'
Confirm-Registration 'repeat'
'PASS' | Add-Content -LiteralPath "$base/checks.txt" -Encoding utf8
Get-Content -LiteralPath "$base/checks.txt"

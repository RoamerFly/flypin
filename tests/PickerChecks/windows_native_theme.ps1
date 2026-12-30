# F10-15. This script is exclusively for a fresh windows-2025 hosted job.
# The child reads the real Win32 platform palette in a new desktop process.
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:GITHUB_RUN_ID -notmatch '^[0-9]+$' -or
    -not [System.IO.Path]::IsPathFullyQualified($env:RUNNER_TEMP) -or
    -not [System.IO.Path]::IsPathFullyQualified($env:GITHUB_WORKSPACE) -or
    $PSCommandPath -ne (Join-Path $env:GITHUB_WORKSPACE 'tests\PickerChecks\windows_native_theme.ps1') -or
    [Environment]::OSVersion.Version.Build -lt 26100 -or $env:FLYPIN_NATIVE_THEME_CASE) {
    throw 'Requires a disposable hosted Windows 2025 runner'
}
$assembly = Join-Path $env:RUNNER_TEMP 'theme-build\bin\FlyPin.Save\release\FlyPin.Save.dll'
$proof = Join-Path $env:RUNNER_TEMP 'flypin-theme-proof'
$session = Join-Path $env:RUNNER_TEMP 'flypin-theme-session'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf) -or
    (Test-Path -LiteralPath $session) -or (Test-Path -LiteralPath $proof)) {
    throw 'Expected a new isolated theme build and unused profile'
}
$null = New-Item -ItemType Directory -Path $proof
$log = Join-Path $proof 'checks.txt'
if ($env:FLYPIN_CAPTION_ONLY) {
    if ($env:FLYPIN_CAPTION_ONLY -cne '1') { throw 'Unexpected caption mode' }
    Add-Content -LiteralPath $log -Value 'F10-15 isolated caption only, no system appearance changes'
    try {
        $env:FLYPIN_NATIVE_THEME_CASE = $env:GITHUB_RUN_ID
        & dotnet $assembly
        if ($LASTEXITCODE -ne 0 -or (Get-Content -LiteralPath $log -Tail 1) -cne 'PASS') {
            throw 'Native caption verification did not pass'
        }
    }
    finally { $env:FLYPIN_NATIVE_THEME_CASE = $null }
    return
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ThemeNotice {
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w,
        string l, uint flags, uint timeout, out IntPtr result);
    public static void Refresh() {
        IntPtr result;
        SendMessageTimeout((IntPtr)0xffff, 0x1a, IntPtr.Zero, "ImmersiveColorSet", 2, 300, out result);
    }
}
'@

$parent = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Themes', $true)
if ($null -eq $parent) { throw 'No native Windows Themes profile available' }
$key = $parent.OpenSubKey('Personalize', $true)
$created = $null -eq $key
$before = @{}
$names = 'AppsUseLightTheme','SystemUsesLightTheme'
$changed = [System.Collections.Generic.List[string]]::new()
try {
    if ($created) { $key = $parent.CreateSubKey('Personalize') }
    foreach ($name in $names) {
        $before[$name] = $key.GetValue($name)
        if ($null -ne $before[$name] -and
            ($key.GetValueKind($name) -ne 'DWord' -or $before[$name] -notin 0,1)) {
            throw "Unexpected Windows personalization value $name"
        }
    }
    foreach ($name in $names) {
        if ($before[$name] -ne 0) {
            $changed.Add($name)
            $key.SetValue($name, 0, [Microsoft.Win32.RegistryValueKind]::DWord)
        }
        if ($key.GetValue($name) -ne 0) { throw "Windows dark setting unavailable for $name" }
    }
    [ThemeNotice]::Refresh()
    Start-Sleep -Milliseconds 900
    Add-Content -LiteralPath $log -Value 'F10-15 hosted HKCU app and shell dark values read back before process launch'
    $env:FLYPIN_NATIVE_THEME_CASE = $env:GITHUB_RUN_ID
    & dotnet $assembly
    if ($LASTEXITCODE -ne 0) { throw "Native theme observation failed with exit $LASTEXITCODE" }
    if ((Get-Content -LiteralPath $log -Tail 1) -cne 'PASS') { throw 'Missing theme verification result' }
}
finally {
    $env:FLYPIN_NATIVE_THEME_CASE = $null
    $failures = @()
    foreach ($name in $changed) {
        try {
            if ($null -eq $before[$name]) { $key.DeleteValue($name, $false) }
            else { $key.SetValue($name, $before[$name], [Microsoft.Win32.RegistryValueKind]::DWord) }
            if ($key.GetValue($name) -ne $before[$name]) { throw 'Restoration mismatch' }
        }
        catch { $failures += $name }
    }
    if ($null -ne $key) {
        $empty = $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0
        $key.Dispose()
        if ($created -and $empty) { $parent.DeleteSubKey('Personalize', $false) }
    }
    $parent.Dispose()
    [ThemeNotice]::Refresh()
    if ($failures.Count -gt 0) { throw "Windows personalization restoration failed for $failures" }
    Add-Content -LiteralPath $log -Value 'F10-15 restored and checked original app and shell settings'
}

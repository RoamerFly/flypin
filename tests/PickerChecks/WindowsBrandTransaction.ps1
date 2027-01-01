#Requires -Version 7.0
# Exercise the C# file transaction only. All four ownership modes use
# inert synthetic files. No NSIS, registry, shell links or app launches.
param([Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Requires Windows x64' }
$base = [IO.Path]::GetFullPath($OutDir, $PWD.Path)
if ((Test-Path -LiteralPath $base) -or $base.Length -gt 154 -or $base -match '[,\r\n]') {
    throw 'Select a fresh short directory'
}
for ($dir = [IO.DirectoryInfo]::new($base).Parent; $null -ne $dir; $dir = $dir.Parent) {
    if ($dir.Exists -and $dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Linked fixture directory'
    }
}
$null = New-Item -ItemType Directory -Path $base
$payload = Join-Path $base 'payload'
$null = New-Item -ItemType Directory -Path (Join-Path $payload 'env\bin') -Force
$manifest = Join-Path $base 'files.txt'
$report = Join-Path $base 'checks.txt'
# The transaction allowlist includes env only when it has a shipped component.
foreach ($file in 'FlyPin.exe','FlyPin.Save.dll','env\bin\node.exe','Uninstall.exe') {
    [IO.File]::WriteAllText("$payload\$file","inert payload $file")
    if ($file -ne 'Uninstall.exe') {
        "$file|$((Get-FileHash -LiteralPath "$payload\$file").Hash)" | Add-Content -LiteralPath $manifest -Encoding utf8
    }
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../../scripts/InstallTransaction.cs").Path
$helpers = @{}
foreach ($brand in 'desktop','classic') {
    $symbols = 'DESKTOP_BUILD;INSTALL_TEST'
    if ($brand -eq 'classic') { $symbols += ';CLASSIC_IDENTITY' }
    $helpers[$brand] = Join-Path $base "$brand.exe"
    & $compiler /nologo /platform:x64 /target:exe "/define:$symbols" "/resource:$manifest,files" "/out:$($helpers[$brand])" $source
    if ($LASTEXITCODE) { throw "Cannot compile $brand transaction helper" }
}
function Invoke-BrandTransaction([string]$Brand, [string]$Mode, [string]$Target, [int]$Expected,
                                 [switch]$Removal, [switch]$Interrupt) {
    if ([IO.Path]::GetDirectoryName($Target) -cne $base -or
        (Test-Path -LiteralPath $Target) -and (Get-Item -LiteralPath $Target).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected transaction target'
    }
    $command = [Diagnostics.ProcessStartInfo]::new($helpers[$Brand])
    $command.UseShellExecute = $false
    $command.CreateNoWindow = $true
    $command.RedirectStandardError = $true
    $command.WorkingDirectory = $base
    $command.ArgumentList.Add($(if ($Removal) { '--check-removal' } else { $payload }))
    $command.ArgumentList.Add($Target + '\.')
    $command.ArgumentList.Add($Mode)
    $null = $command.Environment.Remove('FLYPIN_TEST_EXIT_AFTER')
    if ($Interrupt) { $command.Environment['FLYPIN_TEST_EXIT_AFTER'] = 'FlyPin.exe' }
    $child = [Diagnostics.Process]::Start($command)
    try {
        if (!$child.WaitForExit(12000)) { throw 'Transaction timed out' }
        if ($child.ExitCode -ne $Expected) {
            throw "$Brand $Mode $Target returned $($child.ExitCode): $($child.StandardError.ReadToEnd())"
        }
    } finally { $child.Dispose() }
}
foreach ($brand in 'desktop','classic') {
    $prefix = if ($brand -eq 'classic') { 'classic-' } else { '' }
    $other = if ($brand -eq 'classic') { 'desktop' } else { 'classic' }
    $otherPrefix = if ($other -eq 'classic') { 'classic-' } else { '' }
    foreach ($mode in 'registered','isolated') {
        $identity = $prefix + $mode
        $target = Join-Path $base $identity
        # Simulate data retained after uninstall. Neither folder is payload.
        foreach ($name in 'data','temp') {
            $null = New-Item -ItemType Directory -Path "$target\env\$name" -Force
            [IO.File]::WriteAllText("$target\env\$name\保留","keep-$name")
        }
        Invoke-BrandTransaction $brand $identity $target 0
        Invoke-BrandTransaction $brand $identity $target 0 -Removal
        Invoke-BrandTransaction $other $identity $target 2
        Invoke-BrandTransaction $other ($otherPrefix + $mode) $target 1
        Invoke-BrandTransaction $other ($otherPrefix + $mode) $target 1 -Removal
        $wrong = if ($mode -eq 'registered') { 'isolated' } else { 'registered' }
        Invoke-BrandTransaction $brand ($prefix + $wrong) $target 1
        Invoke-BrandTransaction $brand ($prefix + $wrong) $target 1 -Removal
        if ([IO.File]::ReadAllText("$target\.flypin-desktop-install") -cne $identity -or
            [IO.File]::ReadAllText("$target\env\data\保留") -cne 'keep-data' -or
            [IO.File]::ReadAllText("$target\env\temp\保留") -cne 'keep-temp') { throw 'Ownership or retained files changed' }
        "F12-01 $identity retained data and temp, rejects foreign brand and mode on install and removal" |
            Add-Content -LiteralPath $report
    }
}
foreach ($kind in 'legacy','portable','unknown') {
    $target = Join-Path $base $kind
    $null = New-Item -ItemType Directory -Path $target
    $names = switch ($kind) {
        legacy { 'FlyPin.exe'; 'Uninstall.exe' }
        portable { 'FlyPin.exe'; 'FlyPin.Save.dll' }
        unknown { 'unrelated.txt' }
    }
    foreach ($name in $names) { [IO.File]::WriteAllText("$target\$name",$kind) }
    Invoke-BrandTransaction classic classic-registered $target 1
    Invoke-BrandTransaction classic classic-isolated $target 1
    if (@(Get-ChildItem -LiteralPath $target -Force).Count -ne @($names).Count) { throw "Changed $kind contents" }
    foreach ($name in $names) {
        if ([IO.File]::ReadAllText("$target\$name") -cne $kind) { throw "Changed $kind file" }
    }
    "F12-01 classic rejected $kind tree without replacement" | Add-Content -LiteralPath $report
}
$target = Join-Path $base 'interrupted'
Invoke-BrandTransaction classic classic-isolated $target 86 -Interrupt
$journal = "$target\.flypin-install\pending"
$prior = (Get-FileHash -LiteralPath $journal).Hash
Invoke-BrandTransaction desktop isolated $target 1
if ((Get-FileHash -LiteralPath $journal).Hash -cne $prior) { throw 'Foreign recovery touched the journal' }
Invoke-BrandTransaction classic classic-isolated $target 0
if ([IO.File]::ReadAllText("$target\.flypin-desktop-install") -cne 'classic-isolated' -or
    [IO.File]::ReadAllText("$target\FlyPin.exe") -cne 'inert payload FlyPin.exe' -or
    (Test-Path -LiteralPath "$target\.flypin-install")) { throw 'Owned recovery failed' }
'F12-01 interrupted initial transaction can only be recovered by its owner','PASS' | Add-Content -LiteralPath $report
Get-Content -LiteralPath $report

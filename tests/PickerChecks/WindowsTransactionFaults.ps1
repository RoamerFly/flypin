#Requires -Version 7.0
# Failure injection only in an isolated copy of the desktop install transaction.
# No NSIS execution or registration. All inputs and target files are generated.
param([Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{7}$')][string]$Build)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Requires Windows' }
$records = Join-Path $PSScriptRoot "../../artifacts/verification/restore101/win-$Build"
$parent = (Resolve-Path -LiteralPath (Join-Path $env:TEMP "FlyPin-restore101-win-$Build")).Path
$actual = (Get-Content -LiteralPath "$records/path.txt" -Raw).Trim()
if ($actual -ne $parent) { throw 'Unexpected build location' }
$cs = [IO.File]::ReadAllText("$parent/src/scripts/InstallTransaction.cs")
$source = [IO.File]::ReadAllText("$PSScriptRoot/../../scripts/InstallTransaction.cs")
if ($cs.Replace("`r`n","`n") -cne $source.Replace("`r`n","`n")) { throw 'Different installer helper' }
$point = 'input.CopyTo(output);'
if (($cs.Split($point,[StringSplitOptions]::None)).Count -ne 2) { throw 'Unexpected write path' }
$patched = $cs.Replace($point, @'
if (f.Name == Environment.GetEnvironmentVariable("FLYPIN_TEST_FULL"))
                {
                    output.WriteByte((byte)input.ReadByte());
                    output.Flush(true);
                    throw new IOException("fixture-disk-full", unchecked((int)0x80070070));
                }
                input.CopyTo(output);
'@)
if (Test-Path -LiteralPath "$records/faults/checks.txt") { throw 'Existing fault run' }
$evidence = (New-Item -ItemType Directory -Path "$records/faults" -Force).FullName
$area = (New-Item -ItemType Directory -Path "$parent/transaction-faults-$([guid]::NewGuid().ToString('N'))").FullName
$root = Join-Path $area '临时 目录'
$stage = Join-Path $area '输入样例'
$files = 'FlyPin.exe','env\recorder\FlyPin.Recording.dll','FlyPin.Save.dll'
function Get-FlyPinTestTree {
    return (Get-ChildItem -LiteralPath $root -File -Force -Recurse | Sort-Object FullName | ForEach-Object {
        "$($_.FullName) $((Get-FileHash -LiteralPath $_).Hash)"
    }) -join '|'
}
function Write-FlyPinFixtureFile([string]$Path,[string]$Value) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Path))
    [IO.File]::WriteAllText($Path, $Value)
}
foreach ($name in ($files + 'Uninstall.exe')) {
    Write-FlyPinFixtureFile "$stage/$name" "candidate $name"
    Write-FlyPinFixtureFile "$root/$name" "old $name"
}
Write-FlyPinFixtureFile "$root/.flypin-desktop-install" 'isolated'
Write-FlyPinFixtureFile "$root/env/data/选区.xml" '<selection id="3" />'
Write-FlyPinFixtureFile "$root/env/temp/未完成.part" 'retain'
$before = Get-FlyPinTestTree
$files | ForEach-Object { "$_|$((Get-FileHash -LiteralPath "$stage/$_").Hash)" } |
    Set-Content -LiteralPath "$area/files" -Encoding utf8NoBOM
$patched | Set-Content -LiteralPath "$area/injected.cs" -Encoding utf8BOM
$helper = Join-Path $area 'fixture.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 '/define:INSTALL_TEST;DESKTOP_BUILD' "/resource:$area\files,files" "/out:$helper" "$area\injected.cs"
if ($LASTEXITCODE) { throw 'Cannot compile desktop transaction fixture' }
function Invoke-FlyPinFault([int]$Expected,[string]$ExitAfter,[string]$Full) {
    $p = [Diagnostics.ProcessStartInfo]::new($helper)
    $p.UseShellExecute = $false
    $p.CreateNoWindow = $true
    $p.RedirectStandardError = $true
    $p.WorkingDirectory = $area
    $p.ArgumentList.Add($stage)
    $p.ArgumentList.Add($root + '\.')
    $p.ArgumentList.Add('isolated')
    $p.Environment['FLYPIN_TEST_EXIT_AFTER'] = $ExitAfter
    $p.Environment['FLYPIN_TEST_FULL'] = $Full
    $child = [Diagnostics.Process]::Start($p)
    try {
        if (!$child.WaitForExit(16000)) { throw 'Test transaction timeout' }
        $reason = $child.StandardError.ReadToEnd().Trim()
        if ($child.ExitCode -ne $Expected -or ($Full -and $reason -ne 'fixture-disk-full')) {
            throw "Unexpected exit $($child.ExitCode) $reason"
        }
    } finally { $child.Dispose() }
}
@(
    "Desktop installer source $((Get-FileHash -LiteralPath "$parent/src/scripts/InstallTransaction.cs").Hash)"
    "Fixture source $((Get-FileHash -LiteralPath "$area/injected.cs").Hash)"
    "Scratch tree $area"
) | Set-Content -LiteralPath "$evidence/checks.txt"
Invoke-FlyPinFault 86 'env\recorder\FlyPin.Recording.dll' ''
if (!(Test-Path -LiteralPath "$root/.flypin-install/pending") -or (Test-Path -LiteralPath "$root/FlyPin.exe")) {
    throw 'Interruption point not reached'
}
'PASS forced helper exit after recorder swap; launcher offline, journal available' | Add-Content -LiteralPath "$evidence/checks.txt"
Invoke-FlyPinFault 1 '' 'FlyPin.Save.dll'
if ((Get-FlyPinTestTree) -cne $before -or (Test-Path -LiteralPath "$root/.flypin-install")) { throw 'Disk-full rollback mismatch' }
'PASS next process rolled back interrupted swap, then rejected a partial write with simulated disk-full error, restored original tree byte for byte' |
    Add-Content -LiteralPath "$evidence/checks.txt"
Invoke-FlyPinFault 0 '' ''
foreach ($name in ($files + 'Uninstall.exe')) {
    if ((Get-FileHash -LiteralPath "$root/$name").Hash -ne (Get-FileHash -LiteralPath "$stage/$name").Hash) { throw $name }
}
if ([IO.File]::ReadAllText("$root/env/data/选区.xml") -cne '<selection id="3" />' -or
    [IO.File]::ReadAllText("$root/env/temp/未完成.part") -cne 'retain' -or
    [IO.File]::ReadAllText("$root/.flypin-desktop-install") -cne 'isolated' -or
    (Test-Path -LiteralPath "$root/.flypin-install") -or (Test-Path -LiteralPath "$root/.flypin-install.lock")) {
    throw 'Retry altered profile or left intermediate state'
}
'PASS fresh process retries successfully; test data, working file and isolated marker preserved' | Add-Content -LiteralPath "$evidence/checks.txt"
'PASS' | Add-Content -LiteralPath "$evidence/checks.txt"
Get-Content -LiteralPath "$evidence/checks.txt"

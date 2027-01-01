#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$base = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "../artifacts/verification/setup-$([guid]::NewGuid().ToString('N'))")).FullName
$source = Join-Path $base '候选 文件'
$root = Join-Path $base '安装 目录'
$work = Join-Path $root '.flypin-install'
$helper = Join-Path $base 'apply.exe'
$manifest = Join-Path $base 'files.txt'
$files = 'FlyPin.exe','env\bin\ffmpeg.exe','env\bin\node.exe','env\ocr\ocr.cjs','Uninstall.exe'
foreach ($path in $root,$source) {
    foreach ($name in $files) {
        $target = Join-Path $path $name
        [void][IO.Directory]::CreateDirectory((Split-Path $target))
        if ($path -eq $root -and $name -eq 'env\bin\ffmpeg.exe') { continue }
        [IO.File]::WriteAllText($target,"$path $name")
    }
}
foreach ($name in 'env\data\设置.xml','env\temp\未完成.part.mkv','外部资料.txt') {
    $target = Join-Path $root $name
    [void][IO.Directory]::CreateDirectory((Split-Path $target))
    [IO.File]::WriteAllText($target,"original $name")
}
$files | Where-Object { $_ -ne 'Uninstall.exe' } | ForEach-Object {
    "$_|$((Get-FileHash -LiteralPath (Join-Path $source $_)).Hash)"
} | Set-Content -LiteralPath $manifest -Encoding utf8
$cs = (Resolve-Path -LiteralPath "$PSScriptRoot/../scripts/InstallTransaction.cs").Path
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /define:INSTALL_TEST "/resource:$manifest,files" "/out:$helper" $cs
if ($LASTEXITCODE) { throw 'Helper build failed' }

function Get-Snapshot {
    (Get-ChildItem -LiteralPath $root -File -Force -Recurse | Sort-Object FullName | ForEach-Object {
        "$($_.FullName) $((Get-FileHash -LiteralPath $_.FullName).Hash)"
    }) -join '|'
}
function Invoke-Transaction([int]$Expected, [string]$After = '') {
    $p = [Diagnostics.ProcessStartInfo]::new($helper)
    $p.UseShellExecute = $false
    $p.CreateNoWindow = $true
    $p.ArgumentList.Add($source)
    $p.ArgumentList.Add($root + '\.')
    $p.Environment['FLYPIN_TEST_EXIT_AFTER'] = $After
    $proc = [Diagnostics.Process]::Start($p)
    if (!$proc.WaitForExit(20000)) { $proc.Kill(); throw 'Setup timed out' }
    if ($proc.ExitCode -ne $Expected) { throw "Expected $Expected, received $($proc.ExitCode)" }
    $proc.Dispose()
}
$before = Get-Snapshot
function Assert-Original {
    if ((Get-Snapshot) -ne $before -or (Test-Path -LiteralPath $work)) { throw 'Rollback mismatch' }
}
$locked = [IO.File]::Open("$root/env/bin/node.exe",'Open','Read','Read')
try { Invoke-Transaction 1 } finally { $locked.Dispose() }
Assert-Original
'PASS locked component rolls back old launcher and newly introduced encoder'

$ocr = Join-Path $source 'env/ocr/ocr.cjs'
$bytes = [IO.File]::ReadAllBytes($ocr)
foreach ($name in $files) {
    Invoke-Transaction 86 $name
    if (!(Test-Path "$work/pending") -or (Test-Path "$root/FlyPin.exe")) { throw "Not interrupted at $name" }
    # The next attempt must roll back even when the new package is broken.
    [IO.File]::WriteAllText($ocr,'truncated')
    Invoke-Transaction 1
    Assert-Original
    [IO.File]::WriteAllBytes($ocr,$bytes)
    "PASS interrupted after $name, restored before refusing damaged payload"
}

# Repeat a rollback after part of it already succeeded.
Invoke-Transaction 86 'Uninstall.exe'
$held = [IO.File]::Open("$root/env/bin/node.exe",'Open','Read','Read')
try { Invoke-Transaction 1 } finally { $held.Dispose() }
if (!(Test-Path "$work/pending") -or (Test-Path "$root/FlyPin.exe") -or
    [IO.File]::ReadAllText("$root/Uninstall.exe") -ne "$root Uninstall.exe") { throw 'Expected partial rollback' }
[IO.File]::WriteAllText($ocr,'damaged')
Invoke-Transaction 1
Assert-Original
[IO.File]::WriteAllBytes($ocr,$bytes)
'PASS rollback resumed after second interruption'

# A held lock must exclude another attempt without leaving a half-written package.
$lock = [IO.FileStream]::new("$root/.flypin-install.lock",'CreateNew','Write','None',1,[IO.FileOptions]::DeleteOnClose)
try { Invoke-Transaction 1 } finally { $lock.Dispose() }
Assert-Original
'PASS competing installation refused'

$lockPath = Join-Path $root '.flypin-install.lock'
[IO.File]::WriteAllText($lockPath,'foreign')
$paused = Get-Snapshot
Invoke-Transaction 1
if ((Get-Snapshot) -ne $paused) { throw 'Nonempty lock file changed' }
Remove-Item -LiteralPath $lockPath
'PASS nonempty foreign lock preserved'

Invoke-Transaction 86 'env\bin\node.exe'
[IO.File]::WriteAllBytes($lockPath,[byte[]]@())
[IO.File]::WriteAllText($ocr,'damaged')
Invoke-Transaction 1
Assert-Original
[IO.File]::WriteAllBytes($ocr,$bytes)
'PASS abandoned empty lock recovered pending installation'

Invoke-Transaction 86 'env\bin\node.exe'
$changed = "$root/env/bin/node.exe"
$saved = [IO.File]::ReadAllBytes($changed)
[IO.File]::WriteAllText($changed,'changed since interruption')
$paused = Get-Snapshot
Invoke-Transaction 1
if ((Get-Snapshot) -ne $paused) { throw 'Overwrote a modified destination' }
[IO.File]::WriteAllBytes($changed,$saved)
'PASS subsequent changes to a replaced file preserved'
$foreign = Join-Path $work '保留.txt'
[IO.File]::WriteAllText($foreign,'retain')
$paused = Get-Snapshot
Invoke-Transaction 1
if ((Get-Snapshot) -ne $paused) { throw 'Unrecognized work file changed' }
Remove-Item -LiteralPath $foreign
Invoke-Transaction 0
foreach ($name in $files) {
    if ((Get-FileHash "$source/$name").Hash -ne (Get-FileHash "$root/$name").Hash) { throw "Wrong $name" }
}
foreach ($name in 'env\data\设置.xml','env\temp\未完成.part.mkv','外部资料.txt') {
    if ([IO.File]::ReadAllText("$root/$name") -ne "original $name") { throw "Modified $name" }
}
if (Test-Path $work) { throw 'Staging area left behind' }
"PASS foreign file retained, retry succeeded, data untouched. Evidence: $base"

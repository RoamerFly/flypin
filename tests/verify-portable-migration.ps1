#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$LegacyZip,
    [Parameter(Mandatory)][string]$CandidateZip,
    [switch]$CheckBundled
)
$ErrorActionPreference = 'Stop'
function Resolve-CheckedPackage([string]$Path) {
    $archive = Get-Item -LiteralPath $Path
    $expected = @(Get-Content -LiteralPath (Join-Path $archive.DirectoryName 'SHA256SUMS.txt') |
        Where-Object { $_ -match ('^[0-9a-f]{64}\s+\*?' + [regex]::Escape($archive.Name) + '$') })
    if ($expected.Count -ne 1 -or (Get-FileHash -LiteralPath $archive.FullName).Hash -ne $expected[0].Substring(0,64)) {
        throw "Package checksum mismatch: $Path"
    }
    $archive.FullName
}
function Rename-TestFolder([string]$Source, [string]$Name) {
    # A recently exited process can briefly retain its image handle.
    for ($attempt = 0; ; $attempt++) {
        try {
            Rename-Item -LiteralPath $Source -NewName $Name -ErrorAction Stop
            return
        } catch {
            if ($attempt -ge 20 -or !(Test-Path -LiteralPath $Source)) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
}
function Get-TreeHashes([string]$Path) {
    $files = [ordered]@{}
    Get-ChildItem -LiteralPath $Path -Force -File -Recurse | Sort-Object FullName | ForEach-Object {
        $files[[IO.Path]::GetRelativePath($Path,$_.FullName)] = (Get-FileHash -LiteralPath $_.FullName).Hash
    }
    $files
}
function Assert-Files([string]$Path, $Expected) {
    foreach ($name in $Expected.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $Path $name)).Hash -ne $Expected[$name]) {
            throw "Changed file: $name"
        }
    }
}
$old = Resolve-CheckedPackage $LegacyZip
$new = Resolve-CheckedPackage $CandidateZip
$base = Join-Path $PSScriptRoot "../artifacts/verification/migrate-$([guid]::NewGuid().ToString('N'))"
$base = [IO.Path]::GetFullPath($base)
$live = Join-Path $base '便携 应用'
$backup = Join-Path $base '原目录'
$next = Join-Path $base '完整包'
Expand-Archive -LiteralPath $old -DestinationPath $live
Expand-Archive -LiteralPath $new -DestinationPath $next
$legacyVersion = (Get-Item "$live/FlyPin.exe").VersionInfo.FileVersion
if ($legacyVersion -eq '1.0.0.0') {
    if ((Test-Path "$live/env/bin/ffmpeg.exe") -or !(Test-Path "$live/env/lib/NAudio.dll")) {
        throw 'Expected original 1.0.0 package without FFmpeg'
    }
} elseif ($legacyVersion -eq '1.0.1.0') {
    if (!(Test-Path "$live/env/bin/ffmpeg.exe")) { throw 'Expected bundled encoder in 1.0.1' }
} else { throw "Unexpected legacy version $legacyVersion" }
if ([version](Get-Item "$next/FlyPin.exe").VersionInfo.FileVersion -le [version]$legacyVersion) {
    throw 'Expected bundled runtime candidate'
}
foreach ($dir in 'env/data','env/temp') {
    if (Get-ChildItem -LiteralPath "$next/$dir" -Force) { throw "Unexpected packaged data: $dir" }
}
$payload = Get-TreeHashes $next
New-Item -ItemType Directory -Path "$live/env/data/历史 图片","$live/env/temp/未完成" -Force | Out-Null
Set-Content -LiteralPath "$live/env/data/历史 图片/note.txt" -Value '旧记录'
$partial = 'env/temp/未完成/pending.part.mkv'
if ($CheckBundled) {
    . "$PSScriptRoot/Invoke-BundledChecks.ps1"
    $worker = 'env/ocr/ocr.cjs'
    if ((Get-FileHash "$live/$worker").Hash -eq (Get-FileHash "$next/$worker").Hash -or
        (Get-FileHash "$next/$worker").Hash -ne (Get-FileHash "$PSScriptRoot/../runtime/ocr.cjs").Hash) {
        throw 'Expected an older OCR worker and a candidate matching current source'
    }
    Copy-Item -LiteralPath "$PSScriptRoot/fixtures/history-019.flypin" -Destination "$live/env/data/历史 图片/history.flypin"
    [IO.File]::WriteAllText("$live/env/data/settings.xml", '<Preferences><CheckUpdatesOnStartup>false</CheckUpdatesOnStartup><SaveFolder>历史 图片</SaveFolder></Preferences>')
    [IO.File]::WriteAllText("$live/env/data/update-startup.txt", '0')
    [IO.File]::WriteAllText("$live/env/data/update-skip.txt", '1.0.6')
    & "$next/env/bin/ffmpeg.exe" -nostdin -v error -f lavfi -i 'testsrc2=s=160x100:r=12:d=1' -c:v libx264 "$live/$partial"
    if ($LASTEXITCODE) { throw 'Could not create a partial recording fixture' }
} else { Set-Content -LiteralPath "$live/$partial" -Value 'unfinished fixture' }
$original = Get-TreeHashes $live
foreach ($dir in 'env/data','env/temp') {
    Copy-Item -LiteralPath "$live/$dir" -Destination "$next/env" -Recurse -Force
}
Get-ChildItem -LiteralPath $next -File -Recurse | ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($next,$_.FullName)
    if ($payload.Contains($relative)) {
        Set-Content -LiteralPath $_.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
    }
}
# Only swap directories created by this run. Keep both for inspection.
Rename-TestFolder $live '原目录'
Rename-TestFolder $next '便携 应用'
Assert-Files $live $payload
Assert-Files $backup $original
foreach ($dir in 'env/data','env/temp') {
    Assert-Files "$live/$dir" (Get-TreeHashes "$backup/$dir")
}
$encoder = "$live/env/bin/ffmpeg.exe"
if ($CheckBundled) {
    Invoke-BundledChecks $live "$base/after-migration"
    & $encoder -nostdin -v error -xerror -i "$live/$partial" -vf 'scale=1:1,format=gray' -fps_mode passthrough -f rawvideo "$base/partial.raw"
    if ($LASTEXITCODE -or (Get-Item "$base/partial.raw").Length -ne 12) { throw 'Retained recording unreadable' }
    foreach ($dir in 'env/data','env/temp') {
        Assert-Files "$live/$dir" (Get-TreeHashes "$backup/$dir")
    }
    "PASS $legacyVersion replaced OCR worker, preserved settings, history and 12 decodable MKV frames"
}
$movie = "$base/合成 录制.mp4"
& $encoder -nostdin -v error -f lavfi -i 'testsrc2=s=320x160:r=12:d=2' -f lavfi -i 'sine=f=800:r=48000:d=2' -c:v libx264 -c:a aac $movie
if ($LASTEXITCODE) { throw 'Bundled encode failed' }
& $encoder -nostdin -v error -xerror -i $movie -map 0:v -vf 'scale=1:1,format=gray' -fps_mode passthrough -f rawvideo "$base/video.raw" -map 0:a -ac 1 -ar 48000 -f s16le "$base/audio.raw"
if ($LASTEXITCODE -or (Get-Item "$base/video.raw").Length -ne 24 -or
    [Math]::Abs((Get-Item "$base/audio.raw").Length - 192000) -gt 2048) { throw 'Decoded recording incomplete' }
& "$live/env/bin/node.exe" --version
if ($LASTEXITCODE) { throw 'Bundled Node failed' }
Assert-Files $live $payload
Write-Output "PASS: full package, $($payload.Count) verified files, retained history and unfinished media, Node, 24 frames and 48 kHz audio"
Rename-TestFolder $live '候选副本'
Rename-TestFolder $backup '便携 应用'
Assert-Files $live $original
if ((Get-TreeHashes $live).Count -ne $original.Count) { throw 'Unexpected file after rollback' }
Write-Output "PASS: exact original $($original.Count) files after directory rollback. Evidence: $base"

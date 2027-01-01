#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$DownloadedZip,
    [Parameter(Mandatory)][string]$LocalZip,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$BuildRoot
)
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $DownloadedZip).Path
$expected = (Get-FileHash -LiteralPath $LocalZip).Hash
if ((Get-FileHash -LiteralPath $zip).Hash -ne $expected) { throw 'Download differs from local test build' }
function Assert-InternetZone([string]$File) {
    if ((Get-Content -LiteralPath $File -Stream Zone.Identifier) -notcontains 'ZoneId=3') {
        throw "Expected Internet zone: $File"
    }
}
Assert-InternetZone $zip
$base = (New-Item -ItemType Directory -Path $Output).FullName
$run = (New-Item -ItemType Directory -Path "$base/浏览器 下载").FullName
$shell = New-Object -ComObject Shell.Application
$source = $shell.NameSpace($zip)
$target = $shell.NameSpace($run)
if (!$source -or !$target) { throw 'Windows compressed folders unavailable' }
# Use the Windows Shell ZIP handler without modifying any extracted origin stream.
$target.CopyHere($source.Items(), 0x614)
$archive = [IO.Compression.ZipFile]::OpenRead($LocalZip)
try {
    $entries = @($archive.Entries | Where-Object Name)
    $until = [DateTime]::UtcNow.AddSeconds(90)
    foreach ($item in $entries) {
        $path = Join-Path $run $item.FullName
        do {
            if ([DateTime]::UtcNow -gt $until) { throw "Shell extraction timed out at $path" }
            Start-Sleep -Milliseconds 100
        } until ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-Item -LiteralPath $path).Length -eq $item.Length)
        $stream = $item.Open()
        try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw "Wrong extracted bytes: $path" }
        Assert-InternetZone $path
    }
    "PASS Windows Shell extracted $($entries.Count) matching files with original ZoneId=3"
} finally { $archive.Dispose() }
$exe = Join-Path $run 'FlyPin.exe'
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$BuildRoot/FlyPin.exe").Hash) {
    throw 'Unexpected launcher'
}
function Test-Components([string]$Phase) {
    $out = Join-Path $base $Phase
    Invoke-BundledChecks $run $out
    foreach ($item in $entries) { Assert-InternetZone (Join-Path $run $item.FullName) }
}
. "$PSScriptRoot/Invoke-BundledChecks.ps1"
Test-Components 'fresh'
$lib = (New-Item -ItemType Directory -Path "$run/env/lib").FullName
foreach ($name in 'NAudio.Core.dll','NAudio.Wasapi.dll','zxing.dll') {
    Copy-Item -LiteralPath "$BuildRoot/env/lib/$name" -Destination $lib
    Set-Content -LiteralPath "$lib/$name" -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
}
Test-Components 'old-dll'
foreach ($name in 'NAudio.Core.dll','NAudio.Wasapi.dll','zxing.dll') { Assert-InternetZone "$lib/$name" }
Assert-InternetZone $zip
"PASS download retained $expected, evidence $base"

#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$DownloadedZip,
    [Parameter(Mandatory)][string]$LocalZip,
    [Parameter(Mandatory)][string]$Output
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
    $until = [DateTime]::UtcNow.AddSeconds(120)
    foreach ($item in $entries) {
        $path = Join-Path $run $item.FullName
        do {
            if ([DateTime]::UtcNow -gt $until) { throw "Shell extraction timed out at $path" }
            if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-Item -LiteralPath $path).Length -eq $item.Length) { break }
            Start-Sleep -Milliseconds 100
        } while ($true)
        $stream = $item.Open()
        try { $hash = (Get-FileHash -InputStream $stream).Hash } finally { $stream.Dispose() }
        if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw "Wrong extracted bytes: $path" }
        Assert-InternetZone $path
    }
    foreach ($name in @('FlyPin.exe','FlyPin.Save.dll','env/recorder/NAudio.Wasapi.dll','env/bin/node.exe','env/bin/ffmpeg.exe')) {
        if (!(Test-Path -LiteralPath (Join-Path $run $name) -PathType Leaf)) { throw "Missing $name" }
    }
    "PASS Windows Shell extracted $($entries.Count) matching files with original ZoneId=3"
} finally { $archive.Dispose() }

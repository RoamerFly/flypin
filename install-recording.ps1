param([string]$ArchivePath)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $PSScriptRoot 'env'
$bin = (New-Item -ItemType Directory -Force (Join-Path $runtime 'bin')).FullName
$licenses = (New-Item -ItemType Directory -Force (Join-Path $runtime 'licenses')).FullName
$temp = (New-Item -ItemType Directory -Force (Join-Path $runtime 'temp')).FullName
$target = Join-Path $bin 'ffmpeg.exe'
if (Test-Path -LiteralPath $target) {
    Write-Output "Recording component already present at $target"
    return
}
$stage = (New-Item -ItemType Directory (Join-Path $temp ('ffmpeg-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    if (!$ArchivePath) {
        $archive = Join-Path $stage 'ffmpeg.7z'
        $upstream = 'https://github.com/GyanD/codexffmpeg/releases/download/8.1.1/ffmpeg-8.1.1-full_build.7z'
        $options = @('--fail','--location','--silent','--show-error','--retry','2',
            '--connect-timeout','15','--max-time','300','--output',$archive)
        if (!$env:HTTPS_PROXY -and !$env:ALL_PROXY) {
            $requestUri = [Uri]$upstream
            $configuredProxy = [Net.WebRequest]::GetSystemWebProxy().GetProxy($requestUri)
            if ($configuredProxy -and $configuredProxy -ne $requestUri) {
                $options += @('--proxy', $configuredProxy.GetLeftPart([UriPartial]::Authority))
            }
        }
        & curl.exe @options $upstream
        if ($LASTEXITCODE) { throw 'Download failed. Obtain the upstream 8.1.1 full .7z archive and pass it with -ArchivePath.' }
    } else {
        $archive = (Resolve-Path -LiteralPath $ArchivePath).Path
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne '5DF9759304B5714CC99FF46AF8A73D83217A51726524516FFB25501E754A5873') {
        throw 'FFmpeg download SHA-256 does not match the upstream archive.'
    }
    & tar.exe -xf $archive -C $stage --strip-components 1 'ffmpeg-8.1.1-full_build/bin/ffmpeg.exe' 'ffmpeg-8.1.1-full_build/LICENSE'
    if ($LASTEXITCODE) { throw 'Could not extract the pinned FFmpeg build.' }
    $candidate = Join-Path $stage 'bin/ffmpeg.exe'
    if ((Get-FileHash -LiteralPath $candidate).Hash -ne '09948D4CDD0650DA6FF5A87577469F2A218DC2615AE379F8F734D24C49DE0F73') {
        throw 'FFmpeg executable SHA-256 mismatch.'
    }
    Copy-Item -LiteralPath (Join-Path $stage 'LICENSE') -Destination (Join-Path $licenses 'FFmpeg-LICENSE.txt')
    [IO.File]::Move($candidate, $target)
    Write-Output "Recording component installed at $target"
} finally {
    if ($stage.StartsWith($temp.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}

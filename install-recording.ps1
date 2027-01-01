param([string]$ArchivePath)
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $PSScriptRoot 'env'
$bin = (New-Item -ItemType Directory -Force (Join-Path $runtime 'bin')).FullName
$licenses = (New-Item -ItemType Directory -Force (Join-Path $runtime 'licenses')).FullName
$temp = (New-Item -ItemType Directory -Force (Join-Path $runtime 'temp')).FullName
$target = Join-Path $bin 'ffmpeg.exe'
$notice = Join-Path $licenses 'FFmpeg-LICENSE.txt'
$encoderHash = '09948D4CDD0650DA6FF5A87577469F2A218DC2615AE379F8F734D24C49DE0F73'
$noticeHash = '8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903'
$repairNotice = $false
if (Test-Path -LiteralPath $target) {
    # A custom encoder has its own notices. Only repair our exact pinned build.
    if ((Get-FileHash -LiteralPath $target).Hash -ne $encoderHash -or
        ((Test-Path -LiteralPath $notice -PathType Leaf) -and (Get-FileHash -LiteralPath $notice).Hash -eq $noticeHash)) {
        Write-Output "Recording component already present at $target"
        return
    }
    $repairNotice = $true
}
$stage = (New-Item -ItemType Directory (Join-Path $temp ('ffmpeg-' + [guid]::NewGuid().ToString('N')))).FullName
try {
    if (!$ArchivePath) {
        $archive = Join-Path $stage 'ffmpeg.zip'
        $upstream = 'https://github.com/GyanD/codexffmpeg/releases/download/8.1.1/ffmpeg-8.1.1-full_build.zip'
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
        if ($LASTEXITCODE) { throw 'Download failed. Obtain the upstream 8.1.1 full ZIP archive and pass it with -ArchivePath.' }
    } else {
        $archive = (Resolve-Path -LiteralPath $ArchivePath).Path
    }
    $digest = (Get-FileHash -LiteralPath $archive).Hash
    $member = 'ffmpeg-8.1.1-full_build'
    if ($digest -eq '49B28C5F16ADDD40239A66949973458769B7056FB7752C30AC0D53389D09A552') {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [void](New-Item -ItemType Directory (Join-Path $stage 'bin'))
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            foreach ($entry in 'bin/ffmpeg.exe','LICENSE') {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("$member/$entry"),(Join-Path $stage $entry))
            }
        } finally { $zip.Dispose() }
    } elseif ($digest -eq '5DF9759304B5714CC99FF46AF8A73D83217A51726524516FFB25501E754A5873') {
        & tar.exe -xf $archive -C $stage --strip-components 1 "$member/bin/ffmpeg.exe" "$member/LICENSE"
        if ($LASTEXITCODE) { throw 'Could not extract the pinned 7z build. Use the upstream ZIP archive instead.' }
    } else {
        throw 'FFmpeg download SHA-256 does not match the upstream archive.'
    }
    $candidate = Join-Path $stage 'bin/ffmpeg.exe'
    if ((Get-FileHash -LiteralPath $candidate).Hash -ne $encoderHash) {
        throw 'FFmpeg executable SHA-256 mismatch.'
    }
    if ((Get-FileHash -LiteralPath (Join-Path $stage 'LICENSE')).Hash -ne $noticeHash) {
        throw 'FFmpeg license SHA-256 mismatch.'
    }
    Copy-Item -LiteralPath (Join-Path $stage 'LICENSE') -Destination $notice -Force
    if (!$repairNotice) { [IO.File]::Move($candidate, $target) }
    Write-Output "Recording component installed at $target"
} finally {
    if ($stage.StartsWith($temp.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}

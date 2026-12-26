param([string]$OutputPath,[switch]$PublicRelease)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = @(
    'FlyPin.exe', 'env/bin/ffmpeg.exe', 'env/bin/node.exe', 'env/licenses/NAudio-LICENSE.txt',
    'env/ocr/ocr.cjs', 'env/ocr/tesseract-core-lstm.js', 'env/ocr/tesseract-core-lstm.wasm',
    'env/ocr/models/chi_sim.traineddata', 'env/ocr/models/eng.traineddata', 'env/ocr/LICENSE',
    'env/licenses/FFmpeg-LICENSE.txt', 'env/licenses/Node-LICENSE.txt',
    'env/licenses/OCR-LICENSE.txt', 'env/licenses/ZXing-LICENSE.txt'
)
if ($PublicRelease) {
    $encoder = Join-Path $PSScriptRoot 'env/bin/ffmpeg.exe'
    if ((Get-FileHash -LiteralPath $encoder).Hash -ne '09948D4CDD0650DA6FF5A87577469F2A218DC2615AE379F8F734D24C49DE0F73') {
        throw 'Use install-recording.ps1 to prepare the verified FFmpeg build.'
    }
}
if (!$OutputPath) {
    $version = (Get-Item -LiteralPath (Join-Path $PSScriptRoot 'FlyPin.exe')).VersionInfo.FileVersion
    $version = ([version]$version).ToString(3)
    $variant = if ($PublicRelease) { 'portable' } else { 'full' }
    $folder = Join-Path $PSScriptRoot 'artifacts/releases'
    [void][IO.Directory]::CreateDirectory($folder)
    $OutputPath = Join-Path $folder "FlyPin-$version-Windows-x64-$variant.zip"
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
if (Test-Path -LiteralPath $output) { throw "Output already exists: $output" }
foreach ($file in $files) {
    if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)) { throw "Missing $file" }
}
$temp = "$output.$([guid]::NewGuid()).tmp"
try {
    $archive = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $PSScriptRoot $file),$file,[IO.Compression.CompressionLevel]::Fastest) | Out-Null
        }
        foreach ($dir in 'env/data/', 'env/temp/') { $archive.CreateEntry($dir) | Out-Null }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temp, $output)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
Get-Item -LiteralPath $output

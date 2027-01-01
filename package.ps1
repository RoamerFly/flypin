param([string]$OutputPath,[switch]$PublicRelease)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files = @(
    'env/licenses/FlyPin-LICENSE.txt', 'env/licenses/TRADEMARKS.md',
    'env/licenses/COMMERCIAL.md', 'env/licenses/THIRD_PARTY_NOTICES.md',
    'FlyPin.exe', 'env/bin/ffmpeg.exe', 'env/bin/node.exe', 'env/licenses/NAudio-LICENSE.txt',
    'env/ocr/ocr.cjs', 'env/ocr/tesseract-core-lstm.js', 'env/ocr/tesseract-core-lstm.wasm',
    'env/ocr/models/chi_sim.traineddata', 'env/ocr/models/eng.traineddata', 'env/ocr/LICENSE',
    'env/licenses/FFmpeg-LICENSE.txt', 'env/licenses/Node-LICENSE.txt',
    'env/licenses/OCR-LICENSE.txt', 'env/licenses/ZXing-LICENSE.txt'
)
$components = $files | Where-Object { $_ -match '^env/(bin|ocr)/' -and $_ -ne 'env/ocr/LICENSE' }
# A reused env can still have the 1.x Ms-PL notice or an old executable.
$app = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'FlyPin.exe')))
$resources = $app.GetManifestResourceNames()
if ($resources -contains 'FlyPin.NAudio.dll' -or $resources -notcontains 'FlyPin.NAudio.Core.dll' -or
    $resources -notcontains 'FlyPin.NAudio.Wasapi.dll') { throw 'Rebuild FlyPin with NAudio 2.x before packaging.' }
$notices = @{
    'FlyPin-LICENSE.txt' = 'LICENSE'
    'NAudio-LICENSE.txt' = 'third-party/prototype/NAudio.txt'
    'OCR-LICENSE.txt' = 'third-party/OCR-LICENSE.txt'
    'ZXing-LICENSE.txt' = 'third-party/ZXing-LICENSE.txt'
    'TRADEMARKS.md' = 'TRADEMARKS.md'
    'COMMERCIAL.md' = 'COMMERCIAL.md'
    'THIRD_PARTY_NOTICES.md' = 'THIRD_PARTY_NOTICES.md'
}
foreach ($name in $notices.Keys) {
    $original = Join-Path $PSScriptRoot $notices[$name]
    $staged = Join-Path $PSScriptRoot "env/licenses/$name"
    if ((Get-FileHash -LiteralPath $staged).Hash -ne (Get-FileHash -LiteralPath $original).Hash) {
        throw "Stale notice: $name. Run build.ps1 before packaging."
    }
}
foreach ($name in 'ffmpeg','node') {
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead((Join-Path $PSScriptRoot "env/bin/$name.exe")))
    try {
        if ($reader.ReadUInt16() -ne 0x5A4D) { throw "Invalid executable: $name" }
        $reader.BaseStream.Position = 60
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw "Expected Windows x64: $name"
        }
    } finally { $reader.Dispose() }
}
$encoder = Join-Path $PSScriptRoot 'env/bin/ffmpeg.exe'
if ((Get-FileHash -LiteralPath $encoder).Hash -eq '09948D4CDD0650DA6FF5A87577469F2A218DC2615AE379F8F734D24C49DE0F73') {
    $license = Join-Path $PSScriptRoot 'env/licenses/FFmpeg-LICENSE.txt'
    if ((Get-FileHash -LiteralPath $license).Hash -ne '8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903') {
        throw 'Incorrect FFmpeg license. Run install-recording.ps1 again.'
    }
} elseif ($PublicRelease) {
    throw 'Use install-recording.ps1 to prepare the verified FFmpeg build.'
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
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('env/bin/components.sha256').Open())
        try {
            foreach ($file in $components) {
                $hash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $file)).Hash
                $writer.WriteLine("$hash $file")
            }
        } finally { $writer.Dispose() }
        foreach ($dir in 'env/data/', 'env/temp/') { $archive.CreateEntry($dir) | Out-Null }
    } finally { $archive.Dispose() }
    [IO.File]::Move($temp, $output)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
Get-Item -LiteralPath $output

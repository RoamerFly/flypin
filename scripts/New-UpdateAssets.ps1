#requires -Version 7.0
param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$Version,
    [Parameter(Mandatory)][string]$ProgramPath,
    [Parameter(Mandatory)][string]$NotesPath,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$MinimumVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot '../release-notes/update-minimum-version.txt') -Raw).Trim(),
    [string]$PrivateKeyPath = (Join-Path $env:LOCALAPPDATA 'FlyPinRelease/update-signing-key.dpapi'),
    [string]$PublicKeyPath = (Join-Path $PSScriptRoot '../assets/update-public-key.xml')
)
$ErrorActionPreference = 'Stop'
if ($MinimumVersion -cnotmatch '^(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}$' -or
    @($MinimumVersion.Split('.') | Where-Object { [int]$_ -ge 65535 }).Count -or
    [version]$MinimumVersion -gt [version]$Version) {
    throw 'The minimum in-app update version must use three numeric components and cannot exceed the release version.'
}
$source = (Resolve-Path -LiteralPath $ProgramPath).Path
$notes = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesPath).Path).Trim()
if (!$notes -or $notes.Length -gt 22000) { throw 'The update requires release notes of at most 22000 characters.' }
$assembly = [Reflection.AssemblyName]::GetAssemblyName($source)
if ($assembly.Name -ne 'FlyPin' -or $assembly.Version.ToString(3) -ne $Version) { throw 'The program does not match the requested FlyPin version.' }
# Keep the same ordered component list as package.ps1 and ComponentRepair.Files.
$runtime = 'env/bin/ffmpeg.exe','env/bin/node.exe','env/ocr/ocr.cjs',
           'env/ocr/tesseract-core-lstm.js','env/ocr/tesseract-core-lstm.wasm',
           'env/ocr/models/chi_sim.traineddata','env/ocr/models/eng.traineddata'
$componentHashes = foreach ($file in $runtime) {
    (Get-FileHash -LiteralPath (Join-Path (Split-Path $source) $file) -Algorithm SHA256).Hash
}
$signedBytes = $null
$rsa = [Security.Cryptography.RSA]::Create()
$verifier = [Security.Cryptography.RSA]::Create()
try {
    if ($env:FLYPIN_UPDATE_SIGNING_KEY) {
        $signedBytes = [Convert]::FromBase64String($env:FLYPIN_UPDATE_SIGNING_KEY)
    } elseif (Test-Path -LiteralPath $PrivateKeyPath -PathType Leaf) {
        $signedBytes = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($PrivateKeyPath), $null, 'CurrentUser')
    } else { throw 'No FlyPin update signing key is available.' }
    $read = 0
    $rsa.ImportPkcs8PrivateKey($signedBytes, [ref]$read)
    $asset = "FlyPin-$Version-Windows-x64-update.exe"
    $size = (Get-Item -LiteralPath $source).Length
    if ($size -lt 1 -or $size -gt 64MB) { throw 'The program exceeds the updater asset limit.' }
    $payload = [ordered]@{
        schema = 1
        channel = 'windows-x64-portable'
        version = $Version
        minimumVersion = $MinimumVersion
        componentHashes = $componentHashes
        asset = $asset
        length = $size
        sha256 = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
        notes = $notes
    } | ConvertTo-Json -Compress
    $utf8 = [Text.UTF8Encoding]::new($false)
    $data = $utf8.GetBytes($payload)
    $signature = $rsa.SignData($data, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $verifier.FromXmlString([IO.File]::ReadAllText((Resolve-Path -LiteralPath $PublicKeyPath).Path))
    if (!$verifier.VerifyData($data, $signature, 'SHA256', [Security.Cryptography.RSASignaturePadding]::Pkcs1)) {
        throw 'The signing key does not match the embedded FlyPin public key.'
    }
    $catalog = [ordered]@{payload=[Convert]::ToBase64String($data); signature=[Convert]::ToBase64String($signature)} | ConvertTo-Json -Compress
    $directory = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName
    if ((Test-Path -LiteralPath (Join-Path $directory $asset)) -or (Test-Path -LiteralPath (Join-Path $directory 'latest.json'))) {
        throw 'Update assets already exist in the output directory.'
    }
    Copy-Item -LiteralPath $source -Destination (Join-Path $directory $asset)
    if ((Get-FileHash -LiteralPath (Join-Path $directory $asset)).Hash.ToLowerInvariant() -ne (ConvertFrom-Json $payload).sha256) {
        throw 'The copied update asset does not match the signed payload.'
    }
    [IO.File]::WriteAllText((Join-Path $directory 'latest.json'), $catalog, $utf8)
} finally {
    if ($signedBytes) { [Array]::Clear($signedBytes, 0, $signedBytes.Length) }
    $rsa.Dispose()
    $verifier.Dispose()
}

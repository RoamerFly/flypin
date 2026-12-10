#requires -Version 7.0
param(
    [string]$PrivateKeyPath = (Join-Path $env:LOCALAPPDATA 'FlyPinRelease/update-signing-key.dpapi'),
    [string]$PublicKeyPath = (Join-Path $PSScriptRoot '../assets/update-public-key.xml')
)
$ErrorActionPreference = 'Stop'
$privatePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PrivateKeyPath)
$publicPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublicKeyPath)
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path.TrimEnd('\') + '\'
if ($privatePath.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw 'The signing key belongs outside the repository.' }
if ((Test-Path -LiteralPath $privatePath) -or (Test-Path -LiteralPath $publicPath)) { throw 'A signing key already exists. Keep the existing key to preserve update compatibility.' }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $privatePath) | Out-Null
$rsa = [Security.Cryptography.RSA]::Create(3072)
try {
    $key = $rsa.ExportPkcs8PrivateKey()
    try {
        $protected = [Security.Cryptography.ProtectedData]::Protect($key, $null, 'CurrentUser')
        $stream = [IO.File]::Open($privatePath, 'CreateNew', 'Write')
        try {
            $stream.Write($protected, 0, $protected.Length)
        } finally { $stream.Dispose() }
    } finally { [Array]::Clear($key, 0, $key.Length) }
    [IO.File]::WriteAllText($publicPath, $rsa.ToXmlString($false))
} finally { $rsa.Dispose() }
Write-Output "Public key: $publicPath"

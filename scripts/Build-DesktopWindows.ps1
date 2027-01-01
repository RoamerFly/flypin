#Requires -Version 7.0
# Offline local packaging only. Never call the Windows legacy publishing workflow.
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$NodeArchives,
    [Parameter(Mandatory)][string]$PackageCache,
    [string]$Runtime = (Join-Path $PSScriptRoot '../env'),
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '0.0.8',
    [string]$DotNet = 'dotnet',
    [string]$Python = 'python',
    [string]$Compiler = 'makensis.exe',
    [string]$StagingDirectory,
    [switch]$ZipOnly,
    [switch]$ManagedBundle,
    [switch]$ClassicIdentity,
    [ValidatePattern('\A[0-9A-Fa-f]{40}\z')][string]$SignThumbprint
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Requires Windows x64' }
if ($ClassicIdentity -and $ZipOnly) { throw 'ClassicIdentity requires a desktop installer.' }

function Get-FlyPinSigningCertificate {
    param([Parameter(Mandatory)][string]$Thumbprint)
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint" -ErrorAction Stop
    $now = [DateTime]::Now
    if ($cert -isnot [Security.Cryptography.X509Certificates.X509Certificate2] -or
        $cert.Thumbprint -ine $Thumbprint -or !$cert.HasPrivateKey -or
        $now -lt $cert.NotBefore -or $now -ge $cert.NotAfter) {
        throw 'The specified signing certificate is missing, expired, not yet valid or has no private key.'
    }
    $codeSigning = $false
    foreach ($extension in $cert.Extensions) {
        if ($extension -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] -and
            $extension.EnhancedKeyUsages.Value -contains '1.3.6.1.5.5.7.3.3') {
            $codeSigning = $true
        }
    }
    if (!$codeSigning) { throw 'The selected certificate does not declare the Code Signing EKU.' }
    return $cert
}

function Set-FlyPinDesktopSignature {
    param(
        [Parameter(Mandatory)][string]$LiteralPath,
        [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate
    )
    # Do not inherit a timestamp server or other signing defaults from the profile.
    $PSDefaultParameterValues = @{}
    $target = Get-Item -LiteralPath $LiteralPath -Force -ErrorAction Stop
    if ($target -isnot [IO.FileInfo] -or !$target.Length -or $target.LinkType -or
        $target.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        $target.Name -cnotin 'FlyPin.Save.exe','FlyPin.Recording.exe','FlyPin.Host.exe',
            "FlyPin-Desktop-$Version-Windows-x64-installer.exe") {
        throw "Unexpected FlyPin signing target: $LiteralPath"
    }
    $signed = Microsoft.PowerShell.Security\Set-AuthenticodeSignature -LiteralPath $target.FullName -Certificate $Certificate -HashAlgorithm SHA256 -ErrorAction Stop
    if ($signed.Status -ne 'Valid' -or $signed.SignerCertificate.Thumbprint -ine $Certificate.Thumbprint) {
        throw "Signing failed for $($target.Name): $($signed.StatusMessage)"
    }
    $verified = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $target.FullName -ErrorAction Stop
    if ($verified.Status -ne 'Valid' -or $verified.SignatureType -ne 'Authenticode' -or
        $verified.SignerCertificate.Thumbprint -ine $Certificate.Thumbprint -or
        $null -ne $verified.TimeStamperCertificate) {
        throw "Signature verification failed for $($target.Name): $($verified.StatusMessage)"
    }
    Write-Host "Verified local Authenticode signature: $($target.Name)"
}

$project = Split-Path $PSScriptRoot -Parent
$out = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
$cache = (Resolve-Path -LiteralPath $PackageCache).Path
$archives = (Resolve-Path -LiteralPath $NodeArchives).Path
$assets = (Resolve-Path -LiteralPath $Runtime).Path
$zip = Join-Path $out "FlyPin-Desktop-$Version-Windows-x64-portable.zip"
$installer = Join-Path $out "FlyPin-Desktop-$Version-Windows-x64-installer.exe"
if ((Test-Path -LiteralPath $zip) -or (!$ZipOnly -and (Test-Path -LiteralPath $installer)) -or
    ($ManagedBundle -and (Test-Path -LiteralPath (Join-Path $out "FlyPin-Desktop-$Version-win-x64-managed.zip"))) -or
    (Test-Path -LiteralPath (Join-Path $out 'SHA256SUMS.txt'))) {
    throw 'Choose a fresh output directory.'
}
$signer = $null
if ($PSBoundParameters.ContainsKey('SignThumbprint')) {
    $signer = Get-FlyPinSigningCertificate -Thumbprint $SignThumbprint
}
$stageRoot = if ($StagingDirectory) { [IO.Path]::GetFullPath($StagingDirectory, $PWD.Path) } else { $out }
$work = Join-Path $stageRoot ('build-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work -Force | Out-Null
$previous = $env:NUGET_PACKAGES
try {
    $env:NUGET_PACKAGES = $cache
    $apps = @('Save','Recording')
    if ($ManagedBundle) { $apps += 'Host' }
    foreach ($app in $apps) {
        & $DotNet publish "$project/prototypes/$app" -c Release -r win-x64 --self-contained true --source $cache -p:NuGetAudit=false "-p:Version=$Version" -o "$work/$app"
        if ($LASTEXITCODE) { throw "Build failed for $app" }
        # The packager copies these bytes and renames FlyPin.Save.exe to FlyPin.exe.
        # The recorder must be signed before generating env/runtime-manifest.json.
        if ($null -ne $signer) {
            Set-FlyPinDesktopSignature -LiteralPath "$work/$app/FlyPin.$app.exe" -Certificate $signer
        }
    }
    & $Python -Bu -X utf8 "$project/prototypes/Save/build_windows.py" "$work/Save" "$work/Recording" $assets $archives $cache $out $Version
    if ($LASTEXITCODE) { throw "Packaging failed. Staging material retained at $work" }
    $files = @($zip)
    if (!$ZipOnly) {
        & "$PSScriptRoot/New-Installer.ps1" -Desktop -ClassicIdentity:$ClassicIdentity -PortableZip $zip -Compiler $Compiler -Python $Python
        if ($null -ne $signer) {
            Set-FlyPinDesktopSignature -LiteralPath $installer -Certificate $signer
        }
        $files += $installer
    }
    if ($ManagedBundle) {
        & $Python -Bu -X utf8 "$project/prototypes/Host/build_managed.py" $zip "$work/Host" $cache $out
        if ($LASTEXITCODE) { throw "Managed bundle failed. Staging material retained at $work" }
        $files += Join-Path $out "FlyPin-Desktop-$Version-win-x64-managed.zip"
    }
    $files | ForEach-Object { "$( (Get-FileHash -LiteralPath $_).Hash.ToLowerInvariant() )  $(Split-Path $_ -Leaf)" } |
        Set-Content -LiteralPath "$out/SHA256SUMS.txt" -Encoding utf8NoBOM
    Get-Content -LiteralPath "$out/SHA256SUMS.txt"
} finally {
    $env:NUGET_PACKAGES = $previous
}

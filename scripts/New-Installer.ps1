param(
    [Parameter(Mandatory)][string]$PortableZip,
    [string]$Compiler = 'makensis.exe',
    [switch]$Desktop,
    [string]$Python = 'python',
    [switch]$ClassicIdentity
)
$ErrorActionPreference = 'Stop'
if ($ClassicIdentity -and !$Desktop) { throw 'ClassicIdentity requires the desktop payload and transaction helper.' }
$zip = (Resolve-Path -LiteralPath $PortableZip).Path
$zipRoot = (Resolve-Path -LiteralPath (Split-Path -LiteralPath $zip)).ProviderPath
$stageName = 'nsis-' + [guid]::NewGuid().ToString('N')
$stage = [IO.Path]::GetFullPath((Join-Path $zipRoot $stageName))
$payload = Join-Path $stage 'payload'
$null = New-Item -ItemType Directory -Path $stage
try {
    Expand-Archive -LiteralPath $zip -DestinationPath $payload
    $version = ([version](Get-Item -LiteralPath "$payload/FlyPin.exe").VersionInfo.FileVersion).ToString(3)
    $product = if ($Desktop) { 'FlyPin-Desktop' } else { 'FlyPin' }
    $output = Join-Path (Split-Path $zip) "$product-$version-Windows-x64-installer.exe"
    $cleanup = Join-Path $stage 'cleanup.nsh'
    $entries = Get-ChildItem -LiteralPath $payload -Recurse -Force
    $defines = @()
    $options = @()
    if ($Desktop) {
        $defines = @('/DDESKTOP_BUILD')
        $options = @('/define:DESKTOP_BUILD')
        # Keep desktop asset names and verification. Only the registered
        # product identity and the installation ownership marker change.
        if ($ClassicIdentity) {
            $defines += '/DCLASSIC_IDENTITY'
            $options = @('/define:DESKTOP_BUILD;CLASSIC_IDENTITY')
            if ([version]$version -gt [version]'1.0.1') {
                $legacy = (Resolve-Path -LiteralPath "$PSScriptRoot/Legacy101.sha256").ProviderPath
                $options += '/define:LEGACY_UPGRADE', "/resource:$legacy,legacy101"
            }
        }
        foreach ($entry in $entries) {
            $path = $entry.FullName.Substring($payload.Length+1)
            if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
                $path -cnotmatch '^[a-zA-Z0-9_.() \\-]+$' -or
                $path -in 'Uninstall.exe','FlyPin.Save.exe' -or
                ($path -cnotmatch '^env(\\runtime-manifest\.json|\\(bin|licenses|notices|ocr|recorder)(\\.+)?)?$' -and
                ($entry.PSIsContainer -or $path -notmatch '^[a-zA-Z0-9_.-]+\.(dll|exe|pdb|json|txt|md|sha256)$'))) {
                throw "Unexpected desktop package entry: $path"
            }
        }
        # Build-time only. Do not turn an incomplete portable archive into a
        # validly hashed installer which can replace a working installation.
        & $Python -Bu -X utf8 "$PSScriptRoot/../prototypes/Save/windows_payload.py" $payload $version
        if ($LASTEXITCODE) { throw 'Desktop payload failed offline verification' }
        foreach ($name in 'FlyPin.Save.dll','FlyPin.Core.dll','env\recorder\FlyPin.Recording.dll') {
            $assembly = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $payload $name))
            if ($assembly.Name -cne [IO.Path]::GetFileNameWithoutExtension($name) -or
                $assembly.Version -ne [version]"$version.0") {
                throw "Desktop assembly name or version mismatch: $name"
            }
        }
    }
    $manifest = Join-Path $stage 'files.txt'
    $helper = Join-Path $stage 'InstallTransaction.exe'
    $files = foreach ($entry in $entries | Where-Object { !$_.PSIsContainer }) {
        $relative = $entry.FullName.Substring($payload.Length+1)
        if (!$Desktop -and $relative -cne 'FlyPin.exe' -and $relative -cnotmatch '^env\\(bin|licenses|ocr)\\[a-zA-Z0-9_.\\-]+$') {
            throw "Unexpected package file: $relative"
        }
        "$relative|$((Get-FileHash -LiteralPath $entry.FullName).Hash)"
    }
    if (!($files -cmatch '^FlyPin\.exe\|') -or !($files -cmatch '^env\\bin\\ffmpeg\.exe\|')) {
        throw 'Missing launcher or recording runtime'
    }
    @($files -cmatch '^FlyPin\.exe\|') + @($files -cnotmatch '^FlyPin\.exe\|' | Sort-Object) |
        Set-Content -LiteralPath $manifest -Encoding utf8
    $compilerPath = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compilerPath /nologo /target:winexe /platform:x64 @options "/out:$helper" "/resource:$manifest,files" (Join-Path $PSScriptRoot 'InstallTransaction.cs')
    if ($LASTEXITCODE) { throw 'Could not compile installation helper' }
    $lines = foreach ($entry in $entries | Sort-Object FullName -Descending) {
        $relative = $entry.FullName.Substring($payload.Length+1)
        if ($relative -in 'FlyPin.exe','env','env\data','env\temp') { continue }
        if ($relative -notmatch '^[a-zA-Z0-9_.() \\-]+$') { throw "Unexpected filename $relative" }
        $action = if ($entry.PSIsContainer) { 'RMDir' } else { 'Delete' }
        $action + ' "$INSTDIR\' + $relative + '"'
    }
    $lines | Set-Content -LiteralPath $cleanup -Encoding utf8BOM
    & $Compiler /V2 @defines "/DVERSION=$version" "/DPAYLOAD=$payload" "/DOUTPUT=$output" "/DCLEANUP=$cleanup" "/DHELPER=$helper" "$PSScriptRoot/FlyPin.nsi"
    if ($LASTEXITCODE) { throw "NSIS failed ($LASTEXITCODE)" }
    Get-Item -LiteralPath $output
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolvedStage = (Resolve-Path -LiteralPath $stage).ProviderPath
        $item = Get-Item -LiteralPath $resolvedStage -Force
        if ($item -isnot [IO.DirectoryInfo] -or $resolvedStage -cne $stage -or
            $item.Parent.FullName -cne $zipRoot -or $item.Name -cne $stageName -or
            $stageName -cnotmatch '\Ansis-[0-9a-f]{32}\z') {
            throw "Unexpected installer staging directory, retained: $resolvedStage"
        }
        for ($dir = $item; $null -ne $dir; $dir = $dir.Parent) {
            if ($dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                throw "Linked installer staging directory, retained: $resolvedStage"
            }
        }
        if (Get-ChildItem -LiteralPath $resolvedStage -Force -Recurse -Attributes ReparsePoint) {
            throw "Linked staging contents, retained: $resolvedStage"
        }
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}

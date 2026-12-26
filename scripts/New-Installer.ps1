param(
    [Parameter(Mandatory)][string]$PortableZip,
    [string]$Compiler = 'makensis.exe'
)
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $PortableZip).Path
$stage = Join-Path (Split-Path $zip) ('nsis-' + [guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'payload'
try {
    Expand-Archive -LiteralPath $zip -DestinationPath $payload
    $version = ([version](Get-Item "$payload/FlyPin.exe").VersionInfo.FileVersion).ToString(3)
    $output = Join-Path (Split-Path $zip) "FlyPin-$version-Windows-x64-installer.exe"
    $cleanup = Join-Path $stage 'cleanup.nsh'
    $entries = Get-ChildItem -LiteralPath $payload -Recurse
    $lines = foreach ($entry in $entries | Sort-Object FullName -Descending) {
        $relative = $entry.FullName.Substring($payload.Length+1)
        if ($relative -in 'FlyPin.exe','env','env\data','env\temp') { continue }
        if ($relative -notmatch '^[a-zA-Z0-9_.\\-]+$') { throw "Unexpected filename $relative" }
        $action = if ($entry.PSIsContainer) { 'RMDir' } else { 'Delete' }
        $action + ' "$INSTDIR\' + $relative + '"'
    }
    $lines | Set-Content -LiteralPath $cleanup -Encoding utf8BOM
    & $Compiler /V2 "/DVERSION=$version" "/DPAYLOAD=$payload" "/DOUTPUT=$output" "/DCLEANUP=$cleanup" "$PSScriptRoot/FlyPin.nsi"
    if ($LASTEXITCODE) { throw "NSIS failed ($LASTEXITCODE)" }
    Get-Item -LiteralPath $output
} finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}

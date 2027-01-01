param([Parameter(Mandatory)][string]$PortableZip, [switch]$Desktop)
$ErrorActionPreference = 'Stop'
$zip = (Resolve-Path -LiteralPath $PortableZip).Path
$app = Join-Path $PSScriptRoot "../artifacts/verification/repair-$([guid]::NewGuid().ToString('N'))/离线 修复"
Expand-Archive -LiteralPath $zip -DestinationPath $app
. (Join-Path $PSScriptRoot 'Invoke-ComponentFixture.ps1')
Invoke-ComponentFixture $app $zip
if ($Desktop) {
    & "$PSScriptRoot/verify-distribution.ps1" -ProgramPath (Join-Path $app 'FlyPin.exe')
}

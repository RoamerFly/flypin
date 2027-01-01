param([Parameter(Mandatory)][string]$PortableZip)
$ErrorActionPreference = 'Stop'
$run = Join-Path $PSScriptRoot "../artifacts/verification/download-$([guid]::NewGuid().ToString('N'))/浏览器 下载"
Expand-Archive -LiteralPath $PortableZip -DestinationPath $run
$exe = Join-Path $run 'FlyPin.exe'
if ((Get-FileHash $exe).Hash -ne (Get-FileHash "$PSScriptRoot/../FlyPin.exe").Hash) {
    throw 'Portable executable differs from the build'
}
foreach ($leaf in 'env/data','env/temp') {
    if (Get-ChildItem -LiteralPath (Join-Path $run $leaf) -Force) { throw "Nonempty $leaf" }
}
Get-ChildItem -LiteralPath $run -Recurse -File | ForEach-Object {
    Set-Content -LiteralPath $_.FullName -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
}
& "$PSScriptRoot/verify-distribution.ps1" -ProgramPath $exe
# Model an EXE-only update over an older ZIP with Internet-marked DLLs.
$lib = New-Item -ItemType Directory -Path (Join-Path $run 'env/lib') -Force
foreach ($name in 'NAudio.Core.dll','NAudio.Wasapi.dll','zxing.dll') {
    Copy-Item -LiteralPath "$PSScriptRoot/../env/lib/$name" -Destination $lib.FullName
    Set-Content -LiteralPath (Join-Path $lib.FullName $name) -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
}
& "$PSScriptRoot/verify-distribution.ps1" -ProgramPath $exe

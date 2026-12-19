param([string]$ProgramPath,[string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if(!$ProgramPath){$ProgramPath=Join-Path $repo 'FlyPin.exe'}
if(!$OutputDirectory){$OutputDirectory=Join-Path $repo 'artifacts/verification/image-save'}
$run=Join-Path $OutputDirectory ([guid]::NewGuid().ToString('N').Substring(0,8))
$run=(New-Item -ItemType Directory -Path $run -Force).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $run 'FlyPin.exe')
$test=Join-Path $run 'ImageSaveSmoke.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/win32manifest:$repo/app.manifest" "/out:$test" (Join-Path $PSScriptRoot 'ImageSaveSmoke.cs')
if($LASTEXITCODE){throw 'Image save test compilation failed'}
& $test $run
if($LASTEXITCODE){
    $code=$LASTEXITCODE
    $errorFile=Join-Path $run 'error.txt'
    if(Test-Path -LiteralPath $errorFile){Get-Content -LiteralPath $errorFile | Write-Host}
    try {
        Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=(Get-Date).AddMinutes(-3)} -ErrorAction Stop |
            Where-Object {$_.ProviderName -in '.NET Runtime','Application Error'} | Select-Object -First 3 -ExpandProperty Message | Write-Host
    } catch {Write-Host 'No additional Windows crash event was available.'}
    throw "Image save test exited with $code in $run"
}
Get-Content -LiteralPath (Join-Path $run 'result.txt')
$run

#requires -Version 7.0
param([Parameter(Mandatory)][string]$Build)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Build).Path
$box=Join-Path $root ("Windows 交接 "+[Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $box | Out-Null
Copy-Item -LiteralPath "$root/win-x64" -Destination "$box/host" -Recurse
$exe=Join-Path $box 'host/FlyPin.Host.exe'
$id=[Guid]::NewGuid().ToString("N")
$previous="$box/.FlyPin.flypin-$id.old"
New-Item -ItemType Directory -Path "$previous/env/data" | Out-Null
Set-Content -LiteralPath "$previous/env/data/history.txt" -Value 'original' -NoNewline
Copy-Item -LiteralPath "$root/legacy/FlyPin.exe" -Destination $previous
Set-Content -LiteralPath "$box/.FlyPin.flypin-pending" -Value $id -NoNewline -Encoding ascii

function Assert-HostResult([int]$Code,[string]$Expected,[string[]]$Options) {
    $lines=& $exe @Options 2>&1
    if ($LASTEXITCODE -ne $Code -or ($lines -join ' ') -notmatch $Expected) {
        throw "Unexpected host response $LASTEXITCODE $lines"
    }
    Write-Output "PASS $Expected"
}

Assert-HostResult 1 'InvalidDataException' @('--apply-after',"$PID","$((Get-Process -Id $PID).StartTime.ToUniversalTime().Ticks)")
if (!(Test-Path -LiteralPath $previous)) { throw 'Unexpected switch' }
Assert-HostResult 0 'Recovered previous' @('--recover')
Assert-HostResult 0 'No pending' @('--recover')
if ((Get-Content "$box/FlyPin/env/data/history.txt" -Raw) -ne 'original') { throw 'Lost profile' }
$lease=[IO.File]::Open("$box/.FlyPin.active",'Open','ReadWrite','None')
try { Assert-HostResult 1 'IOException' @('--recover') }
finally { $lease.Dispose() }
[Threading.Mutex]$existing=$null
if ([Threading.Mutex]::TryOpenExisting('Local\FlyPin.Desktop',[ref]$existing)) {
    $existing.Dispose()
    Assert-HostResult 1 '正在运行' @('--apply')
}
Write-Output 'PASS independent Windows recovery and active installation guard'

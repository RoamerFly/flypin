#requires -Version 7.0
param([Parameter(Mandatory)][string]$Build)
$ErrorActionPreference='Stop'
$buildDir=(Resolve-Path -LiteralPath $Build).Path
$tmp=[IO.Directory]::CreateTempSubdirectory("FlyPin-host-")
try {
    [IO.Compression.ZipFile]::ExtractToDirectory("$buildDir/FlyPin-internal-Windows-x64.zip",$tmp.FullName)
    $root=Join-Path $tmp.FullName '移动 便携'
    [IO.Directory]::Move((Join-Path $tmp.FullName 'FlyPin-portable'),$root)
    $hostExe=Join-Path $root 'host/FlyPin.Host.exe'
    $app=Join-Path $root 'FlyPin'
    if (!(Test-Path -LiteralPath "$root/Start-FlyPin.cmd") -or (Get-ChildItem -LiteralPath "$root/incoming")) {
        throw 'Unexpected launcher or input directory'
    }
    $hash=(Get-FileHash -LiteralPath "$app/FlyPin.exe").Hash
    if ($hash -ne (Get-FileHash -LiteralPath "$buildDir/legacy/Initial.exe").Hash) { throw 'Wrong initial version' }
    $id=[Guid]::NewGuid().ToString('N')
    Set-Content -LiteralPath "$app/env/data/test.txt" -Value $id -NoNewline
    [IO.Directory]::Move($app,"$root/.FlyPin.flypin-$id.old")
    Set-Content -LiteralPath "$root/.FlyPin.flypin-pending" -Value $id -NoNewline -Encoding ascii
    & $hostExe --recover
    if ($LASTEXITCODE -or (Get-Content -LiteralPath "$app/env/data/test.txt" -Raw) -ne $id) { throw 'Recovery failed' }
    if ((Get-FileHash -LiteralPath "$app/FlyPin.exe").Hash -ne $hash) { throw 'Program changed' }
    & "$app/env/bin/node.exe" --version
    if ($LASTEXITCODE) { throw 'Node failed' }
    & "$app/env/bin/ffmpeg.exe" -version | Select-Object -First 1
    if ($LASTEXITCODE) { throw 'Encoder failed' }
    'PASS moved packaged Windows host, portable recovery, profile, node and encoder'

    # Separate headless fixture for the legacy client's process and text protocol.
    $fixture=Join-Path $tmp.FullName '客户端测试'
    $driver=Join-Path $fixture 'FlyPin'
    New-Item -ItemType Directory -Path "$driver/env" -Force | Out-Null
    Copy-Item -LiteralPath "$root/host" -Destination "$fixture/host" -Recurse
    New-Item -ItemType File -Path "$fixture/.FlyPin.active" | Out-Null
    & "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /codepage:65001 "/out:$driver/FlyPin.exe" (Resolve-Path "$PSScriptRoot/../../PortableLaunch.cs").Path (Resolve-Path "$PSScriptRoot/../UpdateChecks/FrameworkClient.cs").Path
    if ($LASTEXITCODE) {throw 'Framework fixture build failed'}
    $bundle=Join-Path $tmp.FullName 'Mac 目录模拟'
    $bin=Join-Path $bundle 'FlyPin.app/Contents/MacOS'
    New-Item -ItemType Directory -Force -Path $bin,"$bundle/host" | Out-Null
    Copy-Item -LiteralPath "$driver/FlyPin.exe" -Destination "$bin/FlyPin.Save.exe"
    Copy-Item -LiteralPath "$driver/FlyPin.exe" -Destination "$bundle/host/FlyPin.Host"
    Copy-Item -LiteralPath "$driver/FlyPin.exe" -Destination "$bundle/host/FlyPin.Host.other"
    foreach ($mode in 'standalone','other','managed') {
        & "$bin/FlyPin.Save.exe" --bundle $mode
        if ($LASTEXITCODE) {throw "Bundle protocol failed $mode $LASTEXITCODE"}
    }
    $deadline=[datetime]::UtcNow.AddSeconds(10)
    while (!(Test-Path "$bundle/undo.txt")) {
        if ([datetime]::UtcNow -gt $deadline) {throw 'Bundle client did not finish'}
        Start-Sleep -Milliseconds 50
    }
    if ((Get-Content "$bundle/update.txt" -Raw) -ne 'APPLY' -or (Get-Content "$bundle/undo.txt" -Raw) -ne 'cancel') {
        throw 'Wrong bundle response'
    }
    'PASS simulated bundle opt-in, owner identity, update confirmation and rollback cancellation'
    function Invoke-PreflightFixture([string]$Message) {
        $parameters=@()
        if ($Message) { $parameters+= $Message }
        & "$driver/FlyPin.exe" @parameters
        if ($LASTEXITCODE) {throw 'Client preflight failed'}
        $deadline=[datetime]::UtcNow.AddSeconds(12)
        do {
            try {
                $guard=[IO.File]::Open("$fixture/.FlyPin.host-lock",'Open','ReadWrite','None')
                $guard.Dispose()
                break
            } catch [IO.IOException] {
                if ([datetime]::UtcNow -gt $deadline) {throw}
                Start-Sleep -Milliseconds 50
            }
        } while ($true)
        if ((Get-ChildItem $fixture -Force -Filter 'unpack-*') -or (Test-Path "$fixture/.FlyPin.flypin-pending")) {
            throw 'Preflight staged an unexpected transaction'
        }
    }
    Invoke-PreflightFixture '未找到更新清单'
    Copy-Item -LiteralPath "$buildDir/fixtures/windows" -Destination "$fixture/incoming" -Recurse
    $zip=(Get-ChildItem "$fixture/incoming" -Filter '*.zip').FullName
    $file=[IO.File]::OpenWrite($zip)
    try { $file.WriteByte(0) } finally { $file.Dispose() }
    Invoke-PreflightFixture '摘要'
    Invoke-PreflightFixture '--offer-damaged'
    Copy-Item -Path "$buildDir/fixtures/windows/*.zip" -Destination "$fixture/incoming" -Force
    Invoke-PreflightFixture '--offer-skip'
    Invoke-PreflightFixture '--offer-hidden'
    Invoke-PreflightFixture '--offer-next'
    Invoke-PreflightFixture
    # Retain the writer ourselves to simulate an inherited handle after editor exit.
    foreach ($phase in 'extract','ready') {
        $ownerStart=[Diagnostics.ProcessStartInfo]::new("$driver/FlyPin.exe",'--hold')
        $ownerStart.UseShellExecute=$false
        $ownerStart.RedirectStandardInput=$ownerStart.RedirectStandardOutput=$true
        $owner=[Diagnostics.Process]::Start($ownerStart)
        $worker=$null
        try {
            if ($owner.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(5)).GetAwaiter().GetResult() -ne 'holding') {
                throw 'Owner failed to start'
            }
            $start=[Diagnostics.ProcessStartInfo]::new("$fixture/host/FlyPin.Host.exe","--client $($owner.Id) $($owner.StartTime.ToUniversalTime().Ticks)")
            $start.UseShellExecute=$false
            $start.RedirectStandardInput=$start.RedirectStandardOutput=$true
            $worker=[Diagnostics.Process]::Start($start)
            if ($phase -eq 'extract') {
                $deadline=[DateTime]::UtcNow.AddSeconds(15)
                while (!(Get-ChildItem -LiteralPath $fixture -Directory -Filter 'unpack-*')) {
                    if ($worker.HasExited -or [DateTime]::UtcNow -gt $deadline) {throw 'Extraction not observed'}
                    Start-Sleep -Milliseconds 10
                }
            } elseif ($worker.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(20)).GetAwaiter().GetResult() -ne 'READY 1.0.2') {
                throw 'Expected verified version'
            }
            $owner.Kill()
            if (!$worker.WaitForExit(7000) -or $worker.ExitCode -ne 1 -or
                $worker.StandardOutput.ReadToEnd() -notmatch '^ERROR ') {throw "Owner exit not handled during $phase"}
            if ((Get-ChildItem $fixture -Force -Filter 'unpack-*') -or (Test-Path "$fixture/.FlyPin.flypin-pending")) {
                throw "Left transaction during $phase"
            }
            [IO.File]::Open("$fixture/.FlyPin.host-lock",'Open','ReadWrite','None').Dispose()
            "PASS owner exit during $phase released Windows host and staging"
        } finally {
            foreach ($child in $worker,$owner) {
                if ($child) {
                    if (!$child.HasExited) { $child.Kill(); $child.WaitForExit() }
                    $child.Dispose()
                }
            }
        }
    }
    Invoke-PreflightFixture
    Invoke-PreflightFixture '--undo-missing'
    # One-file backup of the private console driver. Never launch the installed FlyPin.
    $token=[guid]::NewGuid().ToString('N')
    $stem="$fixture/.FlyPin.flypin-$token"
    New-Item -ItemType Directory -Path "$stem.old" | Out-Null
    Copy-Item -LiteralPath "$driver/FlyPin.exe" -Destination "$stem.old/FlyPin.exe"
    $oldBytes=[IO.File]::ReadAllBytes("$stem.old/FlyPin.exe")
    [byte[]]$inputBytes=[Text.Encoding]::UTF8.GetBytes("FFlyPin.exe"+[char]0)+[Security.Cryptography.SHA256]::HashData($oldBytes)
    $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($inputBytes))
    [IO.File]::WriteAllText("$driver/.flypin-backup.sha256",$digest)
    [IO.File]::WriteAllText("$driver/.flypin-switch",$token)
    [IO.File]::WriteAllText("$stem.committed",$token)
    [IO.File]::WriteAllText("$driver/env/new.txt","retained")
    Invoke-PreflightFixture '--undo-cancel'
    if (!(Test-Path "$stem.old") -or (Test-Path "$stem.newer")) {throw 'Cancelled rollback switched'}
    [IO.File]::WriteAllText("$fixture/expect-relaunch","1")
    [IO.File]::WriteAllText("$fixture/reject-trial","1")
    Invoke-PreflightFixture '--undo-confirm'
    $deadline=[datetime]::UtcNow.AddSeconds(10)
    while (!(Test-Path "$driver/fallback.txt")) {
        if ([datetime]::UtcNow -gt $deadline) {throw 'Newer client did not restart on rollback failure'}
        Start-Sleep -Milliseconds 50
    }
    $rejected=Get-ChildItem -LiteralPath $fixture -Force -Directory -Filter '*.unconfirmed'
    if (!$rejected -or !(Test-Path "$($rejected.FullName)/changed.txt") -or
        (Test-Path "$stem.old/changed.txt") -or (Test-Path "$driver/changed.txt") -or
        [IO.File]::ReadAllText("$driver/env/new.txt") -ne "retained") {throw 'Failed trial modified original data'}
    Remove-Item -LiteralPath "$fixture/reject-trial"
    'PASS failed rollback restored newer driver and isolated changed data'
    Invoke-PreflightFixture '--undo-confirm'
    $deadline=[datetime]::UtcNow.AddSeconds(10)
    while (!(Test-Path "$driver/restored.txt")) {
        if ([datetime]::UtcNow -gt $deadline) {throw 'Restored driver did not restart'}
        Start-Sleep -Milliseconds 50
    }
    if (!(Test-Path "$stem.old") -or !(Test-Path "$stem.reverted") -or
        [IO.File]::ReadAllText("$stem.newer/env/new.txt") -ne "retained") {throw 'Incorrect rollback data'}
    'PASS Windows fixture relaunched old client and preserved newer data'
}
finally {
    if ($tmp.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        $tmp.Name.StartsWith('FlyPin-host-')) {
        Remove-Item -LiteralPath $tmp.FullName -Force -Recurse
    }
}

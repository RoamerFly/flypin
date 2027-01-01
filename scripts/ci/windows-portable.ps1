#Requires -Version 7.3
# Unsigned candidate on an ephemeral hosted runner. Only evidence goes in the checkout.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [switch]$FirstLaunch,
    [switch]$OfflineOcr,
    [switch]$OfflineRecording,
    [switch]$MissingEncoderCapture,
    [switch]$DriveProfile
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ([int]$FirstLaunch.IsPresent + [int]$OfflineOcr.IsPresent + [int]$OfflineRecording.IsPresent + [int]$MissingEncoderCapture.IsPresent + [int]$DriveProfile.IsPresent -gt 1) {
    throw 'Select one portable check per run'
}
if (!$IsWindows -or $env:RUNNER_ARCH -ne 'X64' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_ACTIONS -ne 'true' -or !$env:RUNNER_TEMP -or !$env:GITHUB_WORKSPACE) {
    throw 'Requires a hosted Windows x64 Actions runner'
}
Set-Location -LiteralPath (Join-Path $PSScriptRoot '../..')
$commit = git rev-parse --verify HEAD
if ($PWD.Path -ne (Resolve-Path -LiteralPath $env:GITHUB_WORKSPACE).Path -or $commit -ne $env:GITHUB_SHA) {
    throw 'Expected the workflow checkout at its exact triggering commit'
}
$evidence = (New-Item -ItemType Directory -Path 'artifacts/ci-windows-evidence').FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP ('portable-' + [guid]::NewGuid().ToString('N')))).FullName
$env:NUGET_PACKAGES = Join-Path $work 'nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:PYTHONOPTIMIZE = $null
$env:PYTHONUTF8 = '1'
$inputs = Join-Path $work 'env'
$out = Join-Path $work 'output'
$expanded = Join-Path $work '中文 空格便携版'
Start-Transcript -LiteralPath "$evidence/build.log" | Out-Null
try {
    Write-Host "Unsigned portable ZIP win-x64 $Version $commit"
    dotnet --version
    python -B -c "import platform,sys; print(sys.version,platform.machine()); assert sys.version_info >= (3,11) and __debug__"
    python -Bu scripts/ci/fetch_desktop.py win-x64 $inputs --ocr-only
    # The legacy download helper always targets env beside the script.
    Copy-Item -LiteralPath './install-recording.ps1' -Destination $work
    & "$work/install-recording.ps1"
    foreach ($app in 'Save','Recording') {
        dotnet publish "prototypes/$app" --source https://api.nuget.org/v3/index.json --artifacts-path "$work/build" -o "$work/$app" -c Release -r win-x64 --self-contained true -p:NuGetAudit=false -p:FlyPinDiagnostics=false "-p:Version=$Version"
    }
    python -Bu prototypes/Save/build_windows.py "$work/Save" "$work/Recording" $inputs $inputs $env:NUGET_PACKAGES $out $Version
    $zip = Get-Item -LiteralPath "$out/FlyPin-Desktop-$Version-Windows-x64-portable.zip"
    $hash = (Get-FileHash -LiteralPath $zip.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $($zip.Name)" | Set-Content -LiteralPath "$evidence/SHA256SUMS.txt" -Encoding utf8NoBOM
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName, $expanded)
    python -Bu prototypes/Save/windows_payload.py $expanded $Version
    python -Bu prototypes/Save/package_notices.py $expanded $env:NUGET_PACKAGES --windows-recording --verify
    $files = Get-ChildItem -LiteralPath $expanded -File -Recurse -Force
    $files | ForEach-Object {
        $relative = [IO.Path]::GetRelativePath($expanded, $_.FullName).Replace('\','/')
        if ($relative -match '(^env/(data|temp|cache|logs)/|\.(pdb|nupkg)$)') { throw "Unexpected $relative" }
        "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $relative"
    } | Sort-Object | Set-Content -LiteralPath "$evidence/files.sha256" -Encoding utf8NoBOM
    Copy-Item -LiteralPath "$expanded/env/runtime-manifest.json" -Destination $evidence
    [ordered]@{ commit=$commit; version=$Version; rid='win-x64'; name=$zip.Name; bytes=$zip.Length
        sha256=$hash; files=$files.Count; diagnostics=$false; signed=$false } |
        ConvertTo-Json | Set-Content -LiteralPath "$evidence/portable.json" -Encoding utf8NoBOM
    Write-Host "::notice title=Windows portable ZIP::$commit $Version $($files.Count) files $($zip.Length) bytes SHA256 $hash"
    if ($OfflineRecording -or $MissingEncoderCapture) {
        $probe = Join-Path $work 'probe'
        dotnet publish tests/PickerChecks/WindowsPortableRecording -c Release -r win-x64 --self-contained true -p:NuGetAudit=false --artifacts-path "$work/probe-build" -o $probe
        $driver = (Get-Item -LiteralPath "$probe/WindowsPortableRecording.exe").FullName
        $private = (New-Item -ItemType Directory -Path "$work/独立 录制资料").FullName
        $programs = @($driver) + @(Get-ChildItem -LiteralPath $expanded -File -Recurse -Filter '*.exe' | Select-Object -ExpandProperty FullName)
        $rules = @{}
        function Test-FlyPinRecordingBlock {
            $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore | Sort-Object Name)
            if (($profiles.Name -join ',') -ne 'Domain,Private,Public' -or ($profiles | Where-Object { $_.Enabled -ne 'True' })) {
                throw 'All three Windows firewall profiles must be active'
            }
            foreach ($id in $rules.Keys) {
                $active = Get-NetFirewallRule -PolicyStore ActiveStore -Name $id
                $filter = Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $active
                if ($active.Enabled -ne 'True' -or $active.Direction -ne 'Outbound' -or $active.Action -ne 'Block' -or
                    $active.Profile -ne 'Any' -or $filter.Program -ne $rules[$id]) { throw "Invalid outbound rule for $id" }
            }
        }
        try {
            foreach ($exe in $programs) {
                $id = 'FlyPin-Recording-' + [guid]::NewGuid().ToString('N')
                New-NetFirewallRule -Name $id -DisplayName $id -Program $exe -Direction Outbound -Action Block -Profile Any | Out-Null
                $rules[$id] = $exe
            }
            Test-FlyPinRecordingBlock
            $start = [Diagnostics.ProcessStartInfo]::new($driver)
            $start.UseShellExecute = $false
            $start.WorkingDirectory = $private
            $start.Environment.Clear()
            foreach ($key in 'SystemRoot','WINDIR','GITHUB_ACTIONS','RUNNER_ENVIRONMENT','RUNNER_TEMP','GITHUB_WORKSPACE') {
                $start.Environment[$key] = [Environment]::GetEnvironmentVariable($key)
            }
            $start.Environment['PATH'] = "$env:SystemRoot\System32"
            foreach ($key in 'USERPROFILE','HOME','APPDATA','LOCALAPPDATA','TEMP','TMP') {
                $start.Environment[$key] = (New-Item -ItemType Directory -Path "$private/$key").FullName
            }
            $start.ArgumentList.Add($expanded)
            $start.ArgumentList.Add($evidence)
            $moved = $false
            if ($MissingEncoderCapture) {
                $start.ArgumentList.Add('--missing-encoder')
                $videoTool = (Get-Item -LiteralPath "$expanded/env/bin/ffmpeg.exe").FullName
                $savedTool = Join-Path $work 'ffmpeg-held.bin'
                if (Test-Path -LiteralPath "$expanded/env/data") { throw 'Expected a fresh portable profile' }
                $original = (Get-FileHash -LiteralPath $videoTool).Hash
            }
            try {
                if ($MissingEncoderCapture) {
                    [IO.File]::Move($videoTool,$savedTool)
                    $moved = $true
                    if ((Test-Path -LiteralPath $videoTool) -or (Get-FileHash -LiteralPath $savedTool).Hash -ne $original) {
                        throw 'Could not isolate the extracted encoder'
                    }
                }
                $child = [Diagnostics.Process]::Start($start)
                try {
                    if (!$child.WaitForExit(135000)) { $child.Kill($true); throw 'Recording probe timed out' }
                    if ($child.ExitCode) { throw "Recording probe failed: $($child.ExitCode)" }
                } finally { $child.Dispose() }
            } finally {
                if ($moved) {
                    [IO.File]::Move($savedTool,$videoTool)
                    $restored = (Get-FileHash -LiteralPath $videoTool).Hash
                    if ($restored -ne $original) { throw 'FFmpeg digest changed after restore' }
                    [ordered]@{ before=$original; restored=$restored } | ConvertTo-Json |
                        Set-Content -LiteralPath "$evidence/encoder-restore.json" -Encoding utf8NoBOM
                }
            }
            Test-FlyPinRecordingBlock
        } finally {
            foreach ($id in $rules.Keys) { Remove-NetFirewallRule -Name $id }
        }
        if (Get-NetFirewallRule -PolicyStore ActiveStore -Name @($rules.Keys) -ErrorAction SilentlyContinue) {
            throw 'Temporary recording firewall rules still present'
        }
        [ordered]@{ beforeAndAfter=$true; removed=$true; profiles='Domain,Private,Public'; direction='Outbound'
            blocked=@($programs | ForEach-Object { [IO.Path]::GetRelativePath($work,$_) }) } |
            ConvertTo-Json | Set-Content -LiteralPath "$evidence/recording-firewall.json" -Encoding utf8NoBOM
        if ($MissingEncoderCapture) {
            Write-Host '::notice title=Windows F11-04::Direct capture-copy passed without FFmpeg. Encoder restored with matching SHA256.'
        } else {
            Write-Host '::notice title=Windows F11-04::Portable desktop capture and trimmed export with outbound traffic blocked'
        }
    }
    if ($OfflineOcr) {
        $node = (Get-Item -LiteralPath "$expanded/env/bin/node.exe").FullName
        $rule = 'FlyPin-OCR-' + [guid]::NewGuid().ToString('N')
        function Test-FlyPinOcrBlock {
            $active = @(Get-NetFirewallRule -PolicyStore ActiveStore -Name $rule)
            $profiles = @(Get-NetFirewallProfile -PolicyStore ActiveStore | Sort-Object Name)
            if ($active.Count -ne 1 -or $active[0].Enabled -ne 'True' -or $active[0].Direction -ne 'Outbound' -or
                $active[0].Action -ne 'Block' -or $active[0].Profile -ne 'Any' -or
                ($profiles.Name -join ',') -ne 'Domain,Private,Public' -or
                ($profiles | Where-Object { $_.Enabled -ne 'True' })) {
                throw 'Expected an active outbound block across all three enabled firewall profiles'
            }
            $filter = @(Get-NetFirewallApplicationFilter -AssociatedNetFirewallRule $active[0])
            if ($filter.Count -ne 1 -or $filter[0].Program -ne $node) { throw 'Unexpected firewall program' }
            [ordered]@{ action='Block'; direction='Outbound'; program='env/bin/node.exe'; enabledProfiles=$profiles.Name }
        }
        New-NetFirewallRule -Name $rule -DisplayName $rule -Program $node -Direction Outbound -Action Block -Profile Any | Out-Null
        try {
            $before = Test-FlyPinOcrBlock
            python -Bu tests/PickerChecks/windows_offline_ocr.py $expanded $evidence
            $after = Test-FlyPinOcrBlock
        } finally {
            Remove-NetFirewallRule -Name $rule
        }
        if (Get-NetFirewallRule -PolicyStore ActiveStore -Name $rule -ErrorAction SilentlyContinue) {
            throw 'Temporary OCR firewall rule still present'
        }
        [ordered]@{ before=$before; after=$after; removed=$true } | ConvertTo-Json -Depth 4 |
            Set-Content -LiteralPath "$evidence/ocr-firewall.json" -Encoding utf8NoBOM
        Write-Host '::notice title=Windows F11-03::Bundled Node OCR and six cells passed with outbound block on Domain, Private, Public. Temporary profile directories only.'
    }
    if ($DriveProfile) {
        python -I -B -u tests/PickerChecks/windows_profile_drive.py $expanded
    }
    if ($FirstLaunch) {
        # Block only this disposable executable. Do not change host firewall profiles.
        $rule = 'FlyPin-test-' + [guid]::NewGuid().ToString('N')
        New-NetFirewallRule -Name $rule -DisplayName $rule -Program "$expanded\FlyPin.exe" -Direction Outbound -Action Block -Profile Any | Out-Null
        try {
            $active = Get-NetFirewallRule -PolicyStore ActiveStore -Name $rule
            if ($active.Action -ne 'Block' -or $active.Enabled -ne 'True') { throw 'No active outbound rule' }
            $profiles = Get-NetFirewallProfile -PolicyStore ActiveStore
            $profiles | Select-Object Name,Enabled | Format-Table
            if (!$profiles -or ($profiles | Where-Object { $_.Enabled -ne 'True' })) {
                Write-Warning 'Outbound rule installed, some firewall profiles inactive. Do not infer offline isolation.'
            }
            @'
import os, sys, time, uuid
from pathlib import Path
import pywintypes, win32con, win32event, win32gui, win32process, win32service

app, picture = map(Path,sys.argv[1:])
exe = app / "FlyPin.exe"
assert exe.is_file() and not (app/"env/data").exists() and picture.is_file()
name = "FlyPin-" + uuid.uuid4().hex
desk = win32service.CreateDesktop(name,0,win32con.MAXIMUM_ALLOWED,None)
si = win32process.STARTUPINFO()
si.lpDesktop = name
env = {k:v for k,v in os.environ.items() if not k.upper().startswith(("DOTNET_", "FLYPIN_", "NUGET_", "NODE_"))}
env["PATH"] = os.environ["SystemRoot"] + r"\System32"
process,thread,pid,_ = win32process.CreateProcess(str(exe),f'"{exe}" "{picture}"',None,None,False,
    0x400,env,str(app.parent),si) # CREATE_UNICODE_ENVIRONMENT
try:
    deadline = time.monotonic()+25
    while True:
        assert win32event.WaitForSingleObject(process,0)!=0,win32process.GetExitCodeProcess(process)
        try:
            handles = desk.EnumDesktopWindows()
        except pywintypes.error as e:
            if e.winerror: raise
            handles = []
        titles = {h:win32gui.GetWindowText(h) for h in handles
                  if win32process.GetWindowThreadProcessId(h)[1]==pid and win32gui.IsWindowVisible(h)}
        editor = next((h for h,t in titles.items() if t=="FlyPin · 截图与复拍"),None)
        if editor:
            time.sleep(1)
            win32gui.SendMessageTimeout(editor,win32con.WM_NULL,0,0,2,3000) # SMTO_ABORTIFHUNG
            _,_,width,height = win32gui.GetClientRect(editor)
            assert width>0 and height>0 and win32gui.IsWindowVisible(editor)
            # A read-only first view need not persist preferences.
            data = app/"env/data"
            assert not (app.parent/"env/data").exists() and (not data.exists() or data.is_dir() and not data.is_symlink())
            print(f"::notice title=Windows portable first launch::{app.name} private desktop {titles[editor]} {width}x{height}, env/data created={data.is_dir()}")
            break
        assert time.monotonic()<deadline,(titles,(app/"env/data").is_dir())
        time.sleep(.15)
finally:
    # The product normally stays resident. Only end our own private test handle.
    if win32event.WaitForSingleObject(process,0)!=0:
        win32process.TerminateProcess(process,1)
        assert win32event.WaitForSingleObject(process,5000)==0
    thread.Close()
    process.Close()
    del desk
'@ | python -Bu - $expanded "$PWD/assets/flypin.png"
        } finally {
            Remove-NetFirewallRule -Name $rule
        }
    }
} finally {
    Stop-Transcript | Out-Null
}

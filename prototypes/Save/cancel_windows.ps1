param([Parameter(Mandatory)][string]$Fixture, [switch]$Interrupt)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
$exe = Join-Path $Fixture '便携 应用/FlyPin.Save.exe'
$folder = Join-Path $Fixture '恢复 录屏'
$picture = Join-Path $Fixture '测试.png'
$clip = Get-ChildItem -LiteralPath $folder -Directory -Force -Filter '.FlyPin-*'
$buttonType = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)

function Get-ClipSnapshot {
    (Get-ChildItem -LiteralPath $clip.FullName -File -Force | Sort-Object Name | ForEach-Object {
        $_.Name + (Get-FileHash -LiteralPath $_.FullName).Hash
    }) -join ','
}
function Wait-FixtureCondition([scriptblock]$Test, [string]$Stage) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while (-not (& $Test)) {
        if ($process.HasExited -or $clock.Elapsed.TotalSeconds -gt 100) { throw "Timeout or editor exited during $Stage" }
        Start-Sleep -Milliseconds 40
    }
}
function Get-FixtureWindow([string]$Title) {
    $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children, $owner)
    foreach ($window in $windows) {
        if ($window.Current.Name.Contains($Title)) { return $window }
        # Windows UI Automation can nest an owned modal under its editor.
        foreach ($child in $window.FindAll([System.Windows.Automation.TreeScope]::Children,$owner)) {
            if ($child.Current.NativeWindowHandle -ne 0 -and $child.Current.Name.Contains($Title)) { return $child }
        }
    }
}
function Invoke-FixtureButton($Window,[string]$Label) {
    if ($Window.Current.ProcessId -ne $process.Id) { throw 'Wrong test process' }
    $buttons = $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants,$buttonType)
    foreach ($button in $buttons) {
        if ($button.Current.Name -eq $Label -and $button.Current.IsEnabled) {
            $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            return
        }
    }
    throw "Missing button $Label. Saw $($buttons | ForEach-Object { $_.Current.Name })"
}
$original = Get-ClipSnapshot
$initial = @(Get-ChildItem -LiteralPath $folder -Force).Count
if (!$Interrupt) { $initial-- } # One registered interruption must be reclaimed on retry.
# Only the fixture process tree inherits this environment.
$env:PATH = ""
$env:DOTNET_ROOT = Join-Path $Fixture 'absent'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
$process = Start-Process -FilePath $exe -ArgumentList ('"' + $picture + '"') -WorkingDirectory $Fixture -WindowStyle Hidden -PassThru
try {
    $owner = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    Wait-FixtureCondition { Get-FixtureWindow '保存图片' } 'open editor'
    Wait-FixtureCondition {
        $window = Get-FixtureWindow '保存图片'
        if ($window) {
            $window.FindAll([System.Windows.Automation.TreeScope]::Descendants,$buttonType) |
                Where-Object { $_.Current.Name -eq '恢复录屏' -and $_.Current.IsEnabled }
        }
    } 'ready recovery action'
    Invoke-FixtureButton (Get-FixtureWindow '保存图片') '恢复录屏'
    Wait-FixtureCondition { Get-FixtureWindow '恢复录屏' } 'open recovery'
    $dialog = Get-FixtureWindow '恢复录屏'
    $handle = $dialog.Current.NativeWindowHandle
    $existing = @(Get-ChildItem -LiteralPath $folder -Directory -Force -Filter '.recover-*').FullName
    $workerPaths = @(
        (Join-Path $Fixture '便携 应用/env/recorder/FlyPin.Recording.exe'),
        (Join-Path $Fixture '便携 应用/env/bin/ffmpeg.exe')
    )
    $methods = if ($Interrupt) { 'interrupt' } else { 'button','close' }
    foreach ($method in $methods) {
        Invoke-FixtureButton $dialog '恢复并保存'
        Wait-FixtureCondition { Get-ChildItem -LiteralPath $folder -Directory -Force -Filter '.recover-*' |
            Where-Object { $_.FullName -notin $existing } | Get-ChildItem -File -Filter '*.mp4' } 'start encoding'
        $workers = @(foreach ($name in 'FlyPin.Recording','ffmpeg') {
            foreach ($candidate in [Diagnostics.Process]::GetProcessesByName($name)) {
                if ($candidate.MainModule.FileName -in $workerPaths) { $candidate }
            }
        })
        if ($workers.Count -ne 2 -or ($workers.ProcessName | Sort-Object -Unique).Count -ne 2) { throw "Expected the private recorder and encoder during $method, found $($workers.ProcessName)" }
        $timer = [Diagnostics.Stopwatch]::StartNew()
        if ($Interrupt) {
            # Only kill the isolated editor. Its children must exit on their own.
            $process.Kill()
            $process.WaitForExit()
            try {
                foreach ($worker in $workers) {
                    if (!$worker.WaitForExit(1000)) { throw "$($worker.ProcessName) survived editor crash" }
                }
                $work = Get-ChildItem -LiteralPath $folder -Directory -Force -Filter '.recover-*'
                if (Test-Path -LiteralPath (Join-Path $work.FullName 'output.mp4')) {
                    throw 'Encoder finished the export after editor crash'
                }
                Write-Output "Stopped at $($timer.ElapsedMilliseconds) ms"
                if ((Get-ClipSnapshot) -ne $original) { throw 'Source changed after crash' }
                Write-Output "PASS editor-only crash stopped both workers, source intact"
                return
            } finally {
                foreach ($worker in $workers) {
                    if (!$worker.HasExited) { $worker.Kill(); $worker.WaitForExit() }
                }
            }
        }
        if ($method -eq 'close') {
            $dialog.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        } else {
            Invoke-FixtureButton $dialog '取消导出'
        }
        Wait-FixtureCondition { Get-FixtureWindow '恢复录屏 · 已取消' } 'cancel'
        if ($handle -eq 0 -or (Get-FixtureWindow '恢复录屏').Current.NativeWindowHandle -ne $handle) { throw 'Dialog replaced' }
        foreach ($worker in $workers) {
            if (!$worker.WaitForExit(2000)) { throw "Child process still running after $method" }
        }
        if ((Get-ClipSnapshot) -ne $original -or @(Get-ChildItem -LiteralPath $folder -Force).Count -ne $initial) { throw 'Incomplete cleanup' }
        Write-Output "PASS $method cancelled in $($timer.ElapsedMilliseconds) ms, both workers stopped, source intact, no new temporary files"
    }
    Invoke-FixtureButton $dialog '恢复并保存'
    Wait-FixtureCondition { (Get-ChildItem -LiteralPath $folder -File -Filter '*.mp4') -and
        -not (Get-FixtureWindow '恢复录屏') } 'retry in original dialog'
    Write-Output 'PASS same-dialog retry'
} finally {
    if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    $process.Dispose()
}

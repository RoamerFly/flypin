#Requires -Version 7.6
# Invoked by verify-desktop-documents.py on a disposable non-input desktop.
param([Parameter(Mandatory)][string]$App, [Parameter(Mandatory)][string]$Output,
      [string]$HostExe = '')
$ErrorActionPreference = 'Stop'
$log = Join-Path $Output 'documents.log'
function Write-FlyPinCheck([string]$Message) {
    Add-Content -LiteralPath $log -Value $Message -Encoding utf8
}
function Start-FlyPinTestProcess([string]$File, [string[]]$Parameters) {
    $start = [Diagnostics.ProcessStartInfo]::new($File)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $Output
    if ($File -eq $HostExe) { $start.RedirectStandardOutput = $true }
    foreach ($value in $Parameters) { $start.ArgumentList.Add($value) }
    [Diagnostics.Process]::Start($start)
}
function Wait-FlyPinImages([int]$ProcessId, [int]$Count) {
    $timeout = [DateTime]::UtcNow.AddSeconds(10)
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $ProcessId)
    do {
        $result = @{}
        $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll(
            [Windows.Automation.TreeScope]::Children, $condition)
        foreach ($window in $windows) {
            if ($window.Current.Name -notmatch 'FlyPin.*保存图片') { continue }
            $texts = $window.FindAll([Windows.Automation.TreeScope]::Descendants,
                [Windows.Automation.Condition]::TrueCondition)
            foreach ($item in $texts) {
                if ($item.Current.Name -match '原图\s+(\d+)\s*×\s*(\d+)\s*px') {
                    $result["$($Matches[1])x$($Matches[2])"] = $window
                    break
                }
            }
        }
        if ($result.Count -eq $Count) { return $result }
        Start-Sleep -Milliseconds 160
    } while ([DateTime]::UtcNow -lt $timeout)
    throw "Expected $Count image windows in PID $ProcessId, got $($windows.Count) top-level windows, sizes $($result.Keys)"
}
function Close-FlyPinWindow($Element) {
    $Element.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
}
try {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $first = Join-Path $Output '初稿 01.png'
    $second = Join-Path $Output '示意图 02.png'
    $last = Join-Path $Output '下页 图三.PNG'
    if ($HostExe) {
        $launcher = Start-FlyPinTestProcess $HostExe @('--launch',[IO.Path]::GetFileName($first))
        if (!$launcher.WaitForExit(5000) -or $launcher.ExitCode -ne 0) { throw 'Host cold launch failed' }
        # The child may have inherited the console stream. Read the launch
        # confirmation itself, never wait for EOF from a running editor.
        $answer = $launcher.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
        Write-FlyPinCheck "Host: $answer"
        if ($answer -notmatch 'Launched FlyPin (\d+)') {
            $answer = $launcher.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(2)).GetAwaiter().GetResult()
            Write-FlyPinCheck "Host: $answer"
        }
        if ($answer -notmatch 'Launched FlyPin (\d+)') { throw "Host did not start an editor: $answer" }
        $owned = [Diagnostics.Process]::GetProcessById([int]$Matches[1])
        if ($owned.MainModule.FileName -ne $App) { throw 'Launcher returned an unrelated process' }
        $main = $owned
        Write-FlyPinCheck 'PASS managed launch with relative document path'
    } else {
        $main = Start-FlyPinTestProcess $App @($first)
    }
    $before = Wait-FlyPinImages $main.Id 1
    $original = $before['813x271'].Current.NativeWindowHandle
    if (!$original) { throw 'Missing original image' }
    Write-FlyPinCheck "PASS normal launch PID $($main.Id) editor $original 813x271"
    if ($HostExe) {
        $client = Start-FlyPinTestProcess $HostExe @('--launch',$second,$last,$second)
    } else {
        $client = Start-FlyPinTestProcess $App @($second,$last,$second)
    }
    if (!$client.WaitForExit(6000) -or $client.ExitCode -ne 0) { throw 'Document sender failed' }
    $all = Wait-FlyPinImages $main.Id 3
    if ($all['813x271'].Current.NativeWindowHandle -ne $original -or
        !$all.ContainsKey('293x586') -or !$all.ContainsKey('347x347')) { throw 'Original or forwarded image missing' }
    Write-FlyPinCheck "PASS sender PID $($client.Id) exit 0, same owner and original window. Sizes $($all.Keys)"
    if ($HostExe) {
        $invalid = Start-FlyPinTestProcess $App @('invalid.txt')
        if (!$invalid.WaitForExit(4500) -or $invalid.ExitCode -ne 2) { throw 'Invalid document was accepted' }
        $again = Start-FlyPinTestProcess $HostExe @('--launch')
        if (!$again.WaitForExit(5000) -or $again.ExitCode -ne 0) { throw 'Host could not activate running editor' }
        Write-FlyPinCheck 'PASS invalid input rejected and running managed editor reactivated'
    }
    foreach ($size in '293x586','347x347','813x271') { Close-FlyPinWindow $all[$size] }
    if (!$main.WaitForExit(4000) -or $main.ExitCode) { throw 'Editor did not exit normally' }
    Write-FlyPinCheck 'PASS all editors closed and the original process exited normally'
} catch {
    Write-FlyPinCheck ($_ | Out-String)
    exit 1
} finally {
    foreach ($created in @($launcher,$client,$main,$invalid,$again)) {
        if ($null -ne $created) {
            if (!$created.HasExited) { $created.Kill() }
            $created.Dispose()
        }
    }
}

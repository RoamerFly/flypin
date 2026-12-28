param([Parameter(Mandatory)][string]$Fixture,[switch]$F24)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms,UIAutomationClient,UIAutomationTypes,WindowsBase
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class ShortcutProbe {
    [DllImport("user32")] public static extern bool RegisterHotKey(IntPtr window,int id,uint mod,uint key);
    [DllImport("user32")] public static extern bool UnregisterHotKey(IntPtr window,int id);
    [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
"@
[void][ShortcutProbe]::SetThreadDpiAwarenessContext(-4)
$root=[System.Windows.Automation.AutomationElement]::RootElement
$children=[System.Windows.Automation.TreeScope]::Children
$desc=[System.Windows.Automation.TreeScope]::Descendants
$key=if ($F24) {135} else {112}
$exe=Join-Path $Fixture 'FlyPin.Save.exe'
$path=Join-Path $Fixture 'env/data/global-f1'
$pref=Join-Path $Fixture 'env/data/pause-fullscreen'
$form=[System.Windows.Forms.Form]::new()
$form.Text='FlyPin 全屏检测测试'
$form.FormBorderStyle='None'
$form.StartPosition='Manual'
$form.Bounds=[System.Drawing.Rectangle]::new(80,90,490,240)
$form.BackColor=[System.Drawing.Color]::FromArgb(26,83,91)
$label=[System.Windows.Forms.Label]::new()
$label.Text='FlyPin  ·  正在验证全屏快捷键'
$label.ForeColor=[System.Drawing.Color]::White
$label.TextAlign='MiddleCenter'
$label.Dock='Fill'
$form.Controls.Add($label)
function Wait-Probe([scriptblock]$Test,$Stage) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    do {
        [System.Windows.Forms.Application]::DoEvents()
        if (& $Test) { return }
        if ($timer.ElapsedMilliseconds -gt 8000) { throw "Failed $Stage" }
        Start-Sleep -Milliseconds 70
    } while ($true)
}
function Test-Available {
    if (![ShortcutProbe]::RegisterHotKey($form.Handle,811,16384,$key)) {return $false}
    if (![ShortcutProbe]::UnregisterHotKey($form.Handle,811)) {throw 'Cannot release probe key'}
    return $true
}
function Get-Check($id) {
    $editor.FindFirst($desc,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$id))
}
function Switch-Check($id) {
    (Get-Check $id).GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
}
function Show-TestWindow($bounds) {
    $form.Bounds=$bounds
    $form.Show()
    [System.Windows.Forms.Application]::DoEvents()
    Start-Sleep -Milliseconds 250
    if ([ShortcutProbe]::GetForegroundWindow() -eq $editor.Current.NativeWindowHandle) {
        $editor.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
    }
    $form.BringToFront()
    $form.Activate()
    [void][ShortcutProbe]::SetForegroundWindow($form.Handle)
    Wait-Probe { [ShortcutProbe]::GetForegroundWindow() -eq $form.Handle } "external foreground $bounds"
    Write-Output "Foreground $($form.Bounds)"
}
function Stop-Editor {
    if (!$app.HasExited) {
        $editor.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        if (!$app.WaitForExit(4000)) {throw 'Editor did not exit'}
    }
    $app.Dispose()
    $script:app=$null
}
function Start-Editor {
    $script:app=Start-Process -FilePath $exe -WorkingDirectory $Fixture -PassThru -WindowStyle Hidden
    $owner=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$app.Id)
    Wait-Probe {
        $script:editor=$root.FindAll($children,$owner) | Where-Object { $_.Current.ClassName -eq 'SaveWindow' }
        $editor -and (Get-Check 'PauseFullscreen')
    } 'editor controls'
}
try {
    if (!(Test-Available)) {throw "Key $key is already registered, use an isolated build"}
    Start-Editor
    if ((Get-Check 'PauseFullscreen').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off') {throw 'Wrong pause default'}
    Switch-Check 'GlobalF1'
    Wait-Probe { (Test-Path $path) -and !(Test-Available) } 'initial registration'
    $display=[System.Windows.Forms.Screen]::PrimaryScreen
    Show-TestWindow $display.Bounds
    Start-Sleep -Milliseconds 800
    if ((Test-Available) -or [ShortcutProbe]::GetForegroundWindow() -ne $form.Handle) { throw 'Default paused hotkey' }
    Write-Output "PASS key $key retained in fullscreen by default"
    Switch-Check 'PauseFullscreen'
    Show-TestWindow $display.Bounds
    Wait-Probe { (Test-Available) -and (Test-Path $pref) } 'release while fullscreen'
    if ([IO.File]::ReadAllText($path) -ne '1' -or [IO.File]::ReadAllText($pref) -ne '1') {throw 'Lost preferences'}
    Write-Output 'PASS fullscreen released OS registration, saved choice still enabled'
    if (![ShortcutProbe]::RegisterHotKey($form.Handle,812,16384,$key)) {throw 'Cannot hold conflict'}
    $normal=[System.Drawing.Rectangle]::new(80,90,490,240)
    Show-TestWindow $normal
    Wait-Probe { (Get-Check 'GlobalF1').Current.Name -like '*冲突*' } 'conflict on resume'
    [void][ShortcutProbe]::UnregisterHotKey($form.Handle,812)
    Wait-Probe { (Get-Check 'GlobalF1').Current.Name -eq '全局 F1' -and !(Test-Available) } 'automatic retry'
    Write-Output 'PASS conflict and automatic reacquisition'
    Show-TestWindow $display.Bounds
    Wait-Probe { Test-Available } 'pause again'
    $form.Hide()
    Stop-Editor
    Start-Editor
    Wait-Probe { !(Test-Available) } 'restart'
    Show-TestWindow $display.Bounds
    Wait-Probe { Test-Available } 'restart pause'
    $editor.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    [void][ShortcutProbe]::SetForegroundWindow($editor.Current.NativeWindowHandle)
    Wait-Probe { [ShortcutProbe]::GetForegroundWindow() -eq $editor.Current.NativeWindowHandle -and !(Test-Available) } 'switch back while external window still fullscreen'
    Show-TestWindow $display.Bounds
    Wait-Probe { Test-Available } 'return to fullscreen'
    Show-TestWindow $display.WorkingArea
    if ($display.WorkingArea -ne $display.Bounds) { Wait-Probe { !(Test-Available) } 'work area is not fullscreen' }
    Write-Output 'PASS restart, task switch, return and working area'
    Show-TestWindow $display.Bounds
    Wait-Probe { Test-Available } 'pause before disabling'
    Switch-Check 'GlobalF1'
    $form.Hide()
    Wait-Probe { [IO.File]::ReadAllText($path) -eq '0' } 'persist disabled'
    Start-Sleep -Milliseconds 800
    if (!(Test-Available)) {throw 'Disabled global key reacquired'}
    Switch-Check 'PauseFullscreen'
    Wait-Probe { [IO.File]::ReadAllText($pref) -eq '0' } 'save pause off'
    Stop-Editor
    Write-Output 'PASS disable while paused and persist both settings off'
} finally {
    [void][ShortcutProbe]::UnregisterHotKey($form.Handle,812)
    $form.Dispose()
    if ($app -and !$app.HasExited) { $app.Kill($true); $app.WaitForExit() }
}

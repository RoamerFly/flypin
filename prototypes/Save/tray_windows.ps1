param([Parameter(Mandatory)][string]$Fixture)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
$root=[System.Windows.Automation.AutomationElement]::RootElement
$children=[System.Windows.Automation.TreeScope]::Children
$desc=[System.Windows.Automation.TreeScope]::Descendants
$all=[System.Windows.Automation.Condition]::TrueCondition
function Get-TrayRoot($class) {
    $root.FindFirst($children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ClassNameProperty,$class))
}
$taskbar=Get-TrayRoot 'Shell_TrayWnd'
function Invoke-TrayControl($control) {
    $control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Get-HiddenButton {
    $taskbar.FindAll($desc,$all) |Where-Object { $_.Current.AutomationId -eq 'SystemTrayIcon' -and $_.Current.Name -match '隐藏|溢出|hidden|overflow' }
}

Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class TrayPointer {
    [DllImport("user32.dll")] public static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] public static extern bool CloseClipboard();
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window,uint flags);
    public static IntPtr Hit(int x,int y) => GetAncestor(WindowFromPoint(new System.Drawing.Point(x,y)),2);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr key, IntPtr flags);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out System.Drawing.Point p);
    [DllImport("user32.dll")] public static extern void mouse_event(uint button,uint x,uint y,uint data,UIntPtr extra);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
}
"@ -ReferencedAssemblies System.Drawing.Primitives
$tip = 'FlyPin · 截图与贴图'
function Find-TrayIcon($parent) {
    if ($parent) {
        $parent.FindFirst($desc,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$tip))
    }
}
function Get-ProbeIcon {
    $direct=Find-TrayIcon $taskbar
    if ($direct) { return $direct }
    $popup=Get-TrayRoot 'TopLevelWindowForOverflowXamlIsland'
    if (!$popup) {
        $button=Get-HiddenButton
        if (!$button) { throw 'Missing notification overflow button' }
        Invoke-TrayControl $button
        Start-Sleep -Milliseconds 500
        $popup=Get-TrayRoot 'TopLevelWindowForOverflowXamlIsland'
    }
    Find-TrayIcon $popup
}
function Open-ProbeMenu([int]$attempt=0) {
    $icon=Get-ProbeIcon
    if (!$icon -or $icon.Current.Name -ne $tip) {throw 'Missing private FlyPin tray icon'}
    Start-Sleep -Milliseconds 300
    $rect=$icon.Current.BoundingRectangle
    Write-Output "Target $rect $($icon.Current.ClassName) $($icon.Current.IsOffscreen)"
    if ($rect.Width -lt 8 -or $rect.Height -lt 8) { throw 'No area' }
    $pos=[System.Windows.Point]::new([int]($rect.X+$rect.Width/2),[int]($rect.Y+$rect.Height/2))
    $before=[System.Drawing.Point]::Empty
    if (![TrayPointer]::GetCursorPos([ref]$before)) {throw 'Pointer unavailable'}
    if (([TrayPointer]::GetAsyncKeyState(1) -lt 0) -or ([TrayPointer]::GetAsyncKeyState(2) -lt 0)) {throw 'Pointer busy'}
    [void][TrayPointer]::SetCursorPos($pos.X,$pos.Y)
    try {
        Start-Sleep -Milliseconds 100
        $now=[System.Drawing.Point]::Empty
        [void][TrayPointer]::GetCursorPos([ref]$now)
        if ([Math]::Abs($now.X-$pos.X) -gt 1 -or [Math]::Abs($now.Y-$pos.Y) -gt 1) {throw 'Pointer moved'}
        $hit=[System.Windows.Automation.AutomationElement]::FromPoint($pos)
        if ($hit.Current.Name -ne $tip) {
            if ($hit.Current.ClassName -ne 'TopLevelWindowForOverflowXamlIsland') { throw "Unexpected class $($hit.Current.ClassName)" }
            $matchesAtPoint=@($hit.FindAll($desc,$all) | Where-Object { $_.Current.ClassName -eq 'SystemTray.NormalButton' -and $_.Current.BoundingRectangle.Contains($pos) })
            if ($matchesAtPoint.Count -ne 1 -or $matchesAtPoint[0].Current.Name -ne $tip) {
                if ($attempt -ge 2) {throw "Unstable tray icon location, hits $($matchesAtPoint.Count)"}
                [void][TrayPointer]::SetCursorPos($before.X,$before.Y)
                Start-Sleep -Milliseconds 600
                Open-ProbeMenu ($attempt+1)
                return
            }
        }
        [TrayPointer]::mouse_event(8,0,0,0,[UIntPtr]::Zero)
        [TrayPointer]::mouse_event(16,0,0,0,[UIntPtr]::Zero)
        Start-Sleep -Milliseconds 500
    } finally {
        [void][TrayPointer]::GetCursorPos([ref]$now)
        if ($now.X -eq $pos.X -and $now.Y -eq $pos.Y) { [void][TrayPointer]::SetCursorPos($before.X,$before.Y) }
    }
}
function Get-FixtureWindow($class) {
    $root.FindAll($children,$owner) | Where-Object { $_.Current.ClassName -eq $class }
}
function Wait-FixtureState([scriptblock]$test,$stage) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while (!(& $test)) {
        if ($clock.Elapsed.TotalSeconds -gt 6 -or $process.HasExited) {
            throw "Failed $stage, windows $($root.FindAll($children,$owner) | ForEach-Object { $_.Current.ClassName })"
        }
        Start-Sleep -Milliseconds 100
    }
}
function Invoke-FixtureMenu($label) {
    Open-ProbeMenu
    $menu=Get-FixtureWindow 'TrayPopupRoot'
    if (!$menu) {throw 'Missing native menu'}
    $items=@($menu.FindAll($desc,$all) | Where-Object { $_.Current.ClassName -eq 'NativeMenuItemPresenter' -and $_.Current.Name })
    $names=($items | ForEach-Object { $_.Current.Name }) -join '|'
    # The isolated Windows fixture supports live window pins and has no update host.
    $expected = @(
        '截图','自定义 / 延时截图','截图并复制','打开 FlyPin','截图问答','贴出剪贴板内容','实时窗口贴图',
        '多图拼接…  Ctrl+J','网页录课…','剪辑录屏…  Ctrl+Shift+J','打印图片…  Ctrl+P',
        '截图历史','贴图组','恢复上次关闭的贴图','关闭全部贴图','找回贴图','设置与关于…  Alt+S','退出 FlyPin'
    )
    if ($names -cne ($expected -join '|')) { throw "Unexpected menu $names" }
    $item=$items | Where-Object { $_.Current.Name -eq $label }
    if ($label -eq '贴出剪贴板内容') {
        # Deny clipboard access only during the request. Never read or replace user data.
        if (![TrayPointer]::OpenClipboard(0)) { throw 'Clipboard already busy' }
        try {
            $before=[TrayPointer]::GetClipboardSequenceNumber()
            Invoke-TrayControl $item
            $clock=[Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Milliseconds 50
                $status=$editor.FindAll($desc,$all) | Where-Object { $_.Current.Name -in @('无法读取剪贴板，请稍后重试。','请先复制图片、文字或文件。') }
            } until ($status -or $clock.ElapsedMilliseconds -gt 1800)
            if (!$status -or (Get-FixtureWindow 'PinWindow')) { throw 'Missing busy clipboard response' }
            if ($before -ne [TrayPointer]::GetClipboardSequenceNumber()) { throw 'Clipboard changed' }
            Write-Output "PASS busy clipboard, no pin, sequence unchanged, $($status.Current.Name)"
        } catch {
            if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit(1500) | Out-Null }
            throw
        } finally { [TrayPointer]::CloseClipboard() | Out-Null }
    } else { Invoke-TrayControl $item }
    Start-Sleep -Milliseconds 600
    Write-Output "Action $label"
}
function Get-FixturePicker {
    $root.FindAll($children,$owner) | Where-Object { $_.Current.Name -eq '选择截图区域' }
}
function Get-FixturePixels($box) {
    $image=[System.Drawing.Bitmap]::new([int]$box.Width,[int]$box.Height)
    $graphics=[System.Drawing.Graphics]::FromImage($image)
    try {
        $graphics.CopyFromScreen([int]$box.X,[int]$box.Y,0,0,$image.Size)
        return $image
    } finally { $graphics.Dispose() }
}
function Test-ErrorPixels($before,$box) {
    # The unselected picker area overlays RGBA(0,12,22,110).
    $after=Get-FixturePixels $box
    $red=0
    $matching=0
    try {
        for ($y=0;$y -lt $after.Height;$y++) {
            for ($x=0;$x -lt $after.Width;$x++) {
                $p=$before.GetPixel($x,$y)
                if ($p.R-$p.G -lt 50 -or $p.R-$p.B -lt 70) {continue}
                $red++
                $q=$after.GetPixel($x,$y)
                if ([Math]::Abs($q.R-$p.R*145/255) -le 4 -and
                    [Math]::Abs($q.G-($p.G*145+12*110)/255) -le 4 -and
                    [Math]::Abs($q.B-($p.B*145+22*110)/255) -le 4) { $matching++ }
            }
        }
        if ($red -lt 80 -or $matching -lt $red*.95) {throw "Error not visible in picker $matching/$red"}
        Write-Output "PASS error label rendered in capture preview $matching/$red text pixels"
    } finally { $after.Dispose() }
}
function Test-TrayCapture($action,$before=$null,$box=$null) {
    if ($action -eq 'menu') { Invoke-FixtureMenu '截图' }
    elseif ($action -eq 'dialog-F1') {
        if ($modal.Current.ProcessId -ne $process.Id -or !$modalHandle) {throw 'Wrong F1 target'}
        if (![TrayPointer]::PostMessageW($modalHandle,256,112,1)) {throw 'F1 delivery failed'}
    }
    else { Invoke-TrayControl (Get-ProbeIcon) }
    Wait-FixtureState { Get-FixturePicker } 'start capture'
    $picker=@(Get-FixturePicker)
    if ($picker.Count -ne 1 -or $picker[0].Current.ProcessId -ne $process.Id) { throw 'Duplicate capture' }
    $pickHandle=$picker[0].Current.NativeWindowHandle
    if ($before) {
        Start-Sleep -Milliseconds 350
        if (!$picker[0].Current.BoundingRectangle.Contains($box)) {throw 'Error not on captured monitor'}
        Test-ErrorPixels $before $box
    }
    if (!$pickHandle -or ![TrayPointer]::PostMessageW($pickHandle,256,27,1)) {throw 'Cannot cancel capture'}
    Wait-FixtureState { !(Get-FixturePicker) -and (Get-FixtureWindow 'SaveWindow') } 'return to editor'
    if ((Get-FixtureWindow 'SaveWindow').Current.NativeWindowHandle -ne $handle) { throw 'Editor replaced' }
    Write-Output "PASS $action capture, scoped Esc, same editor restored"
}
function Get-RecoveryDialog {
    $editor.FindAll($children,$owner) | Where-Object { $_.Current.Name -like '恢复录屏*' -and $_.Current.NativeWindowHandle }
}
function Invoke-FixtureButton($window,$label) {
    $button=$window.FindAll($desc,$all) | Where-Object { $_.Current.Name -eq $label -and $_.Current.ClassName -eq 'Button' }
    if (!$button -or $button.Current.ProcessId -ne $process.Id) { throw "Missing button $label" }
    Invoke-TrayControl $button
}
if (Get-TrayRoot 'TopLevelWindowForOverflowXamlIsland') {throw 'Notification flyout already in use'}
if (Get-Process -Name 'FlyPin.Save' -ErrorAction SilentlyContinue) {throw 'Another editor prototype is running'}
$exe=Join-Path $Fixture 'FlyPin.Save.exe'
$picture=Join-Path $Fixture '测试.png'
$process=Start-Process -FilePath $exe -ArgumentList ('"'+$picture+'"') -WorkingDirectory $Fixture -WindowStyle Hidden -PassThru
try {
    $owner=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$process.Id)
    Wait-FixtureState { Get-FixtureWindow 'SaveWindow' } 'open editor'
    Start-Sleep -Milliseconds 800
    $editor=Get-FixtureWindow 'SaveWindow'
    $handle=$editor.Current.NativeWindowHandle
    Wait-FixtureState { @(Get-FixtureWindow 'PinWindow').Count -eq 4 } 'restore GIF, file, text and color'
    $gif=Get-FixtureWindow 'PinWindow' | Where-Object {
        $bounds=$_.Current.BoundingRectangle
        [Math]::Abs($bounds.Width/$bounds.Height-154/98) -lt .03
    }
    if (@($gif).Count -ne 1) { throw 'GIF pin missing' }
    function Get-GifColor {
        $box=$gif.Current.BoundingRectangle
        if ([TrayPointer]::Hit(($box.X+$box.Width/2),($box.Y+$box.Height/2)).ToInt64() -ne $gif.Current.NativeWindowHandle) { return -1 }
        $sample=Get-FixturePixels ([Windows.Rect]::new($box.X+$box.Width/2,$box.Y+$box.Height/2,1,1))
        try { $sample.GetPixel(0,0).ToArgb() -band 0xffffff } finally { $sample.Dispose() }
    }
    function Send-GifKey($key) {
        if (![TrayPointer]::PostMessageW($gif.Current.NativeWindowHandle,256,$key,1)) {throw 'GIF key failed'}
        [void][TrayPointer]::PostMessageW($gif.Current.NativeWindowHandle,257,$key,1)
    }
    Wait-FixtureState {
        $bounds=$gif.Current.BoundingRectangle
        [TrayPointer]::Hit(($bounds.X+$bounds.Width/2),($bounds.Y+$bounds.Height/2)).ToInt64() -eq $gif.Current.NativeWindowHandle
    } 'visible GIF on unlocked desktop'
    Wait-FixtureState { (Get-GifColor) -eq 0x00ff00 } 'render first paused green frame'
    Start-Sleep -Milliseconds 460
    if ((Get-GifColor) -ne 0x00ff00) {throw 'GIF did not stay paused'}
    Send-GifKey 49
    Wait-FixtureState { $gif.Current.BoundingRectangle.Height -gt $gif.Current.BoundingRectangle.Width } 'rotate to portrait'
    Send-GifKey 54
    Wait-FixtureState { (Get-GifColor) -eq 0xff00ff } 'invert green frame'
    Send-GifKey 32
    Wait-FixtureState { (Get-GifColor) -eq 0xffff00 } 'advance to inverted blue'
    Send-GifKey 32
    Send-GifKey 53
    Send-GifKey 55
    Wait-FixtureState {
        $value=Get-GifColor
        $channel=$value -band 255
        $value -eq 65793*$channel -and [Math]::Abs($channel-251) -le 2
    } 'compose gray invert brightness'
    Send-GifKey 48
    Wait-FixtureState { (Get-GifColor) -eq 0x0000ff -and $gif.Current.BoundingRectangle.Width -gt $gif.Current.BoundingRectangle.Height } 'reset to original blue'
    Write-Output 'PASS rotated inverted live GIF, grayscale, brightness and reset'
    Start-Sleep -Milliseconds 520
    $still=Get-GifColor
    if ($still -ne 0x0000ff) {throw 'GIF did not pause on blue'}
    Send-GifKey 70
    $base=Join-Path $Fixture ('env/data/pin-prototype/'+('e'*32))
    Wait-FixtureState { (Test-Path "$base.png") -and !(Test-Path "$base.gif") } 'freeze to PNG'
    $result=[Drawing.Bitmap]::new("$base.png")
    try {
        if (($result.GetPixel(76,48).ToArgb() -band 0xffffff) -ne $still) {throw 'Frozen frame changed'}
    } finally { $result.Dispose() }
    $gif.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Wait-FixtureState { @(Get-FixtureWindow 'PinWindow').Count -eq 3 } 'close frozen image'
    Write-Output 'PASS GIF green paused frame, blue playback, pause, freeze and match PNG'
    $kinds=@()
    foreach ($w in @(Get-FixtureWindow 'PinWindow')) {
        $labels=@($w.FindAll($desc,$all) | ForEach-Object { $_.Current.Name })
        if ($labels -contains '复制原文') {
            if ($labels -notcontains '文字贴图回归 & Notes') {throw 'Text pin contents changed'}
            $kinds+='text'
        } elseif ($labels -contains '复制原始值') {
            foreach ($label in @('HEX','RGB','HSV','HSL','CMYK','归一化 RGBA','#00FF0088','rgba(0, 255, 0, 0.533)')) {
                if ($labels -notcontains $label) {throw "Missing $label, got $labels"}
            }
            $kinds+='color'
        } else { continue }
        $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    }
    if ($kinds -notcontains 'text' -or $kinds -notcontains 'color') {throw "Unexpected pin types $kinds"}
    Wait-FixtureState { @(Get-FixtureWindow 'PinWindow').Count -eq 1 } 'restore file card'
    Write-Output 'PASS restored Unicode text and alpha color with six format labels'
    $card=Get-FixtureWindow 'PinWindow'
    function Test-CardRow($name) {
        $card.FindAll($desc,$all) | Where-Object { $_.Current.Name -eq (Join-Path $Fixture $name) }
    }
    Wait-FixtureState { Test-CardRow '末图 #2%.PNG' } 'restored last selection'
    Invoke-FixtureButton $card '上一页'
    Wait-FixtureState { Test-CardRow '测试.png' } 'page up'
    Invoke-FixtureButton $card '下一页'
    Wait-FixtureState { Test-CardRow '末图 #2%.PNG' } 'page down'
    Invoke-FixtureButton $card '分别贴出图片'
    Wait-FixtureState { @(Get-FixtureWindow 'PinWindow').Count -eq 3 } 'create two image pins'
    Start-Sleep -Milliseconds 500
    $windows=@(Get-FixtureWindow 'PinWindow')
    $sizes=@($windows | ForEach-Object { $_.Current.BoundingRectangle.Width/$card.Current.BoundingRectangle.Width*422 })
    foreach ($expected in @(140,186,422)) {
        if (!($sizes | Where-Object { [Math]::Abs($_-$expected) -le 2 })) {throw "Wrong image widths $sizes"}
    }
    foreach ($w in $windows) {
        $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    }
    Wait-FixtureState { !(Get-FixtureWindow 'PinWindow') } 'remove file card and image pins'
    Write-Output 'PASS restored file card selection, paging, split two images and skip four items'
    $second=Start-Process -FilePath $exe -WorkingDirectory $Fixture -WindowStyle Hidden -PassThru
    try {
        if (!$second.WaitForExit(7000) -or $second.ExitCode -ne 0) { throw 'Second launch failed' }
    } finally {
        if (!$second.HasExited) { $second.Kill($true); $second.WaitForExit() }
        $second.Dispose()
    }
    Write-Output 'PASS second launch forwarded'
    Start-Sleep -Milliseconds 350
    $editor.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
    Wait-FixtureState { [TrayPointer]::IsIconic($handle) } 'minimize'
    Invoke-FixtureMenu '打开 FlyPin'
    Wait-FixtureState { ![TrayPointer]::IsIconic($handle) } 'restore editor'
    Write-Output 'PASS restore editor'
    Invoke-FixtureMenu '贴出剪贴板内容'
    Test-TrayCapture 'menu'
    Test-TrayCapture 'icon'
    Invoke-FixtureButton $editor '恢复录屏'
    Wait-FixtureState { Get-RecoveryDialog } 'recovery dialog'
    $modal=Get-RecoveryDialog
    $modalHandle=$modal.Current.NativeWindowHandle
    Invoke-FixtureButton $modal '恢复并保存'
    Wait-FixtureState { $modal.Current.Name -like '*未完成*' } 'show failure'
    Invoke-FixtureMenu '退出 FlyPin'
    if ($process.HasExited -or !(Get-RecoveryDialog)) {throw 'Exit lost error dialog'}
    $errorLabel=$modal.FindAll($desc,$all) | Where-Object { $_.Current.Name -eq '录屏目录不完整。' }
    if (!$errorLabel -or $errorLabel.Current.ProcessId -ne $process.Id) {throw 'Missing recovery label'}
    $box=$errorLabel.Current.BoundingRectangle
    $reference=Get-FixturePixels $box
    try {
        Test-TrayCapture 'menu' $reference $box
        Start-Sleep -Milliseconds 350
        Test-TrayCapture 'dialog-F1' $reference $box
    } finally { $reference.Dispose() }
    if ((Get-RecoveryDialog).Current.NativeWindowHandle -ne $modalHandle -or $modal.Current.Name -notlike '*未完成*') {throw 'Error dialog replaced'}
    Write-Output 'PASS tray exit blocked, error retained during cancelled screenshot'
    Invoke-FixtureButton $modal '取消'
    Wait-FixtureState { !(Get-RecoveryDialog) } 'dismiss failure'
    Invoke-FixtureButton $editor '贴图'
    Wait-FixtureState { Get-FixtureWindow 'PinWindow' } 'create pin'
    $pin=Get-FixtureWindow 'PinWindow'
    $pinHandle=$pin.Current.NativeWindowHandle
    $original=$pin.Current.BoundingRectangle
    $area=$editor.Current.BoundingRectangle
    if (![TrayPointer]::SetWindowPos($pinHandle,0,($area.X+60),($area.Y+85),0,0,21)) {throw 'Cannot move pin'}
    Start-Sleep -Milliseconds 450
    $moved=$pin.Current.BoundingRectangle
    if ([Math]::Abs($moved.X-$original.X) -lt 30) { throw 'No movement' }
    $cx=[int]($moved.X+$moved.Width/2)
    $cy=[int]($moved.Y+$moved.Height/2)
    if ([TrayPointer]::Hit($cx,$cy).ToInt64() -ne $pinHandle) { throw 'Moved pin not interactive' }
    if (![TrayPointer]::PostMessageW($pinHandle,256,80,1)) {throw 'Cannot toggle pin passthrough'}
    Wait-FixtureState { [TrayPointer]::Hit($cx,$cy).ToInt64() -eq $handle } 'editor beneath pass-through pin'
    Invoke-FixtureMenu '找回贴图'
    Wait-FixtureState { [Math]::Abs($pin.Current.BoundingRectangle.X-$moved.X) -gt 30 } 'recover pin'
    $center=$pin.Current.BoundingRectangle
    Wait-FixtureState { [TrayPointer]::Hit(($center.X+$center.Width/2),($center.Y+$center.Height/2)).ToInt64() -eq $pinHandle } 'restored hit test'
    Write-Output 'PASS Windows hit test pin, underlying editor, recovered pin'
    Write-Output "PASS moved pin $moved recovered to $($pin.Current.BoundingRectangle)"
    Invoke-FixtureMenu '截图问答'
    Wait-FixtureState { Get-FixtureWindow 'QuestionWindow' } 'open questions'
    $question=(Get-FixtureWindow 'QuestionWindow').Current.NativeWindowHandle
    Invoke-FixtureMenu '截图问答'
    $dialogs=@(Get-FixtureWindow 'QuestionWindow')
    if ($dialogs.Count -ne 1 -or $dialogs[0].Current.NativeWindowHandle -ne $question) {throw 'Question window replaced'}
    Write-Output 'PASS question window reuse'
    Invoke-FixtureMenu '退出 FlyPin'
    if (!$process.WaitForExit(7000) -or $process.ExitCode -ne 0) {throw 'Failed exit'}
    if (Get-ProbeIcon) {throw 'Icon remained after exit'}
    Write-Output 'PASS clean exit and icon removal'
} finally {
    if (!$process.HasExited) {
        try {
            if ($editor) {
                $modal=Get-RecoveryDialog
                if ($modal) { $modal.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
                Start-Sleep -Milliseconds 250
                $editor.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
                [void]$process.WaitForExit(2000)
            }
        } catch { Write-Warning 'Unable to request window close' }
        if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
    }
    $process.Dispose()
    if (Get-TrayRoot 'TopLevelWindowForOverflowXamlIsland') { Invoke-TrayControl (Get-HiddenButton) }
}

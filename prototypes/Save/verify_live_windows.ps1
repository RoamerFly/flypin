param([Parameter(Mandatory)][string]$Fixture, [switch]$LegacyDpi)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
if ($LegacyDpi) {
    Add-Type -Name LegacyWindow -Namespace LiveFixture -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern uint GetDpiForWindow(IntPtr window);
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern bool GetWindowRect(IntPtr handle, [System.Runtime.InteropServices.Out] int[] bounds);
public static int[] PhysicalSize(IntPtr window) {
    var before=SetThreadDpiAwarenessContext((IntPtr)(-4));
    try {
        var r=new int[4];
        if (!GetWindowRect(window,r)) throw new InvalidOperationException();
        return new int[]{r[2]-r[0],r[3]-r[1]};
    } finally { SetThreadDpiAwarenessContext(before); }
}
"@
    if (![LiveFixture.LegacyWindow]::SetThreadDpiAwarenessContext([IntPtr](-1))) { throw 'No legacy DPI context' }
} else {
    [void][System.Windows.Forms.Application]::SetHighDpiMode([System.Windows.Forms.HighDpiMode]::PerMonitorV2)
}
function Wait-LiveFixture([int]$milliseconds=160) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        [Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 5
    } until ($clock.ElapsedMilliseconds -ge $milliseconds)
}
function Read-LiveBytes([int]$length) {
    $data=[byte[]]::new($length)
    $stream=$worker.StandardOutput.BaseStream
    $n=0
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while ($n -lt $length) {
        $part=$stream.ReadAsync($data,$n,$length-$n)
        while (!$part.IsCompleted) {
            if ($clock.ElapsedMilliseconds -gt 6000) { throw 'Worker read timed out' }
            Wait-LiveFixture 5
        }
        $count=$part.GetAwaiter().GetResult()
        if (!$count) { throw 'Unexpected end of window data' }
        $n+=$count
    }
    return ,$data
}
function Test-LiveFrame($request,$width,$height,$color) {
    $worker.StandardInput.WriteLine($request)
    $size=Read-LiveBytes 8
    if ([BitConverter]::ToInt32($size,0) -ne $width -or [BitConverter]::ToInt32($size,4) -ne $height) {
        throw 'Unexpected dimensions'
    }
    $bytes=Read-LiveBytes ($width*$height*4)
    for ($i=0;$i -lt $bytes.Length;$i+=4) {
        if ($bytes[$i] -ne $color.B -or $bytes[$i+1] -ne $color.G -or $bytes[$i+2] -ne $color.R) {
            throw "Unexpected BGR at $i ($($bytes[$i]),$($bytes[$i+1]),$($bytes[$i+2]))"
        }
    }
}
function New-LiveFixture($color,$title) {
    $form=[Windows.Forms.Form]::new()
    $form.Text=$title
    $form.FormBorderStyle='None'
    $form.ShowInTaskbar=$false
    $form.StartPosition='Manual'
    $form.BackColor=$color
    $form.Bounds=[Drawing.Rectangle]::new(40,45,220,128)
    $form.Show()
    $form.Refresh()
    Wait-LiveFixture
    return $form
}
$program=(Resolve-Path -LiteralPath $Fixture).Path
foreach ($reason in 'resize','hide','destroy') {
    $source=$cover=$worker=$null
    try {
        $title="FlyPin-test-"+[guid]::NewGuid().ToString('N')
        $source=New-LiveFixture ([Drawing.Color]::Lime) $title
        $info=[Diagnostics.ProcessStartInfo]::new($program,'--live-window-worker')
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardInput=$info.RedirectStandardOutput=$true
        $worker=[Diagnostics.Process]::Start($info)
        $n=[BitConverter]::ToInt32((Read-LiveBytes 4),0)
        if ($n -le 0 -or $n -gt 4194304) { throw 'Invalid list' }
        $names=@([Text.Encoding]::UTF8.GetString((Read-LiveBytes $n)) | ConvertFrom-Json)
        $index=-1
        for ($i=0;$i -lt $names.Count;$i++) {
            if ($names[$i].StartsWith($title)) { $index=$i }
        }
        if ($index -lt 0) { throw 'Test window missing from picker' }
        $worker.StandardInput.WriteLine([string]$index)
        if ($LegacyDpi) {
            if ([LiveFixture.LegacyWindow]::GetDpiForWindow($source.Handle) -ne 96) { throw 'Not DPI unaware' }
            $w,$h=[LiveFixture.LegacyWindow]::PhysicalSize($source.Handle)
            Write-Output "Legacy 220x128 physical ${w}x${h}"
            Test-LiveFrame 'frame' $w $h ([Drawing.Color]::Lime)
            $patch=[Windows.Forms.Panel]::new()
            $patch.Bounds=[Drawing.Rectangle]::new(132,76,88,52)
            $patch.BackColor=[Drawing.Color]::Blue
            $source.Controls.Add($patch)
            $source.Refresh()
            Wait-LiveFixture
            $x=[int][Math]::Ceiling(134*$w/220)
            $y=[int][Math]::Ceiling(78*$h/128)
            $cw=$w-$x
            $ch=$h-$y
            Test-LiveFrame "area $x $y $cw $ch" $cw $ch ([Drawing.Color]::Blue)
            Test-LiveFrame "area $($w-1) $($h-1) 1 1" 1 1 ([Drawing.Color]::Blue)
            Test-LiveFrame "area $($x-10) $($y-10) 3 3" 3 3 ([Drawing.Color]::Lime)
            if ($w -eq 220 -and $h -eq 128) { Write-Output 'UNTESTED scaling on a 100 percent display' }
            Write-Output 'PASS legacy full frame, offset selection, outer pixel and adjacent background'
            return
        }
        Test-LiveFrame 'frame' 220 128 ([Drawing.Color]::Lime)
        $source.Location=[Drawing.Point]::new(80,65)
        $cover=New-LiveFixture ([Drawing.Color]::Yellow) 'FlyPin test cover'
        $cover.Bounds=$source.Bounds
        $cover.BringToFront()
        $source.BackColor=[Drawing.Color]::Red
        $patch=[Windows.Forms.Panel]::new()
        $patch.Bounds=[Drawing.Rectangle]::new(30,22,92,51)
        $patch.BackColor=[Drawing.Color]::Blue
        $source.Controls.Add($patch)
        $source.Refresh()
        Wait-LiveFixture
        Test-LiveFrame 'area 30 22 92 51' 92 51 ([Drawing.Color]::Blue)
        switch ($reason) {
            'resize' { $source.Width=243 }
            'hide' { $source.Hide() }
            'destroy' { $source.Close() }
        }
        Wait-LiveFixture
        $worker.StandardInput.WriteLine('frame')
        for ($i=0;$i -lt 100 -and !$worker.HasExited;$i++) { Wait-LiveFixture 25 }
        if (!$worker.HasExited -or $worker.ExitCode -ne 3) { throw "Worker failed to stop after $reason" }
        Write-Output "PASS native Windows full frame, move, covered update, exact crop, $reason"
    } finally {
        if ($worker) {
            if (!$worker.HasExited) { $worker.Kill(); [void]$worker.WaitForExit(3000) }
            $worker.Dispose()
        }
        if ($cover) { $cover.Dispose() }
        if ($source) { $source.Dispose() }
    }
}

# The editor will select only this uniquely titled generated form. The test
# exercises the Avalonia picker, frame loop and freeze without taking input focus
# from another app to send keys or using the system clipboard.
Add-Type -Name NativePause -Namespace LiveFixture -MemberDefinition @"
[System.Runtime.InteropServices.DllImport("kernel32.dll")]
private static extern void Sleep(uint milliseconds);
public static long Pause(string stage, int limit) {
    var watch=System.Diagnostics.Stopwatch.StartNew();
    System.IO.File.WriteAllText(stage+".blocked","");
    while (!System.IO.File.Exists(stage+".done") && watch.ElapsedMilliseconds<limit) Sleep(10);
    return watch.ElapsedMilliseconds;
}
"@
$token=[guid]::NewGuid().ToString("N")
$dir=[IO.Directory]::CreateTempSubdirectory("FlyPinLive-").FullName
$inputFile=Join-Path $dir 'sample.png'
$target=Join-Path $dir 'check'
$source=$cover=$app=$null
try {
    $sample=[Drawing.Bitmap]::new(32,32)
    try { $sample.Save($inputFile,[Drawing.Imaging.ImageFormat]::Png) } finally { $sample.Dispose() }
    $source=New-LiveFixture ([Drawing.Color]::Lime) ("FlyPin-test-"+$token)
    $source.Size=[Drawing.Size]::new(320,200)
    $source.Refresh()
    Wait-LiveFixture
    $info=[Diagnostics.ProcessStartInfo]::new($program)
    $info.UseShellExecute=$false
    $info.Environment['FLYPIN_LIVE_FIXTURE']=$token
    $info.Environment['FLYPIN_LIVE_STALL']='1'
    $index=0
    $stages='escape','timeout','freeze'
    foreach ($arg in '--win-live-smoke',$inputFile,$target) { $info.ArgumentList.Add($arg) }
    $app=[Diagnostics.Process]::Start($info)
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $updated=$false
    while (!$app.HasExited -and $timer.ElapsedMilliseconds -lt 40000) {
        # Stop pumping only the synthetic source's UI thread. Check the worker
        # has exited before letting it process another Windows message.
        if ($index -lt $stages.Count -and [IO.File]::Exists("$target/$($stages[$index]).arm")) {
            $stage=$stages[$index]
            $child=@(Get-Process -Name 'FlyPin.Save' | Where-Object { $_.Parent.Id -eq $app.Id -and $_.Path -eq $program })
            if ($child.Count -ne 1) { throw "Expected one worker in $stage" }
            $limit=if ($stage -eq 'timeout') { 12000 } else { 3000 }
            $elapsed=[LiveFixture.NativePause]::Pause("$target/$stage",$limit)
            if ($elapsed -ge $limit) {
                if (Test-Path "$target/failure.txt") { Get-Content "$target/failure.txt" }
                throw "No response in $stage"
            }
            if (!$child[0].HasExited) { throw "Worker still alive in $stage" }
            Write-Output "PASS unresponsive target $stage ${elapsed}ms, worker exited before target resumed"
            $index++
            if ($stage -eq 'timeout') {
                # Retry the same HWND after Escape, then select a fresh source after timeout.
                $source.Dispose()
                $source=New-LiveFixture ([Drawing.Color]::Lime) ("FlyPin-test-"+$token)
                $source.Size=[Drawing.Size]::new(320,200)
                $source.Refresh()
                Wait-LiveFixture
            }
            [IO.File]::WriteAllText("$target/$stage.released",'')
        }
        if (!$updated -and (Test-Path -LiteralPath (Join-Path $target 'next'))) {
            $cover=New-LiveFixture ([Drawing.Color]::Yellow) 'FlyPin test cover'
            $cover.Bounds=$source.Bounds
            $cover.BringToFront()
            $patch=[Windows.Forms.Panel]::new()
            $patch.Bounds=[Drawing.Rectangle]::new(32,20,192,110)
            $patch.BackColor=[Drawing.Color]::Blue
            $source.Controls.Add($patch)
            $source.Refresh()
            $updated=$true
        }
        Wait-LiveFixture 30
    }
    if (!$app.HasExited -or $app.ExitCode -ne 0 -or !$updated -or $index -ne 3) {
        $failure=Join-Path $target 'failure.txt'
        if (Test-Path -LiteralPath $failure) { Get-Content -LiteralPath $failure }
        throw "Live picker failed. Test output $target"
    }
    $saved=[Drawing.Bitmap]::new((Join-Path $target 'frozen.png'))
    try {
        if ($saved.Width -ne 192 -or $saved.Height -ne 110) { throw 'Wrong frozen dimensions' }
        for ($y=0;$y -lt 110;$y++) {
            for ($x=0;$x -lt 192;$x++) {
                if ($saved.GetPixel($x,$y).ToArgb() -ne [Drawing.Color]::Blue.ToArgb()) { throw "Wrong pixel $x $y" }
            }
        }
    } finally { $saved.Dispose() }
    Write-Output 'PASS native Windows Avalonia picker, selected crop refresh, F event, frozen PNG and cleanup'
} finally {
    if ($app) {
        if (!$app.HasExited) { $app.Kill($true); [void]$app.WaitForExit(3000) }
        $app.Dispose()
    }
    if ($cover) { $cover.Dispose() }
    if ($source) { $source.Dispose() }
}

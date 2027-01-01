param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath,[switch]$ContentOnly,[switch]$CaptureInkOnly,[switch]$CaptureLayersOnly,[switch]$PinInkOnly,[switch]$RecordingInkOnly,[switch]$RefreshOnly,[switch]$LayoutOnly,[switch]$OutputOnly,[switch]$GuidesOnly,[switch]$ArchiveOnly,[switch]$HistoryOnly,[switch]$BrowseOnly,[switch]$OcrOnly,[switch]$LegacyOcrOnly,[switch]$OcrDeniedOnly,[switch]$EdgeCodeOnly,[switch]$TableOnly,[switch]$MergedOnly,[switch]$ServicesOnly,[switch]$RecordingHardwareOnly,[switch]$RecordingInputOnly,[switch]$RecordingRecoveryOnly,[switch]$CameraRecoveryOnly,[switch]$EncoderRecoveryOnly,[switch]$PinCrashOnly,[switch]$AccessibleOnly,[switch]$AnimatedOnly,[switch]$MouseFlowOnly)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if (!$ProgramPath) { $ProgramPath=Join-Path $repo 'FlyPin.exe' }
$out=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$run=(New-Item -ItemType Directory (Join-Path $out ('pins-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$app=(New-Item -ItemType Directory (Join-Path $run 'app')).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $app 'FlyPin.exe')
$data=New-Item -ItemType Directory -Force (Join-Path $app 'env/data')
Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value '<Preferences><HideFromCapture>false</HideFromCapture><Hotkeys>false</Hotkeys></Preferences>' -Encoding utf8
$test=Join-Path $app 'PinSmoke.exe'
$sources = 'PinSmoke.cs','SmokeMetrics.cs','DesktopPointer.cs','ContentSmoke.cs','CaptureInkSmoke.cs','ClipboardSmoke.cs','PinInkSmoke.cs','RecordingInkSmoke.cs','RefreshSmoke.cs','LayoutSmoke.cs','OutputSmoke.cs','GuidesSmoke.cs','ArchiveSmoke.cs','HistorySmoke.cs','BrowseSmoke.cs','OcrCopySmoke.cs','EdgeCodeSmoke.cs','TableSmoke.cs','MergedTableSmoke.cs','ServiceSmoke.cs','RecordingHardwareSmoke.cs','RecordingRecoverySmoke.cs','DesktopExtensionsSmoke.cs','AnimatedPinSmoke.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll /r:netstandard.dll "/r:$repo/env/lib/NAudio.Core.dll" "/r:$repo/env/lib/NAudio.Wasapi.dll" "/win32manifest:$repo/app.manifest" "/out:$test" $sources
if($LASTEXITCODE){throw 'Pin verification compilation failed'}
$phases=if($ContentOnly){'payload','content-write','content-read','capture-ink'}else{'write','read','payload','content-write','content-read','capture-ink'}
if($PinInkOnly){$phases=@()}
$phases+=@('pin-ink-write','pin-ink-read')
if($RecordingInkOnly -or $RecordingHardwareOnly -or $RecordingRecoveryOnly -or $CameraRecoveryOnly -or $EncoderRecoveryOnly){
    $phases=if($EncoderRecoveryOnly){"encoder-recovery"}elseif($RecordingRecoveryOnly){"recording-recovery"}elseif($CameraRecoveryOnly){"camera-recovery"}elseif($RecordingHardwareOnly){"recording-hardware"}else{"recording-edited","recording-quick"}
    $bin=New-Item -ItemType Directory (Join-Path $app 'env/bin')
    $lib=New-Item -ItemType Directory (Join-Path $app 'env/lib')
    $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
    Copy-Item -LiteralPath (Join-Path $runtime 'env/bin/ffmpeg.exe') -Destination $bin.FullName
    Copy-Item -LiteralPath "$repo/env/lib/NAudio.Core.dll","$repo/env/lib/NAudio.Wasapi.dll" -Destination $lib.FullName
}
if($OcrOnly -or $LegacyOcrOnly -or $OcrDeniedOnly -or $TableOnly -or $MergedOnly -or $MouseFlowOnly){
    $phases=if($MouseFlowOnly){"mouse-flow"}elseif($MergedOnly){"table-merged"}elseif($TableOnly){"table-edit"}elseif($OcrOnly){"ocr-copy"}elseif($OcrDeniedOnly){"ocr-denied"}else{"ocr-legacy"}
    $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
    $bin=New-Item -ItemType Directory (Join-Path $app "env/bin")
    Copy-Item -LiteralPath (Join-Path $runtime "env/bin/node.exe") -Destination $bin.FullName
    Copy-Item -LiteralPath (Join-Path $runtime "env/ocr") -Destination (Join-Path $app "env/ocr") -Recurse
}
if($RefreshOnly){$phases='refresh','refresh-default'}
if($LayoutOnly){$phases='layout-write','layout-read'}
if($OutputOnly){$phases='output'}
if($GuidesOnly){$phases='guides'}
if($ArchiveOnly){$phases='archive-write','archive-read'}
if($EdgeCodeOnly){
    $phases="edges","codes"
    $lib=New-Item -ItemType Directory (Join-Path $app "env/lib")
    Copy-Item -LiteralPath (Join-Path (Split-Path (Resolve-Path -LiteralPath $ProgramPath)) "env/lib/zxing.dll") -Destination $lib.FullName
}
if($HistoryOnly -or $BrowseOnly){
    $phases=if($BrowseOnly){'browse-write','browse-read'}else{'history-write','history-read'}
    $history=New-Item -ItemType Directory -Force (Join-Path $data.FullName 'history')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixtures/history-019.flypin') -Destination (Join-Path $history.FullName '2026-11-20_09-12-05-000_12345678.flypin')
}
if($ServicesOnly){$phases="services"}
if($RecordingInputOnly){$phases="recording-input"}
if($CaptureInkOnly){$phases="capture-ink"}
if($CaptureLayersOnly){$phases="capture-layers"}
if($PinCrashOnly){$phases='crash-write','crash-read'}
if($AccessibleOnly){$phases='accessible-capture'}
if($AnimatedOnly){$phases='animated-write','animated-read'}
foreach ($phase in $phases){
    if($phase -in 'recording-edited','recording-quick'){
        $theme=if($phase -eq 'recording-edited'){'Light'}else{'Dark'}
        Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value "<Preferences><HideFromCapture>false</HideFromCapture><Hotkeys>false</Hotkeys><Theme>$theme</Theme></Preferences>" -Encoding utf8
    }
    $fixture=$null
    if($phase -in 'layout-read','archive-read'){
        $copy=Join-Path $run '布局异地恢复'
        Copy-Item -LiteralPath $app -Destination $copy -Recurse
        $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
        $bin=New-Item -Force -ItemType Directory (Join-Path $copy 'env/bin')
        Copy-Item -LiteralPath (Join-Path $runtime 'env/bin/node.exe') -Destination $bin.FullName
        Copy-Item -LiteralPath (Join-Path $runtime 'env/ocr') -Destination (Join-Path $copy 'env/ocr') -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
        $fixture=Start-Process -WindowStyle Hidden -PassThru -FilePath (Join-Path $bin.FullName 'node.exe') -ArgumentList ('"'+(Join-Path $PSScriptRoot 'vision-fixture.cjs')+'" "'+$run+'"')
    }
    if($phase -in 'read','history-read','browse-read'){
        $relocated=Join-Path $run '移动后的安装'
        Copy-Item -Recurse -LiteralPath $app -Destination $relocated
        $test=Join-Path $relocated 'PinSmoke.exe'
    }
    if($phase -eq 'browse-read'){
        $node=Join-Path (Split-Path (Resolve-Path -LiteralPath $ProgramPath)) 'env/bin/node.exe'
        $fixture=Start-Process -WindowStyle Hidden -PassThru -FilePath $node -ArgumentList ('"'+(Join-Path $PSScriptRoot 'vision-fixture.cjs')+'" "'+$run+'"')
    }
    if($phase -eq 'content-read'){
        $copy=Join-Path $run '内容贴图便携验证'
        Copy-Item -LiteralPath (Split-Path $test) -Destination $copy -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
    }
    if($phase -in 'pin-ink-read','animated-read'){
        $copy=Join-Path $run '带标注贴图异地恢复'
        Copy-Item -LiteralPath (Split-Path $test) -Destination $copy -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
    }
    $source=$null
    if($AccessibleOnly){
        $chrome=Join-Path $env:ProgramFiles 'Google/Chrome/Application/chrome.exe'
        if(!(Test-Path -LiteralPath $chrome)){throw 'Chrome required for the accessible capture fixture'}
        $html=Join-Path $run 'accessible.html'
        Set-Content -LiteralPath $html -Value '<!doctype html><title>FlyPin Accessible Capture Fixture</title><button style="position:absolute;left:110px;top:30px;width:185px;height:98px">FlyPin sample</button>' -Encoding utf8
        $profile=Join-Path $run 'chrome-test-profile'
        $args='--user-data-dir="'+$profile+'" --force-renderer-accessibility=complete --enable-features=UiaProvider --no-first-run --no-default-browser-check --disable-background-networking --disable-features=ChromeWhatsNewUI --window-position=30,30 --window-size=720,440 --app="'+([Uri]$html).AbsoluteUri+'"'
        $source=Start-Process -FilePath $chrome -ArgumentList $args -PassThru
    }
    if($RecordingInkOnly){
        $ready=Join-Path $run 'target.txt'
        if(Test-Path -LiteralPath $ready){Remove-Item -LiteralPath $ready}
        $source=[Diagnostics.Process]::Start($test,('recording-target "'+$run+'"'))
    }
    try{
        $p=[Diagnostics.Process]::Start($test,($phase+' "'+$run+'"'))
        if($phase -eq 'crash-write'){
            $ready=Join-Path $run 'kill-ready.txt'
            $timeout=[Diagnostics.Stopwatch]::StartNew()
            while(!(Test-Path -LiteralPath $ready) -and !$p.HasExited -and $timeout.Elapsed.TotalSeconds -lt 14){Start-Sleep -Milliseconds 100}
            if(!(Test-Path -LiteralPath $ready)){
                if(!$p.HasExited){$p.Kill();$p.WaitForExit()}
                $report=Join-Path $run 'error.txt'
                if(Test-Path -LiteralPath $report){throw (Get-Content -LiteralPath $report -Raw)}
                throw 'Crash checkpoint did not arrive'
            }
            $p.Kill();$p.WaitForExit()
            continue
        }
        if($OutputOnly){& (Join-Path $PSScriptRoot 'verify-pdf-printer.ps1') -TestProcess $p -RunDirectory $run}
        if(!$p.WaitForExit(45000)){$p.Kill();throw "Timed out during $phase in $run"}
        if($p.ExitCode){throw (Get-Content -Raw -Encoding utf8 (Join-Path $run 'error.txt'))}
    }finally{
        if($fixture){if(!$fixture.HasExited){$fixture.Kill();$fixture.WaitForExit()};$fixture.Dispose()}
        if($p){$p.Dispose()}
        if($source){
            if(!$source.HasExited){[void]$source.CloseMainWindow();if(!$source.WaitForExit(3000)){$source.Kill()}}
            $source.Dispose()
        }
    }
}
if($ServicesOnly){Get-Content (Join-Path $run "services.txt");$run;return}
if($BrowseOnly){Get-Content (Join-Path $run 'browse-*.txt');$run;return}
if($HistoryOnly){Get-Content (Join-Path $run 'history-*.txt');$run;return}
if($ArchiveOnly){Get-Content (Join-Path $run 'archive*.txt');$run;return}
if($GuidesOnly){Get-Content (Join-Path $run 'guides.txt');$run;return}
if($LayoutOnly){Get-Content (Join-Path $run 'layout-*.txt');$run;return}
if($OutputOnly){
    $pdf=Join-Path $run '系统打印.pdf'
    $info=& pdfinfo $pdf
    if($LASTEXITCODE -or !($info -match '^Pages:\s+1\s*$')){throw 'Expected a one-page PDF'}
    & pdftoppm -r 72 -png -singlefile $pdf (Join-Path $run '打印页面')
    if($LASTEXITCODE){throw 'PDF page rasterization failed'}
    Add-Type -AssemblyName System.Drawing
    $page=[Drawing.Bitmap]::new((Join-Path $run '打印页面.png'))
    $original=[Drawing.Bitmap]::new((Join-Path $run '截图成品/选区_185x106.png'))
    try{
        if($page.Width -le $page.Height){throw 'Expected landscape page'}
        $scale=[Math]::Min(($page.Width-72)/185,($page.Height-72)/106)
        $left=($page.Width-185*$scale)/2
        $top=($page.Height-106*$scale)/2
        foreach($point in @(@(10,10),@(28,24),@(118,59),@(96,29),@(172,94))){
            $a=$original.GetPixel($point[0],$point[1])
            $b=$page.GetPixel([int]($left+$point[0]*$scale),[int]($top+$point[1]*$scale))
            if([Math]::Abs($a.R-$b.R)+[Math]::Abs($a.G-$b.G)+[Math]::Abs($a.B-$b.B) -gt 42){throw "Print color mismatch at $point"}
        }
        foreach($x in @(10,($page.Width-10))){if($page.GetPixel($x,[int]($page.Height/2)).ToArgb() -ne [Drawing.Color]::White.ToArgb()){throw 'Print margin mismatch'}}
        "PASS: Microsoft PDF printer, single landscape page, rasterized at 72 DPI ($($page.Width) x $($page.Height)); centered fit, white margins and five image/annotation colors."|Set-Content -Encoding utf8 (Join-Path $run 'print.txt')
    }finally{$original.Dispose();$page.Dispose()}
    Get-Content (Join-Path $run 'output.txt'),(Join-Path $run 'print.txt');$run;return
}
if($MergedOnly){Get-Content (Join-Path $run "merged-ui.txt");$run;return}
if($TableOnly){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    foreach($name in "ruled","unruled"){
        $zip=[IO.Compression.ZipFile]::OpenRead((Join-Path $run ($name+".xlsx")))
        try{
            $reader=[IO.StreamReader]::new($zip.GetEntry("xl/worksheets/sheet1.xml").Open())
            try{[xml]$sheet=$reader.ReadToEnd()}finally{$reader.Dispose()}
            $cells=@($sheet.GetElementsByTagName("t")|ForEach-Object {$_.InnerText})
            if(($cells -join "|") -cne "NAME|CITY|TOTAL|ALPHA|NEW YORK|125|BETA|上海,南站|240"){throw "Exported cells: $cells"}
        }finally{$zip.Dispose()}
    }
    Get-Content (Join-Path $run "table-edit.txt"),(Join-Path $run "*-copy.txt");$run;return
}
if($EdgeCodeOnly){Get-Content (Join-Path $run "edges.txt"),(Join-Path $run "codes.txt");$run;return}
if($OcrOnly -or $LegacyOcrOnly -or $OcrDeniedOnly){Get-Content (Join-Path $run "ocr-*.txt");$run;return}
if($MouseFlowOnly){Get-Content -LiteralPath (Join-Path $run "mouse-flow.txt");$run;return}
if($RefreshOnly){Get-Content (Join-Path $run 'refresh*.txt');$run;return}
if($RecordingInputOnly){Get-Content (Join-Path $run "recording-input.txt");$run;return}
if($RecordingRecoveryOnly -or $CameraRecoveryOnly -or $EncoderRecoveryOnly){Get-Content (Join-Path $run "*-recovery.txt");$run;return}
if($RecordingHardwareOnly){Get-Content (Join-Path $run "hardware-recording.txt");$run;return}
if($RecordingInkOnly){Get-Content (Join-Path $run 'recording-*.txt');$run;return}
if($AnimatedOnly){Get-Content -LiteralPath (Join-Path $run 'animation.txt'),(Join-Path $run 'explorer-registration.txt');$run;return}
if($PinCrashOnly){Get-Content -LiteralPath (Join-Path $run 'crash-pins.txt');$run;return}
if($AccessibleOnly){Get-Content -LiteralPath (Join-Path $run 'accessible-capture.txt');$run;return}
if($CaptureInkOnly){Get-Content (Join-Path $run 'capture-ink.txt');$run;return}
if($CaptureLayersOnly){Get-Content (Join-Path $run 'capture-layers.txt'),(Join-Path $run 'custom-region.txt');$run;return}
Get-Content (Join-Path $run 'pin-ink.txt')
if($PinInkOnly){$run;return}
if(!$ContentOnly){
    'PASS: Ctrl+T at the selected screen rectangle, solo, group rename and removal, rotations, flips, luminance, inversion, brightness, region selection, lock, movement, mouse passthrough and tray recovery; native Save As for view and original PNG; relocated two-process image/group/history restoration and original pixel reset; PNG and Bitmap clipboard formats, transformed PNG pixels including alpha.' | Set-Content -Encoding utf8 (Join-Path $run 'pins.txt')
    Get-Content (Join-Path $run 'pins.txt')
}
Get-Content (Join-Path $run 'content.txt')
Get-Content (Join-Path $run 'capture-ink.txt')
Get-Content (Join-Path $run 'clipboard.txt')
$run

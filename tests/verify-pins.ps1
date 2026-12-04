param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath,[switch]$ContentOnly,[switch]$PinInkOnly,[switch]$RecordingInkOnly,[switch]$RefreshOnly,[switch]$LayoutOnly)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if (!$ProgramPath) { $ProgramPath=Join-Path $repo 'FlyPin.exe' }
$out=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$run=(New-Item -ItemType Directory (Join-Path $out ('pins-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$app=(New-Item -ItemType Directory (Join-Path $run 'app')).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $app 'FlyPin.exe')
$data=New-Item -ItemType Directory -Force (Join-Path $app 'env/data')
Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value '<Preferences><Hotkeys>false</Hotkeys></Preferences>' -Encoding utf8
$test=Join-Path $app 'PinSmoke.exe'
$sources = 'PinSmoke.cs','ContentSmoke.cs','CaptureInkSmoke.cs','ClipboardSmoke.cs','PinInkSmoke.cs','RecordingInkSmoke.cs','RefreshSmoke.cs','LayoutSmoke.cs' | ForEach-Object { Join-Path $PSScriptRoot $_ }
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/win32manifest:$repo/app.manifest" "/out:$test" $sources
if($LASTEXITCODE){throw 'Pin verification compilation failed'}
$phases=if($ContentOnly){'payload','content-write','content-read','capture-ink'}else{'write','read','payload','content-write','content-read','capture-ink'}
if($PinInkOnly){$phases=@()}
$phases+=@('pin-ink-write','pin-ink-read')
if($RecordingInkOnly){
    $phases='recording-edited','recording-quick'
    $bin=New-Item -ItemType Directory (Join-Path $app 'env/bin')
    $lib=New-Item -ItemType Directory (Join-Path $app 'env/lib')
    $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
    Copy-Item -LiteralPath (Join-Path $runtime 'env/bin/ffmpeg.exe') -Destination $bin.FullName
    Copy-Item -LiteralPath (Join-Path $runtime 'env/lib/NAudio.dll') -Destination $lib.FullName
}
if($RefreshOnly){$phases='refresh','refresh-default'}
if($LayoutOnly){$phases='layout-write','layout-read'}
foreach ($phase in $phases){
    $fixture=$null
    if($phase -eq 'layout-read'){
        $copy=Join-Path $run '布局异地恢复'
        Copy-Item -LiteralPath $app -Destination $copy -Recurse
        $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
        $bin=New-Item -Force -ItemType Directory (Join-Path $copy 'env/bin')
        Copy-Item -LiteralPath (Join-Path $runtime 'env/bin/node.exe') -Destination $bin.FullName
        Copy-Item -LiteralPath (Join-Path $runtime 'env/ocr') -Destination (Join-Path $copy 'env/ocr') -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
        $fixture=Start-Process -WindowStyle Hidden -PassThru -FilePath (Join-Path $bin.FullName 'node.exe') -ArgumentList ('"'+(Join-Path $PSScriptRoot 'vision-fixture.cjs')+'" "'+$run+'"')
    }
    if($phase -eq 'read'){
        $relocated=Join-Path $run '移动后的安装'
        Copy-Item -Recurse -LiteralPath $app -Destination $relocated
        $test=Join-Path $relocated 'PinSmoke.exe'
    }
    if($phase -eq 'content-read'){
        $copy=Join-Path $run '内容贴图便携验证'
        Copy-Item -LiteralPath (Split-Path $test) -Destination $copy -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
    }
    if($phase -eq 'pin-ink-read'){
        $copy=Join-Path $run '带标注贴图异地恢复'
        Copy-Item -LiteralPath (Split-Path $test) -Destination $copy -Recurse
        $test=Join-Path $copy 'PinSmoke.exe'
    }
    $source=$null
    if($RecordingInkOnly){
        $ready=Join-Path $run 'target.txt'
        if(Test-Path -LiteralPath $ready){Remove-Item -LiteralPath $ready}
        $source=[Diagnostics.Process]::Start($test,('recording-target "'+$run+'"'))
    }
    try{
        $p=[Diagnostics.Process]::Start($test,($phase+' "'+$run+'"'))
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
if($LayoutOnly){Get-Content (Join-Path $run 'layout-*.txt');$run;return}
if($RefreshOnly){Get-Content (Join-Path $run 'refresh*.txt');$run;return}
if($RecordingInkOnly){Get-Content (Join-Path $run 'recording-*.txt');$run;return}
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

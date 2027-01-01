param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath,[switch]$LargeOnly,[switch]$ActionsOnly,[switch]$PresentationOnly,[switch]$UpwardOnly)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if(!$ProgramPath){$ProgramPath=Join-Path $repo 'FlyPin.exe'}
$out=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$run=(New-Item -ItemType Directory (Join-Path $out ('scroll-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$app=(New-Item -ItemType Directory (Join-Path $run '异地安装')).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $app 'FlyPin.exe')
$data=New-Item -ItemType Directory -Force (Join-Path $app 'env/data')
$hotkeys=if($LargeOnly){'<Hotkeys>true</Hotkeys><CaptureKey>Ctrl+Shift+F10</CaptureKey><PinKey/><DelayKey/><RestoreKey/><ClosePinsKey/>'}else{'<Hotkeys>false</Hotkeys>'}
Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value "<Preferences><HideFromCapture>false</HideFromCapture>$hotkeys<AutoSave>true</AutoSave><AutoEvents>Long</AutoEvents><AutoFolder>env/data/archives</AutoFolder><AutoName>%width%x%height%.png</AutoName><QuickFolder>env/data/quicks</QuickFolder><QuickName>long-%width%x%height%.png</QuickName><QuickNotify>false</QuickNotify></Preferences>" -Encoding utf8
if($ActionsOnly){
    $runtime=Split-Path (Resolve-Path -LiteralPath $ProgramPath)
    $bin=New-Item -ItemType Directory -Path (Join-Path $app 'env/bin')
    Copy-Item -LiteralPath (Join-Path $runtime 'env/bin/node.exe') -Destination $bin.FullName
    Copy-Item -LiteralPath (Join-Path $runtime 'env/ocr') -Destination (Join-Path $app 'env/ocr') -Recurse
}
$test=Join-Path $app 'ScrollSmoke.exe'
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$app/FlyPin.exe" "/win32manifest:$repo/app.manifest" "/out:$test" (Join-Path $PSScriptRoot 'ScrollSmoke.cs') (Join-Path $PSScriptRoot 'SmokeMetrics.cs') (Join-Path $PSScriptRoot 'DesktopPointer.cs')
if($LASTEXITCODE){throw 'Compilation failed'}
$p=[Diagnostics.Process]::Start($test,($(if($LargeOnly){'large '}elseif($UpwardOnly){'up '}elseif($ActionsOnly){'quick '}elseif($PresentationOnly){'layout '})+'"'+$run+'"'))
try{
    if(!$p.WaitForExit(45000)){$p.Kill();throw "Scroll test timed out in $run"}
    if($p.ExitCode){throw (Get-Content -Raw -Encoding utf8 (Join-Path $run 'error.txt'))}
}finally{$p.Dispose()}
$reports=if($LargeOnly -or $ActionsOnly -or $PresentationOnly -or $UpwardOnly){'scroll.txt'}else{'scroll.txt','trim/scroll.txt','matching.txt'}
foreach($report in $reports){Get-Content -LiteralPath (Join-Path $run $report)}
$run

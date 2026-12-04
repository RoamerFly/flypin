param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if(!$ProgramPath){$ProgramPath=Join-Path $repo 'FlyPin.exe'}
$out=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$run=(New-Item -ItemType Directory (Join-Path $out ('scroll-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$app=(New-Item -ItemType Directory (Join-Path $run '异地安装')).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $app 'FlyPin.exe')
$data=New-Item -ItemType Directory -Force (Join-Path $app 'env/data')
Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value '<Preferences><Hotkeys>false</Hotkeys><AutoSave>true</AutoSave><AutoEvents>Long</AutoEvents><AutoFolder>env/data/archives</AutoFolder><AutoName>%width%x%height%.png</AutoName></Preferences>' -Encoding utf8
$test=Join-Path $app 'ScrollSmoke.exe'
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$app/FlyPin.exe" "/win32manifest:$repo/app.manifest" "/out:$test" (Join-Path $PSScriptRoot 'ScrollSmoke.cs')
if($LASTEXITCODE){throw 'Compilation failed'}
$p=[Diagnostics.Process]::Start($test,('"'+$run+'"'))
try{
    if(!$p.WaitForExit(45000)){$p.Kill();throw "Scroll test timed out in $run"}
    if($p.ExitCode){throw (Get-Content -Raw -Encoding utf8 (Join-Path $run 'error.txt'))}
}finally{$p.Dispose()}
foreach($report in 'scroll.txt','trim/scroll.txt','matching.txt'){Get-Content -LiteralPath (Join-Path $run $report)}
$run

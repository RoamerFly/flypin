param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if(!$ProgramPath){$ProgramPath=Join-Path $repo 'FlyPin.exe'}
$out=(New-Item -ItemType Directory -Force $OutputDirectory).FullName
$run=(New-Item -ItemType Directory (Join-Path $out ('annotations-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$app=(New-Item -ItemType Directory (Join-Path $run '测试安装')).FullName
Copy-Item -LiteralPath (Join-Path $repo 'assets/flypin.ico') -Destination (Join-Path $run 'expected.ico')
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $app 'FlyPin.exe')
$data=New-Item -ItemType Directory -Force (Join-Path $app 'env/data')
Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value '<Preferences><HideFromCapture>false</HideFromCapture><Hotkeys>false</Hotkeys></Preferences>' -Encoding utf8
$test=Join-Path $app 'AnnotationSmoke.exe'
& (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$app/FlyPin.exe" "/win32manifest:$repo/app.manifest" "/out:$test" (Join-Path $PSScriptRoot 'AnnotationSmoke.cs')
if($LASTEXITCODE){throw 'Compilation failed'}
foreach($phase in 'write','read'){
    if($phase -eq 'read'){
        $copy=Join-Path $run '移动后'
        Copy-Item -Recurse -LiteralPath $app -Destination $copy
        $test=Join-Path $copy 'AnnotationSmoke.exe'
    }
    $p=[Diagnostics.Process]::Start($test,($phase+' "'+$run+'"'))
    try{
        if(!$p.WaitForExit(30000)){$p.Kill();throw "Timed out during $phase in $run"}
        if($p.ExitCode){throw (Get-Content -Raw -Encoding utf8 (Join-Path $run 'error.txt'))}
    }finally{$p.Dispose()}
}
Get-Content -LiteralPath (Join-Path $run 'annotation.txt')
$run

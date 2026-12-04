param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$ProgramPath,[string]$DeepSeekKeyPath,[string]$YoudaoKeyPath)
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot
if (!$ProgramPath) { $ProgramPath=Join-Path $repo 'FlyPin.exe' }
$out=(New-Item -Force -ItemType Directory -Path $OutputDirectory).FullName
$run=(New-Item -ItemType Directory -Path (Join-Path $out ('session-'+[guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$install=(New-Item -ItemType Directory -Path (Join-Path $run 'portable')).FullName
Copy-Item -LiteralPath $ProgramPath -Destination (Join-Path $install 'FlyPin.exe')
$data=New-Item -ItemType Directory -Path (Join-Path $install 'env/data') -Force
$node=Join-Path (Split-Path (Resolve-Path $ProgramPath)) 'env/bin/node.exe'
$fixture=$null
if(!$DeepSeekKeyPath -and !$YoudaoKeyPath){
    $fixture=Start-Process -WindowStyle Hidden -PassThru -FilePath $node -ArgumentList ('"'+(Join-Path $PSScriptRoot 'vision-fixture.cjs')+'" "'+$run+'"')
}
try {
    if($DeepSeekKeyPath -or $YoudaoKeyPath){
        Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value '<Preferences><Hotkeys>false</Hotkeys></Preferences>' -Encoding utf8
    }else{
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while(!(Test-Path (Join-Path $run 'port.txt')) -and $clock.Elapsed.TotalSeconds -lt 8){Start-Sleep -Milliseconds 50}
    $port=[int](Get-Content (Join-Path $run 'port.txt'))
    $settings='<Preferences><VisionEndpoint>http://127.0.0.1:'+ $port +'/v1/chat/completions</VisionEndpoint><VisionModel>flypin-fixture</VisionModel><Hotkeys>true</Hotkeys><CaptureKey>Ctrl+Shift+F10</CaptureKey><PinKey/><DelayKey/><RestoreKey/><ClosePinsKey/></Preferences>'
    Set-Content -LiteralPath (Join-Path $data.FullName 'settings.xml') -Value $settings -Encoding utf8
    }
    $test=Join-Path $install 'ChatSmoke.exe'
    & (Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe') /nologo /target:winexe /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/win32manifest:$repo/app.manifest" "/out:$test" (Join-Path $PSScriptRoot 'ChatSmoke.cs')
    if ($LASTEXITCODE){throw 'Test compilation failed'}
    $arguments='"'+$run+'"'
    if($DeepSeekKeyPath){$arguments+=' "'+(Resolve-Path -LiteralPath $DeepSeekKeyPath).Path+'"'}
    if($YoudaoKeyPath){$arguments+=' youdao "'+(Resolve-Path -LiteralPath $YoudaoKeyPath).Path+'"'}
    $process=[Diagnostics.Process]::Start($test, $arguments)
    if (!$process.WaitForExit(55000)){ $process.Kill();throw "Test timed out: $run" }
    Get-Content -LiteralPath (Join-Path $run 'chat-test.txt')
    if($process.ExitCode){throw "Chat test failed: $run"}
    $run
} finally { if($fixture){if(!$fixture.HasExited){$fixture.Kill();$fixture.WaitForExit()};$fixture.Dispose()} }

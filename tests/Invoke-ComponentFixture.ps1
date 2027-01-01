# Only call on a fresh, disposable extraction or installation created by the test.
function Invoke-ComponentFixture([string]$app, [string]$zip) {
    $test = Join-Path $app 'Check.exe'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /platform:x64 /codepage:65001 /r:System.IO.Compression.dll /r:System.Drawing.dll "/out:$test" (Join-Path $PSScriptRoot 'ComponentSmoke.cs')
    if ($LASTEXITCODE) { throw 'Could not compile component repair test' }
    & $test $zip
    if ($LASTEXITCODE) { throw 'Component repair failed' }
    $encoder = Join-Path $app 'env/bin/ffmpeg.exe'
    $movie = Join-Path $app '录制 测试.mp4'
    $out = Join-Path $app 'frames.raw'
    & $encoder -nostdin -v error -f lavfi -i 'testsrc2=s=320x160:r=12:d=2' -c:v libx264 $movie
    if ($LASTEXITCODE) { throw 'Repaired FFmpeg encode failed' }
    & $encoder -nostdin -v error -xerror -i $movie -vf 'scale=1:1,format=gray' -fps_mode passthrough -f rawvideo $out
    if ($LASTEXITCODE -or (Get-Item $out).Length -ne 24) { throw 'Incomplete decode' }
    Write-Output 'PASS: repaired FFmpeg encoded and decoded 24 frames'
}

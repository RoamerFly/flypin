# Exercise the packaged entry point on a clean extraction or disposable installation.
function Invoke-BundledChecks([string]$Run, [string]$Out) {
    if (Test-Path -LiteralPath $Out) { throw 'Choose a fresh evidence directory' }
    $exe = Join-Path $Run 'FlyPin.exe'
    $base = Split-Path $Out
    $Phase = Split-Path $Out -Leaf
    $info = [Diagnostics.ProcessStartInfo]::new($exe)
    $info.UseShellExecute = $false
    $info.WorkingDirectory = $base
    $info.ArgumentList.Add('--component-test')
    $info.ArgumentList.Add($out)
    $process = [Diagnostics.Process]::Start($info)
    if (!$process.WaitForExit(90000)) { $process.Kill($true); throw "Timed out in $Phase" }
    $result = Get-Content -LiteralPath "$out/result.txt" -Raw
    if ($process.ExitCode -or !$result.StartsWith('PASS:')) { throw $result }
    foreach ($file in 'ocr.txt','ocr-large.txt') {
        if ((Get-Content -LiteralPath "$out/$file" -Raw).Replace(' ','').Trim() -ne '截图验证') { throw "OCR mismatch: $file" }
    }
    $decoded = Join-Path $out 'sample.pcm'
    & "$run/env/bin/ffmpeg.exe" -nostdin -v error -i "$out/sample.wav" -f s16le $decoded
    if ($LASTEXITCODE -or (Get-Item -LiteralPath $decoded).Length -ne 3200) { throw 'Independent audio decode failed' }
    if ((Get-Content -LiteralPath "$out/table.tsv" -Raw).Replace(' ','').Replace("`r",'').Trim() -ne "120`t350`t814`n720`t560`t948") { throw 'Table mismatch' }
    if (Get-ChildItem -LiteralPath "$run/env/temp" -Filter 'flypin-ocr-*') { throw 'Leaked OCR input' }
    "$Phase $result"
}

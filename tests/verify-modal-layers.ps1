# Requires Python + pywin32. Build all test copies outside the live installation.
$ErrorActionPreference='Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $out=New-Item -ItemType Directory -Path ('artifacts/verification/p01-win-'+[guid]::NewGuid().ToString('N'))
    Write-Host $out.FullName
    $src=Join-Path $out.FullName 'src'
    New-Item -ItemType Directory -Path "$src/env" -Force | Out-Null
    Copy-Item *.cs,build.ps1,prepare-ocr.ps1,app.manifest,assets,scripts,third-party,runtime $src -Recurse
    Copy-Item env/lib,env/ocr "$src/env" -Recurse
    foreach ($variant in 'production','fixture') {
        if ($variant -eq 'fixture') {
            # Non-input desktops may reject CopyFromScreen. Only replace the frame source.
            $capture=Join-Path $src 'ScreenCapture.cs'
            $code=[IO.File]::ReadAllText($capture)
            $line='g.CopyFromScreen(r.Location, Point.Empty, r.Size);'
            if (!$code.Contains($line)) { throw 'Frame source changed' }
            [IO.File]::WriteAllText($capture,$code.Replace($line,'g.Clear(Color.Navy);'))
        }
        $target=Join-Path $out.FullName "$variant.exe"
        & "$src/build.ps1" -ProgramPath $target
        $flags = @(if ($variant -eq 'fixture') { '--expect-selector' })
        & python -Bu tests/verify-modal-hotkey.py $target @flags | Tee-Object (Join-Path $out.FullName "$variant.log")
        if ($LASTEXITCODE) { throw "Modal hotkey check failed ($variant)" }
    }
} finally { Pop-Location }

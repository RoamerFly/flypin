$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /resource:assets/aurora.jpg,FlyPin.Aurora.jpg /win32icon:assets/flypin.ico /win32manifest:app.manifest /out:FlyPin.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Xml.dll /r:Microsoft.VisualBasic.dll *.cs
    if ($LASTEXITCODE) { throw "Compilation failed ($LASTEXITCODE)" }
} finally { Pop-Location }

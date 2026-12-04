param([string]$FfmpegPath,[string]$NodePath)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    & (Join-Path $PSScriptRoot 'prepare-ocr.ps1') -NodePath $NodePath
    foreach ($part in 'bin','lib','data','temp') { New-Item -ItemType Directory -Force -Path (Join-Path 'env' $part) | Out-Null }
    $dll = Join-Path $PSScriptRoot 'env/lib/zxing.dll'
    if (!(Test-Path $dll) -or (Get-FileHash $dll).Hash -ne '52F00A43F9574A411009899A6236F3EFB5B597FBAE0F3163DFEC9CBB0C1F4D38') {
        $pkg = Join-Path $PSScriptRoot ('env/temp/zxing-'+[guid]::NewGuid()+'.zip')
        try {
            Invoke-WebRequest -UseBasicParsing 'https://api.nuget.org/v3-flatcontainer/zxing.net/0.16.11/zxing.net.0.16.11.nupkg' -OutFile $pkg
            if ((Get-FileHash $pkg).Hash -ne '7D39234D668E558B3D374D18116ED57021D7C0DF482801F1E1DB4F1DB9314EC3') { throw 'ZXing package hash mismatch' }
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $archive = [IO.Compression.ZipFile]::OpenRead($pkg)
            try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('lib/net48/zxing.dll'),$dll,$true) } finally { $archive.Dispose() }
        } finally { if (Test-Path $pkg) { Remove-Item -LiteralPath $pkg } }
    }
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /resource:assets/aurora.jpg,FlyPin.Aurora.jpg /win32icon:assets/flypin.ico /win32manifest:app.manifest /out:FlyPin.exe /r:env/lib/zxing.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Xml.dll /r:Microsoft.VisualBasic.dll *.cs
    if ($LASTEXITCODE) { throw "Compilation failed ($LASTEXITCODE)" }
    if ($FfmpegPath) { Copy-Item -LiteralPath $FfmpegPath -Destination 'env/bin/ffmpeg.exe' -Force }
    $licenses = New-Item -ItemType Directory -Force -Path 'env/licenses'
    Copy-Item -Path 'third-party/*.txt' -Destination $licenses.FullName -Force
    foreach ($tool in @(@('FFmpeg',$FfmpegPath), @('Node',$NodePath))) {
        if (!$tool[1]) { continue }
        $dir = Split-Path -Parent (Resolve-Path -LiteralPath $tool[1]).Path
        foreach ($candidate in @((Join-Path $dir 'LICENSE'),(Join-Path (Split-Path $dir -Parent) 'LICENSE'))) {
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                Copy-Item -LiteralPath $candidate -Destination (Join-Path $licenses.FullName ($tool[0]+'-LICENSE.txt')) -Force
                break
            }
        }
    }
} finally { Pop-Location }

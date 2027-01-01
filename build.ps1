param([string]$FfmpegPath,[string]$NodePath,[string]$Version,
      [string]$UpdatePublicKeyPath = (Join-Path $PSScriptRoot 'assets/update-public-key.xml'),
      [string]$ProgramPath = (Join-Path $PSScriptRoot 'FlyPin.exe'))
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'scripts/Receive-BuildDependency.ps1')
Push-Location $PSScriptRoot
try {
    & (Join-Path $PSScriptRoot 'prepare-ocr.ps1') -NodePath $NodePath
    foreach ($part in 'bin','lib','data','temp') { New-Item -ItemType Directory -Force -Path (Join-Path 'env' $part) | Out-Null }
    function Install-Assembly($name,$version,$member,$packageHash,$dllHash,$filename) {
        $dll = Join-Path $PSScriptRoot ('env/lib/'+$filename)
        if ((Test-Path $dll) -and (Get-FileHash $dll).Hash -eq $dllHash) { return }
        $pkg = Join-Path $PSScriptRoot ('env/temp/'+$name+'-'+[guid]::NewGuid()+'.zip')
        try {
            Receive-BuildDependency "https://api.nuget.org/v3-flatcontainer/$name/$version/$name.$version.nupkg" $pkg $packageHash
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            $archive = [IO.Compression.ZipFile]::OpenRead($pkg)
            try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($member),$dll,$true) } finally { $archive.Dispose() }
            if ((Get-FileHash -LiteralPath $dll).Hash -ne $dllHash) { throw "$name DLL hash mismatch" }
        } finally { if (Test-Path $pkg) { Remove-Item -LiteralPath $pkg } }
    }
    Install-Assembly 'zxing.net' '0.16.11' 'lib/net48/zxing.dll' '7D39234D668E558B3D374D18116ED57021D7C0DF482801F1E1DB4F1DB9314EC3' '52F00A43F9574A411009899A6236F3EFB5B597FBAE0F3163DFEC9CBB0C1F4D38' 'zxing.dll'
    Install-Assembly 'naudio.core' '2.2.1' 'lib/netstandard2.0/NAudio.Core.dll' '794645DBFD30E4880663D52D9D9224D55C301FA54228FF623C95D572C7887347' 'FCF493FC47A2F478A65303886B975FBDBF714CBB1F2D79F7FCE97E4BB16B01A8' 'NAudio.Core.dll'
    Install-Assembly 'naudio.wasapi' '2.2.1' 'lib/netstandard2.0/NAudio.Wasapi.dll' 'C8396B8DBAB86A2619EDFD9158BEAF18C21CB86677099B5594950FD8651B9D1A' '618EF0E49D64E7A66DFE64BBF6AE81705B9D9683D8A9F321E5C3024D666BDF82' 'NAudio.Wasapi.dll'
    $audioLicense = 'third-party/prototype/NAudio.txt'
    if ((Get-FileHash -LiteralPath $audioLicense).Hash -ne '303E01786B271EB464B3F43D18A375F2F17D37BC708A37C2FDF45B289FB5BFAA') {
        throw 'Unexpected NAudio 2.2.1 license'
    }
    $audioRefs = foreach ($name in 'NAudio.Core.dll','NAudio.Wasapi.dll') {
        "/resource:env/lib/$name,FlyPin.$name"
        "/r:env/lib/$name"
    }
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $uiaRefs = 'UIAutomationClient.dll','UIAutomationTypes.dll','WindowsBase.dll' | ForEach-Object { "/r:$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\WPF\$_" }
    [xml]$manifest = Get-Content -LiteralPath 'app.manifest' -Raw
    $identity = $manifest.DocumentElement.SelectSingleNode("*[local-name()='assemblyIdentity']")
    if (!$Version) { $Version = ([version]$identity.GetAttribute('version')).ToString(3) }
    if ($Version -cnotmatch '^(0|[1-9][0-9]{0,4})(\.(0|[1-9][0-9]{0,4})){2}$' -or
        @($Version.Split('.') | Where-Object { [int]$_ -ge 65535 }).Count) {
        throw 'Version must be three numeric components between 0 and 65534.'
    }
    $identity.SetAttribute('version', "$Version.0")
    $publicKey = (Resolve-Path -LiteralPath $UpdatePublicKeyPath).Path
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ProgramPath)
    $prefix = Join-Path $PSScriptRoot ('env/temp/build-'+[guid]::NewGuid().ToString('N'))
    try {
        $manifest.Save("$prefix.manifest")
        [IO.File]::WriteAllText("$prefix.cs", "[assembly:System.Reflection.AssemblyVersion(`"$Version.0`")]`n[assembly:System.Reflection.AssemblyFileVersion(`"$Version.0`")]")
        & $compiler $uiaRefs /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/resource:$publicKey,FlyPin.UpdatePublicKey.xml" /resource:assets/recorder.html,FlyPin.Recorder.html /resource:assets/aurora-night.jpg,FlyPin.Night.jpg /resource:assets/aurora.jpg,FlyPin.Aurora.jpg /resource:assets/flypin.ico,FlyPin.Brand.ico /win32icon:assets/flypin.ico "/win32manifest:$prefix.manifest" "/out:$output" /resource:env/lib/zxing.dll,FlyPin.zxing.dll $audioRefs /r:netstandard.dll /r:env/lib/zxing.dll /resource:LICENSE,FlyPin.LICENSE "/resource:$audioLicense,FlyPin.NAudio-LICENSE.txt" /resource:third-party/ZXing-LICENSE.txt,FlyPin.ZXing-LICENSE.txt /r:Microsoft.CSharp.dll /r:System.Security.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Xml.dll /r:Microsoft.VisualBasic.dll /r:Accessibility.dll *.cs "$prefix.cs"
        if ($LASTEXITCODE) { throw "Compilation failed ($LASTEXITCODE)" }
    } finally {
        foreach ($file in "$prefix.cs","$prefix.manifest") { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file } }
    }
    if ($FfmpegPath) { Copy-Item -LiteralPath $FfmpegPath -Destination 'env/bin/ffmpeg.exe' -Force }
    $licenses = New-Item -ItemType Directory -Force -Path 'env/licenses'
    Copy-Item -Path 'third-party/*.txt' -Destination $licenses.FullName -Force
    Copy-Item -LiteralPath $audioLicense -Destination 'env/licenses/NAudio-LICENSE.txt' -Force
    Copy-Item -LiteralPath 'LICENSE' -Destination 'env/licenses/FlyPin-LICENSE.txt' -Force
    Copy-Item -LiteralPath 'TRADEMARKS.md','COMMERCIAL.md','THIRD_PARTY_NOTICES.md' -Destination $licenses.FullName -Force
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

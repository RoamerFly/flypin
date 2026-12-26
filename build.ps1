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
    Install-Assembly 'naudio' '1.10.0' 'lib/net35/NAudio.dll' 'E4A80EED41DAD794695F9C114432DE4667D20BDFA80825AA94D159708CF29217' 'BC4BACC3B8B28D898F1671B79F216CCA439F95EB60CD32D3E3ECAFBECAC42780' 'NAudio.dll'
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
        & $compiler $uiaRefs /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/resource:$publicKey,FlyPin.UpdatePublicKey.xml" /resource:assets/recorder.html,FlyPin.Recorder.html /resource:assets/aurora-night.jpg,FlyPin.Night.jpg /resource:assets/aurora.jpg,FlyPin.Aurora.jpg /resource:assets/flypin.ico,FlyPin.Brand.ico /win32icon:assets/flypin.ico "/win32manifest:$prefix.manifest" "/out:$output" /resource:env/lib/zxing.dll,FlyPin.zxing.dll /resource:env/lib/NAudio.dll,FlyPin.NAudio.dll /r:env/lib/zxing.dll /r:env/lib/NAudio.dll /r:Microsoft.CSharp.dll /r:System.Security.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /r:System.Xml.dll /r:Microsoft.VisualBasic.dll /r:Accessibility.dll *.cs "$prefix.cs"
        if ($LASTEXITCODE) { throw "Compilation failed ($LASTEXITCODE)" }
    } finally {
        foreach ($file in "$prefix.cs","$prefix.manifest") { if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file } }
    }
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

#Requires -Version 7.6
# Only exercise the desktop installer's non-registered mode, including removal.
param(
    [Parameter(Mandatory)][string]$Installer,
    [Parameter(Mandatory)][string]$PortableZip,
    [string]$PreviousInstaller
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Requires Windows x64' }
$exe = (Resolve-Path -LiteralPath $Installer).Path
$zip = (Resolve-Path -LiteralPath $PortableZip).Path
if ((Split-Path $exe -Leaf) -notmatch '^FlyPin-Desktop-\d+\.\d+\.\d+-Windows-x64-installer.exe$' -or
    $exe.Replace('-installer.exe','-portable.zip') -ne $zip) { throw 'Select a matching desktop pair' }
$parent = Split-Path $exe -Parent
$root = Join-Path $parent ('隔离 安装 ' + [guid]::NewGuid().ToString('N'))
if ((Test-Path -LiteralPath $root) -or (Split-Path $root -Parent) -ne $parent) { throw 'Not an empty sandbox' }
function Invoke-FlyPinIsolatedSetup([string]$Application, [string]$Options) {
    $process = Start-Process -FilePath $Application -ArgumentList $Options -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit(150000)) { throw "Installer timed out at $root" }
    if ($process.ExitCode) { throw "Setup failed with $($process.ExitCode) at $root" }
}
function Get-FlyPinDesktopVersion([string]$File) {
    $name = Split-Path -Leaf $File
    if ($name -notmatch '^FlyPin-Desktop-(\d+\.\d+\.\d+)-Windows-x64-installer\.exe$') {
        throw 'Expected a desktop installer'
    }
    [version]$Matches[1]
}
function Assert-FlyPinDesktopVersion([version]$Expected) {
    $actual = [System.Reflection.AssemblyName]::GetAssemblyName("$root/FlyPin.Save.dll").Version.ToString(3)
    if ($actual -ne $Expected.ToString(3)) { throw "Installed version $actual differs from $Expected" }
}
if ($PreviousInstaller) {
    $previous = (Resolve-Path -LiteralPath $PreviousInstaller).Path
    $oldVersion = Get-FlyPinDesktopVersion $previous
    $newVersion = Get-FlyPinDesktopVersion $exe
    if ($oldVersion -ge $newVersion) { throw 'Expected an older version for the isolated upgrade' }
    Invoke-FlyPinIsolatedSetup $previous "/S /NOREG /D=$root"
    Assert-FlyPinDesktopVersion $oldVersion
    if ([IO.File]::ReadAllText("$root/.flypin-desktop-install") -cne 'isolated') { throw 'Wrong upgrade source' }
    $folder = Join-Path $root 'env/data/历史记录'
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    $history = Join-Path $folder '截图 样本.png'
    Copy-Item -LiteralPath "$PSScriptRoot/fixtures/ocr/large-line.png" -Destination $history
    $retained = (Get-FileHash -LiteralPath $history).Hash
    $preferred = "$root/env/data/update-startup.txt"
    [IO.File]::WriteAllText($preferred, '0')
}
Invoke-FlyPinIsolatedSetup $exe "/S /NOREG /D=$root"
if ($PreviousInstaller) {
    Assert-FlyPinDesktopVersion $newVersion
    if ((Get-FileHash -LiteralPath $history).Hash -ne $retained -or
        [IO.File]::ReadAllText($preferred) -cne '0') { throw 'Isolated upgrade modified the profile' }
    Write-Output "PASS isolated $oldVersion to $newVersion, history image and startup setting preserved"
}
if ([IO.File]::ReadAllText("$root/.flypin-desktop-install") -cne 'isolated') { throw 'Wrong mode' }
$sample = "$root/env/data/fixture.txt"
[IO.File]::WriteAllText($sample, '保留测试资料')
# Load the repair code in memory to avoid locking the installed DLL during removal.
$core = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes("$root/FlyPin.Core.dll"))
$token = [Threading.CancellationToken]::None
$wasapi = 'env/recorder/NAudio.Wasapi.dll'
$audio = [string[]]('env/recorder/NAudio.Core.dll', $wasapi)
$damaged = [IO.File]::ReadAllBytes("$root/$wasapi")
$damaged[0] = $damaged[0] -bxor 1
[IO.File]::WriteAllBytes("$root/$wasapi",$damaged)
if ($PreviousInstaller -and [FlyPin.Core.RuntimeRepair]::FindDamagedComponents($root,$audio,$token) -cne $wasapi) {
    throw 'Audio preflight failed to detect same-length corruption'
}
[IO.File]::Delete("$root/env/ocr/models/eng.traineddata")
$issues = [FlyPin.Core.RuntimeRepair]::Scan($root,$token)
if ($issues.Length -ne 2 -or $issues -cnotcontains 'env/recorder/NAudio.Wasapi.dll' -or
    $issues -cnotcontains 'env/ocr/models/eng.traineddata') { throw "Unexpected scan result $issues" }
$count = [FlyPin.Core.RuntimeRepair]::Repair($root,$zip,$token)
if ($count -ne 2) { throw "Unexpected repair count $count" }
if ($PreviousInstaller) {
    if ([FlyPin.Core.RuntimeRepair]::FindDamagedComponents($root,$audio,$token)) { throw 'Audio repair incomplete' }
    $worker = [Diagnostics.ProcessStartInfo]::new("$root/env/recorder/FlyPin.Recording.exe")
    $worker.Arguments = '--audio-devices'
    $worker.UseShellExecute = $false
    $worker.CreateNoWindow = $true
    $worker.RedirectStandardOutput = $true
    $worker.Environment['PATH'] = ''
    $worker.Environment['DOTNET_ROOT'] = "$root/no-sdk"
    $child = [Diagnostics.Process]::Start($worker)
    try {
        $json = $child.StandardOutput.ReadToEndAsync()
        if (!$child.WaitForExit(15000)) { $child.Kill($true); throw 'Audio worker timeout' }
        if ($child.ExitCode -or $json.Result.Trim() -notmatch '^\[') { throw 'Repaired WASAPI worker failed' }
        $null = $json.Result | ConvertFrom-Json
    } finally { $child.Dispose() }
    Write-Output 'PASS repaired bundled WASAPI loaded with empty PATH and no external SDK'
}
Write-Output 'PASS installed offline repair of damaged NAudio and missing OCR model'
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $paths = foreach ($entry in $archive.Entries) {
        $file = [IO.Path]::GetFullPath($entry.FullName,$root)
        if (!$file.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected path' }
        $stream = $entry.Open()
        try { $expected = (Get-FileHash -InputStream $stream).Hash }
        finally { $stream.Dispose() }
        if ($expected -ne (Get-FileHash -LiteralPath $file).Hash) { throw "Mismatch $file" }
        $file
    }
    Write-Output "PASS isolated installation and ZIP match for $($paths.Length) files"
} finally { $archive.Dispose() }
Invoke-FlyPinIsolatedSetup "$root\Uninstall.exe" "/S /NOREG _?=$root"
if ([IO.File]::ReadAllText($sample) -cne '保留测试资料') { throw 'Profile was modified' }
if ($PreviousInstaller -and ((Get-FileHash -LiteralPath $history).Hash -ne $retained -or
    [IO.File]::ReadAllText($preferred) -cne '0')) { throw 'Uninstall removed migrated data' }
foreach ($file in $paths) { if (Test-Path -LiteralPath $file) { throw "Not removed $file" } }
Write-Output 'PASS isolated uninstall preserved user data and removed all payload files'

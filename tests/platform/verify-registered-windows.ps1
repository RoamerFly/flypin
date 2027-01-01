#Requires -Version 7.6
# Current-user, registered NSIS acceptance on an account with no FlyPin Desktop
# registration. Never start the editor, take ownership of an existing registration,
# or use user files as the test profile.
param(
    [string]$Previous = '0.0.13',
    [string]$Current = '0.0.14',
    [ValidatePattern('^[A-Za-z0-9_-]+$')][string]$Evidence = 'win50'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Requires 64-bit Windows' }
$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Use a normal unelevated user session'
}
if ($Previous -notmatch '^\d+\.\d+\.\d+$' -or $Current -notmatch '^\d+\.\d+\.\d+$' -or
    [version]$Previous -ge [version]$Current) { throw 'Expected increasing candidate versions' }
$repo = [IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$dir = "$repo\artifacts\verification\$Evidence"
if (Test-Path -LiteralPath $dir) { throw 'Use a fresh evidence directory' }
$root = Join-Path $dir ('注册 安装 ' + [guid]::NewGuid().ToString('N').Substring(0,10))
$target = "$root\FlyPin.exe"
$uninstaller = "$root\Uninstall.exe"
$marker = "$root\.flypin-desktop-install"
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin Desktop'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'FlyPin Desktop.lnk'
$desktopEntry = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'FlyPin Desktop.lnk'
$packages = @{}
$report = [ordered]@{
    windows = [Environment]::OSVersion.VersionString
    started = (Get-Date -Format o)
    target = $root
    packages = $packages
    checks = [Collections.Generic.List[object]]::new()
    processes = [Collections.Generic.List[object]]::new()
    result = 'running'
}
function Write-DesktopProof([string]$Check) {
    if ($Check) {
        $report.checks.Add([ordered]@{ check = $Check; time = (Get-Date -Format o) })
        Write-Output "PASS $Check"
    }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$dir\registered.json" -Encoding utf8
}
function Assert-DesktopCleanAccount {
    foreach ($path in @($key, $shortcut, $desktopEntry,
        'HKCU:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin Desktop',
        'HKCU:\Software\Classes\SystemFileAssociations\image\shell\FlyPin.OpenImage',
        'HKCU:\Software\Classes\FlyPin.Desktop.Document',
        'HKCU:\Software\Classes\FlyPin.Desktop.Video',
        "$env:LOCALAPPDATA\Programs\FlyPin Desktop",
        (Join-Path ([Environment]::GetFolderPath('CommonDesktopDirectory')) 'FlyPin Desktop.lnk'),
        (Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'FlyPin Desktop.lnk'))) {
        if (Test-Path -LiteralPath $path) { throw "Existing integration: $path" }
    }
}
function Assert-DesktopOwner {
    if (!(Test-Path -LiteralPath $key) -or
        (Get-ItemPropertyValue -LiteralPath $key -Name InstallLocation) -ne $root -or
        [IO.File]::ReadAllText($marker) -cne 'registered' -or
        !(Test-Path -LiteralPath $shortcut) -or
        $shell.CreateShortcut($shortcut).TargetPath -ne $target) {
        throw 'Registration, mode marker or shortcut does not belong to this test'
    }
    foreach ($path in @($root, $target, $uninstaller, $marker, $shortcut, "$root\env")) {
        if ((Get-Item -Force -LiteralPath $path).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected link $path"
        }
    }
}
function Assert-DesktopRegistration([string]$Version) {
    Assert-DesktopOwner
    # Earlier Desktop packages only had a Start menu entry.
    if ([version]$Version -ge [version]'0.0.62' -or (Test-Path -LiteralPath $desktopEntry)) {
        $entry = Get-Item -Force -LiteralPath $desktopEntry -ErrorAction Stop
        if ($entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            $shell.CreateShortcut($entry.FullName).TargetPath -ne $target) {
            throw 'Desktop shortcut is missing or does not belong to this test'
        }
    }
    $reg = Get-ItemProperty -LiteralPath $key
    $command = '"' + $uninstaller + '"'
    $actual = [Reflection.AssemblyName]::GetAssemblyName("$root\FlyPin.Save.dll").Version.ToString(3)
    if ($actual -ne $Version -or $reg.DisplayVersion -ne $Version -or
        $reg.DisplayName -ne 'FlyPin Desktop' -or $reg.Publisher -ne 'RoamerFly' -or
        $reg.DisplayIcon -ne $target -or $reg.UninstallString -ne $command -or
        $reg.QuietUninstallString -ne "$command /S" -or
        (Test-Path -LiteralPath "$root\.flypin-install") -or
        (Test-Path -LiteralPath "$root\.flypin-install.lock")) {
        throw "Incomplete or inconsistent registration for $Version"
    }
}
function Invoke-DesktopSetup([string]$Path, [string]$Options, [int]$Expected = 0) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $Path -ArgumentList $Options -WindowStyle Hidden -PassThru
    try {
        $peak = 0
        while (!$process.WaitForExit(100)) {
            if ($clock.ElapsedMilliseconds -gt 150000) { throw "Installer timeout at $root" }
            try {
                $process.Refresh()
                $peak = [math]::Max([long]$peak, $process.PeakWorkingSet64)
            } catch [InvalidOperationException] { if (!$process.HasExited) { throw } }
        }
        $report.processes.Add([ordered]@{
            file = [IO.Path]::GetFileName($Path)
            arguments = $Options
            exit = $process.ExitCode
            milliseconds = $clock.ElapsedMilliseconds
            peakWorkingSetSampled = $peak
        })
        if ($process.ExitCode -ne $Expected) { throw "Setup returned $($process.ExitCode) instead of $Expected" }
    } finally { $process.Dispose() }
}
function Get-DesktopSnapshot {
    $items = [Collections.Generic.List[string]]::new()
    foreach ($file in Get-ChildItem -LiteralPath $root -Force -File -Recurse | Sort-Object FullName) {
        $items.Add(([IO.Path]::GetRelativePath($root,$file.FullName) + ' ' + (Get-FileHash -LiteralPath $file.FullName).Hash))
    }
    $items.ToArray()
}
function Assert-DesktopSamples {
    foreach ($path in $samples.Keys) {
        if ((Get-FileHash -LiteralPath $path).Hash -ne $samples[$path]) { throw "Changed sample $path" }
    }
}
function Uninstall-DesktopTest([switch]$ClearSamples) {
    Assert-DesktopOwner
    $options = '/S'
    if ($ClearSamples) {
        # Only our fixed synthetic samples may be present in the opt-in cleanup folders.
        $files = @(Get-ChildItem -LiteralPath "$root\env\data","$root\env\temp" -File -Force -Recurse)
        if ($files.Count -ne $samples.Count - 1) { throw 'Unexpected files in the test profile' }
        Assert-DesktopSamples
        $options += ' /DELDATA /DELCACHE'
    }
    Invoke-DesktopSetup $uninstaller $options
    # The NSIS bootstrapper delegates to a temporary executable and exits first.
    $limit = [DateTime]::UtcNow.AddSeconds(45)
    while ((Test-Path -LiteralPath $uninstaller) -or (Test-Path -LiteralPath $key) -or
           ($ClearSamples -and (Test-Path -LiteralPath $root))) {
        if ([DateTime]::UtcNow -gt $limit) { throw 'Removal did not finish' }
        Start-Sleep -Milliseconds 150
    }
    Assert-DesktopCleanAccount
    if (Test-Path -LiteralPath $root) {
        $left = @(Get-ChildItem -LiteralPath $root -Force -File -Recurse |
            Where-Object { !$samples.ContainsKey($_.FullName) })
        if ($left.Count) { throw "Unexpected remaining file: $($left[0].FullName)" }
    }
}
Assert-DesktopCleanAccount
foreach ($v in @($Previous,$Current)) {
    $folder = "$repo\artifacts\candidate-$v\win-x64"
    $candidate = Get-Content -LiteralPath "$folder\candidate.json" -Raw | ConvertFrom-Json
    $name = "FlyPin-Desktop-$v-Windows-x64-installer.exe"
    $asset = @($candidate.artifacts | Where-Object path -CEQ $name)
    if ($asset.Count -ne 1 -or $candidate.version -ne $v -or $candidate.rid -ne 'win-x64' -or
        (Get-FileHash -LiteralPath "$folder\$name").Hash -ne $asset[0].sha256) {
        throw "Unverified installer for $v"
    }
    $packages[$v] = @{ path = "$folder\$name"; hash = $asset[0].sha256; commit = $candidate.commit }
}
$shell = New-Object -ComObject WScript.Shell
$samples = @{}
[IO.Directory]::CreateDirectory($dir) | Out-Null
$external = "$dir\外部 图片.png"
$source = "$repo\tests\fixtures\ocr\large-line.png"
$startedRemoval = $false
try {
    Assert-DesktopCleanAccount
    if (Test-Path -LiteralPath $root) { throw 'Expected a fresh target' }
    Invoke-DesktopSetup $packages[$Previous].path "/S /D=$root"
    Assert-DesktopRegistration $Previous
    Write-DesktopProof "F12-A $Previous registered installation in Unicode path, HKCU, Start menu target and uninstall commands"
    foreach ($path in @($external, "$root\env\data\历史记录\截图 样本.png", "$root\env\data\贴图\样本.png",
                       "$root\env\data\update-startup.txt", "$root\env\temp\未导出\样本.bin")) {
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
        if ($path.EndsWith('.txt')) { [IO.File]::WriteAllText($path,'0') }
        else { [IO.File]::Copy($source,$path) }
        $samples[$path] = (Get-FileHash -LiteralPath $path).Hash
    }
    $report.samples = $samples
    $before = @(Get-DesktopSnapshot)
    $before | Set-Content -LiteralPath "$dir\before.sha256"
    # Deny only replacement of the editor library. The installer can read it,
    # stages the incoming build, then must restore the launcher and original files.
    $held = [IO.File]::Open("$root\FlyPin.Save.dll",'Open','Read','Read')
    try { Invoke-DesktopSetup $packages[$Current].path "/S /D=$root" 1 }
    finally { $held.Dispose() }
    Assert-DesktopRegistration $Previous
    $after = @(Get-DesktopSnapshot)
    $after | Set-Content -LiteralPath "$dir\rollback.sha256"
    if (Compare-Object $before $after) { throw 'Rollback changed original files' }
    Write-DesktopProof "F11-C locked library rejected replacement, $($before.Count) files unchanged, original registration intact"
    Invoke-DesktopSetup $packages[$Current].path "/S /D=$root"
    Assert-DesktopRegistration $Current
    Assert-DesktopSamples
    Write-DesktopProof "F12-A upgrade $Previous to $Current retained all sample bytes, version and shortcut updated"
    $startedRemoval = $true
    Uninstall-DesktopTest
    Assert-DesktopSamples
    Write-DesktopProof 'F12-C default removal kept data and recordings, removed registration, shortcut and application'
    $startedRemoval = $false
    Invoke-DesktopSetup $packages[$Current].path "/S /D=$root"
    Assert-DesktopRegistration $Current
    Assert-DesktopSamples
    Write-DesktopProof "F12-A reinstall $Current over retained profile without data loss"
    $startedRemoval = $true
    Uninstall-DesktopTest -ClearSamples
    if ((Get-FileHash -LiteralPath $external).Hash -ne $samples[$external]) { throw 'External sample damaged' }
    Write-DesktopProof 'F12-C opt-in cleanup removed test profile and recordings, preserved external image'
    $report.result = 'passed'
} catch {
    $report.result = 'failed'
    $report.failure = $_.ToString()
    if (!$startedRemoval -and (Test-Path -LiteralPath $key) -and
        (Get-ItemPropertyValue -LiteralPath $key -Name InstallLocation) -eq $root) {
        try { Uninstall-DesktopTest }
        catch { $report.cleanupFailure = $_.ToString() }
    }
    throw
} finally {
    $report.finished = Get-Date -Format o
    Write-DesktopProof ''
}

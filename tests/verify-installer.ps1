param([Parameter(Mandatory)][string]$Installer, [string]$PortableZip, [switch]$SkipDesktop, [switch]$CheckUpdatePreferences, [switch]$SettingsDesktop, [switch]$CheckBundled)
if ($SkipDesktop -and !$PortableZip) { throw 'Headless test requires the matching portable ZIP for offline OCR and media checks.' }
if ($PortableZip) { $zip = (Resolve-Path -LiteralPath $PortableZip -ErrorAction Stop).Path }
$ErrorActionPreference='Stop'
$setup=(Resolve-Path -LiteralPath $Installer).Path
$key='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FlyPin'
if(Test-Path $key){throw 'Run this test on a system without a registered FlyPin installation.'}
foreach($special in 'DesktopDirectory','Programs'){
    if(Test-Path (Join-Path ([Environment]::GetFolderPath($special)) 'FlyPin.lnk')){throw 'Existing shortcut. Use an isolated test machine.'}
}
$base=Join-Path $PSScriptRoot "../artifacts/verification/installer-$([guid]::NewGuid().ToString('N'))"
$root=[IO.Path]::GetFullPath((Join-Path $base '安装 测试'))
function Invoke-SetupProcess($file,$arguments) {
    $p=Start-Process -FilePath $file -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if($p.ExitCode){throw "Setup failed: $($p.ExitCode)"}
}
function Assert-Registration {
    $registration = Get-ItemProperty -LiteralPath $key
    $launcher = Join-Path $root 'FlyPin.exe'
    $expectedVersion = ([version](Get-Item -LiteralPath $launcher).VersionInfo.FileVersion).ToString(3)
    $uninstall = '"' + (Join-Path $root 'Uninstall.exe') + '"'
    if ($registration.InstallLocation -ne $root -or $registration.DisplayVersion -ne $expectedVersion -or
        $registration.DisplayIcon -ne $launcher -or $registration.DisplayName -ne 'FlyPin' -or
        $registration.UninstallString -ne $uninstall -or $registration.QuietUninstallString -ne "$uninstall /S") {
        throw "Incorrect registration for $root"
    }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($special in 'DesktopDirectory','Programs') {
        $shortcut = Join-Path ([Environment]::GetFolderPath($special)) 'FlyPin.lnk'
        if (!(Test-Path -LiteralPath $shortcut) -or $shell.CreateShortcut($shortcut).TargetPath -ne $launcher) {
            throw "Wrong shortcut target: $shortcut"
        }
    }
    Write-Output "PASS registration, uninstall commands and both shortcut targets for $expectedVersion"
}
function Remove-TestInstall($options){
    Assert-Registration
    Invoke-SetupProcess "$root/Uninstall.exe" "/S $options _?=$root"
    foreach ($special in 'DesktopDirectory','Programs') {
        $shortcut = Join-Path ([Environment]::GetFolderPath($special)) 'FlyPin.lnk'
        if (Test-Path -LiteralPath $shortcut) { throw "Uninstall left shortcut: $shortcut" }
    }
    if((Test-Path "$root/FlyPin.exe") -or (Test-Path $key) -or (Test-Path "$root/env/bin/ffmpeg.exe")){throw 'Uninstall incomplete'}
}
function Test-RelocatedFolders {
    # Keep the target outside the install tree, on a separate volume when
    # the Windows temp directory and this checkout are on different drives.
    $external = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('FlyPin-external-' + [guid]::NewGuid().ToString('N')))).FullName
    Write-Output "External test target: $external, install: $root"
    $models = Join-Path $root 'env/ocr/models'
    $history = Join-Path $root 'env/data/历史'
    $temp = Join-Path $root 'env/temp'
    $local = Join-Path $root 'env/data/本机/子目录'
    foreach ($name in 'eng.traineddata','chi_sim.traineddata','历史.png','未完成.part.mkv') {
        Set-Content -LiteralPath (Join-Path $external $name) -Value "preserve $name"
    }
    $before = Get-ChildItem -LiteralPath $external -File | Get-FileHash
    $launcher = (Get-FileHash -LiteralPath "$root/FlyPin.exe").Hash
    Rename-Item -LiteralPath $models -NewName 'local-models'
    New-Item -ItemType Junction -Path $models -Target $external | Out-Null
    $blocked = Start-Process -FilePath "$root/Uninstall.exe" -ArgumentList "/S _?=$root" -WindowStyle Hidden -Wait -PassThru
    if (!$blocked.ExitCode -or (Get-FileHash -LiteralPath "$root/FlyPin.exe").Hash -ne $launcher) {
        throw 'Redirected runtime should stop uninstall before any deletion'
    }
    if ((Get-Item -LiteralPath $models).LinkType -ne 'Junction') { throw 'Runtime link was removed' }
    [IO.Directory]::Delete($models, $false)
    Rename-Item -LiteralPath "$root/env/ocr/local-models" -NewName 'models'
    'PASS redirected runtime refused before launcher removal'

    [void][IO.Directory]::CreateDirectory($local)
    Set-Content -LiteralPath "$local/image.png" -Value 'local'
    [IO.Directory]::Delete($temp, $false)
    foreach ($link in $history,$temp) {
        New-Item -ItemType Junction -Path $link -Target $external | Out-Null
    }
    $symlink = Join-Path $root 'env/data/异盘符号链接'
    try {
        New-Item -ItemType SymbolicLink -Path $symlink -Target $external -ErrorAction Stop | Out-Null
    } catch {
        if ($_.Exception.Message -notmatch 'privilege|特权|administrator|管理员|权限') { throw }
        Write-Output 'SKIP directory symbolic links unavailable for this account'
    }
    $hasSymlink = Test-Path -LiteralPath $symlink
    Remove-TestInstall '/DELDATA /DELCACHE'
    if ($hasSymlink) {
        if ((Get-Item -LiteralPath $symlink).LinkType -ne 'SymbolicLink') { throw 'Removed symbolic link' }
        [IO.Directory]::Delete($symlink, $false)
        Write-Output 'PASS external directory symbolic link retained'
    }
    foreach ($entry in $before) {
        if ((Get-FileHash -LiteralPath $entry.Path).Hash -ne $entry.Hash) { throw "Changed external file: $($entry.Path)" }
    }
    if (Test-Path -LiteralPath $local) { throw 'Ordinary nested user files were not removed' }
    foreach ($link in $history,$temp) {
        if ((Get-Item -LiteralPath $link).LinkType -ne 'Junction') { throw "Removed link: $link" }
        [IO.Directory]::Delete($link, $false)
    }
    'PASS explicit cleanup retained nested and top-level junctions and all external file hashes'
}
function Test-InterruptedReinstall {
    $launcher = Join-Path $root 'FlyPin.exe'
    $encoder = Join-Path $root 'env/bin/ffmpeg.exe'
    $node = Join-Path $root 'env/bin/node.exe'
    $note = Join-Path $root 'env/data/preserved.txt'
    $clip = Join-Path $root 'env/temp/unfinished.part.mkv'
    foreach ($path in $note,$clip) { Set-Content -LiteralPath $path 'fixture' }
    $expected = (Get-FileHash -LiteralPath $encoder).Hash
    # The simulated older encoder must survive a failed upgrade, then be repaired.
    # A just-exited FFmpeg can still have a mapped image on Windows.
    for ($attempt = 0; ; $attempt++) {
        try {
            [IO.File]::WriteAllText($encoder, 'previous version')
            break
        } catch {
            $cause = $_.Exception.GetBaseException()
            if (($cause.HResult -band 65535) -ne 32 -or $attempt -ge 40) { throw }
            Start-Sleep -Milliseconds 250
        }
    }
    $previous = Get-FileHash -LiteralPath $launcher,$encoder,$node,$note,$clip,"$root/Uninstall.exe"
    # Simulate the other setup process holding its guard across registration.
    $guard = [Threading.Mutex]::new($false, 'Local\FlyPin.Windows.Setup')
    try {
        $blocked = Start-Process -FilePath $setup -ArgumentList "/S /D=$root" -WindowStyle Hidden -Wait -PassThru
        if (!$blocked.ExitCode) { throw 'Concurrent install was allowed' }
        $blocked = Start-Process -FilePath "$root/Uninstall.exe" -ArgumentList "/S _?=$root" -WindowStyle Hidden -Wait -PassThru
        if (!$blocked.ExitCode) { throw 'Concurrent uninstall was allowed' }
        foreach ($entry in $previous) {
            if ((Get-FileHash -LiteralPath $entry.Path).Hash -ne $entry.Hash) { throw "Concurrent write: $($entry.Path)" }
        }
    } finally { $guard.Dispose() }
    'PASS: concurrent install and uninstall refused before changing files'
    $held = [IO.File]::Open($node,'Open','Read','Read')
    try {
        $failed = Start-Process -FilePath $setup -ArgumentList "/S /D=$root" -WindowStyle Hidden -Wait -PassThru
        if (!$failed.ExitCode) { throw 'Locked installation unexpectedly succeeded' }
    } finally { $held.Dispose() }
    foreach ($entry in $previous) {
        if ((Get-FileHash -LiteralPath $entry.Path).Hash -ne $entry.Hash) { throw "Rollback mismatch: $($entry.Path)" }
    }
    if (Test-Path -LiteralPath "$root/.flypin-install") { throw 'Rollback incomplete' }
    $lockPath = Join-Path $root '.flypin-install.lock'
    [IO.File]::WriteAllBytes($lockPath,[byte[]]@())
    Invoke-SetupProcess $setup "/S /D=$root"
    if (Test-Path -LiteralPath $lockPath) { throw 'Abandoned lock not released' }
    if ((Get-FileHash -LiteralPath $encoder).Hash -ne $expected) { throw 'Repair did not restore encoder' }
    foreach ($path in $note,$clip) {
        if ((Get-Content -LiteralPath $path) -ne 'fixture') { throw "User data lost: $path" }
    }
    'PASS: failed reinstall restored launcher, encoder and uninstaller, retry repaired encoder and retained settings and recording'
}
Invoke-SetupProcess $setup "/S /D=$root"
Assert-Registration
if ($CheckBundled) {
    . "$PSScriptRoot/Invoke-BundledChecks.ps1"
    Invoke-BundledChecks $root (Join-Path $base 'fresh')
}
$preferences = @()
if ($CheckUpdatePreferences -or $SettingsDesktop) {
    . (Join-Path $PSScriptRoot 'Invoke-UpdatePreferencesFixture.ps1')
    Invoke-UpdatePreferencesFixture $root -Dialog:$SettingsDesktop
    $preferences = foreach ($file in 'settings.xml','update-startup.txt','update-skip.txt') {
        Get-FileHash -LiteralPath "$root/env/data/$file"
    }
}
function Assert-UpdatePreferences {
    foreach ($item in $preferences) {
        if ((Get-FileHash -LiteralPath $item.Path).Hash -ne $item.Hash) {
            throw "Update preferences changed: $($item.Path)"
        }
    }
    if ($preferences) { 'PASS XML, startup and skipped version preserved byte-for-byte' }
}
Test-InterruptedReinstall
Assert-UpdatePreferences
Assert-Registration
if((Get-ItemPropertyValue $key InstallLocation) -ne $root){throw 'Installation path mismatch'}
if ($PortableZip) {
    . (Join-Path $PSScriptRoot 'Invoke-ComponentFixture.ps1')
    Invoke-ComponentFixture $root $zip
    if ($CheckBundled) { Invoke-BundledChecks $root (Join-Path $base 'repaired') }
}
if ($SkipDesktop) { Write-Output 'SKIP interactive screenshot and window checks' }
else { & "$PSScriptRoot/verify-distribution.ps1" -ProgramPath "$root/FlyPin.exe" }
$keep="$root/env/data/test-note.txt"
Set-Content -LiteralPath $keep 'keep me'
Invoke-SetupProcess $setup '/S'
if((Get-ItemPropertyValue $key InstallLocation) -ne $root -or !(Test-Path $keep)){throw 'Reinstall lost data or changed path'}
Assert-UpdatePreferences
Remove-TestInstall ''
Assert-UpdatePreferences
if(!(Test-Path $keep) -or !(Test-Path "$root/env/temp/unfinished.part.mkv")) {
    throw 'Silent uninstall removed user data or unfinished recordings'
}
Invoke-SetupProcess $setup "/S /D=$root"
Assert-UpdatePreferences
Remove-TestInstall '/DELDATA /DELCACHE'
if((Test-Path "$root/env/data") -or (Test-Path "$root/env/temp")){throw 'Optional cleanup failed'}
Invoke-SetupProcess $setup "/S /D=$root"
Test-RelocatedFolders
'PASS: per-user silent install, reinstall path, preservation, explicit cleanup'

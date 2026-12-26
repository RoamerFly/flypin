param([Parameter(Mandatory)][string]$Installer)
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
function Remove-TestInstall($options){
    Invoke-SetupProcess "$root/Uninstall.exe" "/S $options _?=$root"
    if((Test-Path "$root/FlyPin.exe") -or (Test-Path $key) -or (Test-Path "$root/env/bin/ffmpeg.exe")){throw 'Uninstall incomplete'}
}
Invoke-SetupProcess $setup "/S /D=$root"
if((Get-ItemPropertyValue $key InstallLocation) -ne $root){throw 'Installation path mismatch'}
& "$PSScriptRoot/verify-distribution.ps1" -ProgramPath "$root/FlyPin.exe"
$keep="$root/env/data/test-note.txt"
Set-Content -LiteralPath $keep 'keep me'
Invoke-SetupProcess $setup '/S'
if((Get-ItemPropertyValue $key InstallLocation) -ne $root -or !(Test-Path $keep)){throw 'Reinstall lost data or changed path'}
Remove-TestInstall ''
if(!(Test-Path $keep)){throw 'Silent uninstall removed data'}
Invoke-SetupProcess $setup "/S /D=$root"
Remove-TestInstall '/DELDATA /DELCACHE'
if((Test-Path $keep) -or (Test-Path "$root/env/temp")){throw 'Optional cleanup failed'}
'PASS: per-user silent install, desktop and media workflow, reinstall path, preservation, explicit cleanup'

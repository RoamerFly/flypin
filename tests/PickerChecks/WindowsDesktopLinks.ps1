# NSIS shortcut ownership only. Uses a fresh directory, no installer, user
# registration, DesktopDirectory, Start Menu, or real deployment.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Compiler, [Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($OutDir)
$compilerFile = (Resolve-Path -LiteralPath $Compiler).Path
if ((Test-Path -LiteralPath $root) -or $root -match '[$"\r\n]' -or $root.Length -gt 180) {
    throw 'Expected a fresh, short local fixture path'
}
$null = New-Item -ItemType Directory -Path $root
$root = (Resolve-Path -LiteralPath $root).Path
$links = Join-Path $root '入口 测试'
$null = New-Item -ItemType Directory -Path $links
$src = (Resolve-Path -LiteralPath "$PSScriptRoot/../../scripts/DesktopLinks.nsh").Path
Copy-Item -LiteralPath $src -Destination $root
$exe = Join-Path $links 'FlyPin.exe'
$foreign = Join-Path $links 'Other.exe'
$menu = Join-Path $links 'Start.lnk'
$desktop = Join-Path $links 'Desktop.lnk'
$old = Join-Path $links 'FlyPin.lnk'
$custom = Join-Path $links 'Custom.lnk'
foreach ($file in @($exe, $foreign)) { [IO.File]::WriteAllText($file,'inert fixture') }
$shell = New-Object -ComObject WScript.Shell
function New-FixtureLink([string]$File, [string]$Target, [string]$Arguments) {
    $item = $shell.CreateShortcut($File)
    $item.TargetPath = $Target
    $item.WorkingDirectory = $links
    $item.Arguments = $Arguments
    $item.Save()
}
function Write-LinkResult([string]$Message) {
    $Message | Add-Content -LiteralPath "$root/checks.txt" -Encoding utf8
    Write-Output $Message
}
# Compile the shipped macros into a tiny silent fixture. Its only file
# operations use fixed, freshly allocated paths that cannot be redirected by /D.
@'
Unicode true
RequestExecutionLevel user
SilentInstall silent
!include "LogicLib.nsh"
!include "DesktopLinks.nsh"
OutFile "ProbeLinks.exe"
Section
  StrCpy $INSTDIR "${FIXTURE}"
  SetOutPath "$INSTDIR"
  IfFileExists "$INSTDIR\remove.flag" remove
  !insertmacro CreateDesktopLink "$INSTDIR\Start.lnk"
  !insertmacro CreateDesktopLink "$INSTDIR\Desktop.lnk"
  !insertmacro CreateDesktopLink "$INSTDIR\Custom.lnk"
  Goto done
remove:
  !insertmacro RemoveDesktopLink "$INSTDIR\Start.lnk"
  !insertmacro RemoveDesktopLink "$INSTDIR\Desktop.lnk"
  !insertmacro RemoveDesktopLink "$INSTDIR\Custom.lnk"
done:
SectionEnd
'@ | Set-Content -LiteralPath "$root/probe.nsi" -Encoding utf8BOM
& $compilerFile /V2 "/DFIXTURE=$links" "$root/probe.nsi"
if ($LASTEXITCODE) { throw 'Shortcut probe compile failed' }
function Invoke-LinkProbe {
    if ((Resolve-Path -LiteralPath $links).Path -ne (Join-Path $root '入口 测试') -or
        ((Get-Item -LiteralPath $links).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected shortcut fixture' }
    $p = Start-Process -FilePath "$root/ProbeLinks.exe" -WorkingDirectory $root -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(10000) -or $p.ExitCode -ne 0) { throw 'Shortcut probe failed' }
}
New-FixtureLink $old $foreign ''
New-FixtureLink $custom $exe '--custom'
$oldHash=(Get-FileHash -LiteralPath $old).Hash
$customHash=(Get-FileHash -LiteralPath $custom).Hash
Invoke-LinkProbe
foreach ($file in @($menu, $desktop)) {
    if (!(Test-Path -LiteralPath $file)) { throw "Missing link $file" }
    $item = $shell.CreateShortcut($file)
    if ($item.TargetPath -ne $exe -or $item.WorkingDirectory -ne $links -or $item.Arguments -or
        $item.IconLocation.Split(',')[0] -ne $exe) { throw "Unexpected shortcut target, arguments, working folder or icon for $file" }
}
Write-LinkResult 'F12-01 Start and Desktop link targets, icons, arguments and working directories matched inside the temporary folder'
$before = @(Get-ChildItem -LiteralPath $links -Filter '*.lnk' | Get-FileHash | ForEach-Object { $_.Hash })
Invoke-LinkProbe
$after = @(Get-ChildItem -LiteralPath $links -Filter '*.lnk' | Get-FileHash | ForEach-Object { $_.Hash })
if ($after.Count -ne 4 -or (Compare-Object $before $after)) { throw 'Repeated link registration changed the shortcut set' }
Write-LinkResult 'F12-03 second registration left all four files byte-identical without duplicates'
New-FixtureLink $desktop $foreign ''
$otherHash=(Get-FileHash -LiteralPath $desktop).Hash
Invoke-LinkProbe
if ($otherHash -ne (Get-FileHash -LiteralPath $desktop).Hash) { throw 'An unrelated link was overwritten' }
# Actual uninstallation has already removed the executable at this point.
Rename-Item -LiteralPath $exe -NewName 'uninstalled.placeholder'
[IO.File]::WriteAllText((Join-Path $links 'remove.flag'),'')
Invoke-LinkProbe
if ((Test-Path -LiteralPath $menu) -or $otherHash -ne (Get-FileHash -LiteralPath $desktop).Hash -or
    $oldHash -ne (Get-FileHash -LiteralPath $old).Hash -or $customHash -ne (Get-FileHash -LiteralPath $custom).Hash) {
    throw 'Removal must affect only the exact plain shortcut'
}
Write-LinkResult 'F12-01 removed owned plain link even after target removal, preserved prior version, redirected and custom-argument shortcuts'
Write-LinkResult 'PASS'

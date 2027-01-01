#Requires -Version 7.6
param([Parameter(Mandatory)][string] $Editor)
$ErrorActionPreference = 'Stop'
$path = (Resolve-Path -LiteralPath $Editor).Path
$folder = Split-Path -Parent $path
foreach ($file in 'FlyPin.Core.dll', 'Avalonia.Base.dll', 'Avalonia.Controls.dll', 'SkiaSharp.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $folder $file))
}
$assembly = [Reflection.Assembly]::LoadFrom($path)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$export = $assembly.GetType('FlyPin.Desktop.SettingsExport', $true).GetMethod('Create', $flags)
$preview = $assembly.GetType('FlyPin.Desktop.SaveWindow', $true).GetMethod('PrepareSettingsPreview', $flags)
$root = [IO.Directory]::CreateTempSubdirectory('FlyPin-settings-')
try {
    [string]$source = $root.CreateSubdirectory('source').FullName
    [string]$current = $root.CreateSubdirectory('current').FullName
    [IO.File]::WriteAllText("$source/settings.xml", '<Preferences><Theme>System</Theme><ApiKey>private-value</ApiKey><RestoreSession>false</RestoreSession><SaveFolder>private-folder</SaveFolder></Preferences>')
    [IO.File]::WriteAllText("$source/theme.txt", 'Dark')
    [IO.File]::WriteAllText("$source/global-f1", '0')
    [IO.File]::WriteAllText("$source/pause-fullscreen", '1')
    [IO.File]::WriteAllText("$source/history-limit.txt", '29')
    [IO.File]::WriteAllText("$source/region-limit.txt", '7')
    [IO.File]::WriteAllText("$source/shortcuts.json", '["F2","","Alt+1","Ctrl+3","","Ctrl+Shift+F6"]')
    [IO.File]::WriteAllText("$source/quick-save.json", '{"Folder":"资料/示例","Template":"FlyPin_%width%.png","Overwrite":false,"Notify":true}')
    [IO.File]::WriteAllText("$source/capture-setup.json", '{"Placement":2,"X":-99,"Y":7,"Width":260,"Height":115,"LockRatio":true,"Seconds":5}')
    [IO.File]::WriteAllText("$current/theme.txt", 'System')
    [IO.File]::WriteAllText("$current/image-save.xml", 'untouched')
    $transfer = [FlyPin.Core.ProfileTransfer]::new($current)
    $draft = $transfer.Begin()
    try {
        $fresh = [Text.Encoding]::UTF8.GetString($export.Invoke($null, [object[]]@([string]$draft.Staging)))
        $preset = ([xml]$fresh).Preferences
        if ($preset.Hotkeys -ne 'false' -or $preset.CaptureKey -ne 'F1' -or $preset.RestoreKey) { throw 'Wrong first-run settings' }
        [byte[]]$xml = $export.Invoke($null, [object[]]@($source))
        $text = [Text.Encoding]::UTF8.GetString($xml)
        if ($text -match 'private-|RestoreSession|SaveFolder|ApiKey') { throw 'Unrelated data in XML' }
        $mixed = $text.Replace('</Preferences>', '<SaveFolder>unwanted</SaveFolder><ConfirmPinClose>true</ConfirmPinClose></Preferences>')
        $stream = [IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($mixed))
        try { $details = $preview.Invoke($null, [object[]]@($draft,$stream)) }
        finally { $stream.Dispose() }
        if ($draft.Count -ne 8 -or $details -notmatch 'Ctrl\+3' -or $details -notmatch '资料/示例' -or $details -notmatch '-99') {
            throw "Unexpected preview $details"
        }
        $draft.Queue()
    }
    finally { $draft.Dispose() }
    [void]$transfer.Activate()
    $after = [Text.Encoding]::UTF8.GetString($export.Invoke($null, [object[]]@($current)))
    if ($after -cne $text -or [IO.File]::ReadAllText("$current/image-save.xml") -ne 'untouched' -or
        [IO.File]::Exists("$current/pin-session-settings.json")) { throw 'Settings round trip changed data' }
    $transfer.UndoOnRestart()
    [void]$transfer.Activate()
    if ([IO.File]::ReadAllText("$current/theme.txt") -ne 'System' -or [IO.File]::Exists("$current/shortcuts.json")) {
        throw 'Undo did not restore the original settings'
    }
    'PASS default keys, eight settings files, preview, sensitive field exclusion, round trip and undo'
}
finally { $root.Delete($true) }

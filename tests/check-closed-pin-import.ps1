#Requires -Version 7.6
# Use the prebuilt desktop assemblies, without opening a real FlyPin profile.
param(
    [string] $Editor = (Join-Path $PSScriptRoot '../artifacts/verification/m3-pin-session14/editor/FlyPin.Save.dll'),
    [ValidatePattern('^FlyPin-closed-import-[a-zA-Z0-9.]+$')][string] $ActivateFixture
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Environment]::Version.Major -lt 10) { throw 'Use .NET 10 PowerShell on Windows.' }
$editor = (Resolve-Path -LiteralPath $Editor).Path
$folder = Split-Path -Parent $editor
$core = [Reflection.Assembly]::LoadFrom((Join-Path $folder 'FlyPin.Core.dll'))
$transferType = $core.GetType('FlyPin.Core.ProfileTransfer', $true)
if ($ActivateFixture) {
    # The fresh process runs the same on-startup transaction entry point as Program.cs.
    $root = Join-Path ([IO.Path]::GetTempPath()) $ActivateFixture
    $current = [IO.Path]::Combine($root, 'current')
    if (![IO.File]::Exists((Join-Path $root 'legacy/pins.flypins'))) { throw 'Missing synthetic source.' }
    $transfer = $transferType::new([string]$current)
    if (!$transfer.Pending) { throw 'No pending migration.' }
    $transfer.Activate()
    if ($transfer.Pending -or $transfer.RecoveryRequired) { throw 'Incomplete activation.' }
    return
}

foreach ($name in 'Avalonia.Base.dll', 'Avalonia.Controls.dll', 'SkiaSharp.dll') {
    [void][Reflection.Assembly]::LoadFrom((Join-Path $folder $name))
}
[void][Runtime.InteropServices.NativeLibrary]::Load((Join-Path $folder 'libSkiaSharp.dll'))
$app = [Reflection.Assembly]::LoadFrom($editor)
$flags = [Reflection.BindingFlags]'Static, NonPublic'
$import = $app.GetType('FlyPin.Desktop.PinWindow', $true).GetMethod('ImportLegacyPins', $flags)
$store = $app.GetType('FlyPin.Desktop.ClosedPinStore', $true)
$load = $store.GetMethod('Load', $flags)
$save = $store.GetMethod('Save', $flags)
$temp = [IO.Directory]::CreateTempSubdirectory('FlyPin-closed-import-')
function Invoke-FixtureActivation {
    & (Join-Path $PSHOME 'pwsh.exe') -NonInteractive -NoProfile -File $PSCommandPath -Editor $editor -ActivateFixture $temp.Name
    if ($LASTEXITCODE) { throw 'Startup transaction failed.' }
}
try {
    $local = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'current')).FullName
    $legacy = [IO.Directory]::CreateDirectory((Join-Path $temp.FullName 'legacy')).FullName
    $queue = Join-Path $local 'closed-pins/queue-v1.bin'
    $records = [Activator]::CreateInstance($load.ReturnType)
    $values = [object[]]::new(6)
    $values[1] = $false
    $values[2] = '本机记录'
    $values[4] = [Text.Encoding]::UTF8.GetBytes('{"X":0,"Y":0,"Scale":1}')
    $records.Add([Activator]::CreateInstance($load.ReturnType.GetGenericArguments()[0], $values))
    $save.Invoke($null, [object[]]@($local, $records))
    $before = (Get-FileHash -LiteralPath $queue).Hash

    $source = Join-Path $legacy 'pins.flypins'
    $png = [Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=')
    $text = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('旧版文字'))
    $picture = '<PinRecord><Closed>true</Closed><Visible>false</Visible><Groups><string>旧组</string></Groups></PinRecord>'
    $xml = "<ArrayOfPinRecord><PinRecord><Closed>true</Closed><TextUtf8>$text</TextUtf8></PinRecord>$picture$picture</ArrayOfPinRecord>"
    $zip = [IO.Compression.ZipFile]::Open($source, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in 'pins.xml','0.png','1.png','2.png') {
            $entry = $zip.CreateEntry($name).Open()
            try {
                if ($name -eq 'pins.xml') {
                    $xmlBytes = [Text.Encoding]::UTF8.GetBytes($xml)
                    $entry.Write($xmlBytes, 0, $xmlBytes.Length)
                } else { $entry.Write($png, 0, $png.Length) }
            } finally { $entry.Dispose() }
        }
    } finally { $zip.Dispose() }
    $original = (Get-FileHash -LiteralPath $source).Hash
    $transfer = [Activator]::CreateInstance($transferType, [object[]]@($local))
    $draft = $transfer.Begin()
    try {
        $token = [Threading.CancellationToken]::None
        $summary = $import.Invoke($null, [object[]]@($legacy, $local, $draft, $token))
        $draft.Inspect($token)
        if ($summary.Item1 -ne 0 -or $draft.Count -ne 1 -or $draft.Replacements -ne 1) {
            throw 'Expected only one merged queue and no opened pins.'
        }
        $draft.Queue()
    } finally { $draft.Dispose() }
    if ((Get-FileHash -LiteralPath $queue).Hash -ne $before) { throw 'Live queue changed before activation.' }
    Invoke-FixtureActivation
    $state = Join-Path $local '.profile-import'
    $job = [IO.File]::ReadAllText((Join-Path $state 'last'))
    $backup = Join-Path $state "$job/old/closed-pins/queue-v1.bin"
    if ((Get-FileHash -LiteralPath $backup).Hash -ne $before) { throw 'Original queue was not backed up.' }
    $merged = $load.Invoke($null, [object[]]@($local))
    if ($merged.Count -ne 3 -or $merged[2].Text -ne '本机记录' -or $merged[0].Text -ne '旧版文字' -or
        [Convert]::ToBase64String($merged[1].Pixels) -ne [Convert]::ToBase64String($png)) {
        throw 'Local-first ordering, deduplication or original bytes lost.'
    }
    $layout = [Text.Encoding]::UTF8.GetString($merged[1].Placement) | ConvertFrom-Json
    if ($layout.GroupHidden -ne $false -or $layout.Groups[0] -ne '旧组' -or
        [IO.Directory]::Exists((Join-Path $local 'pin-prototype'))) { throw 'Closed pin reopened or lost group.' }

    # Ctrl+3 consumes the newest local record. Undo must respect this later change.
    $merged.RemoveAt($merged.Count - 1)
    $save.Invoke($null, [object[]]@($local, $merged))
    $changed = (Get-FileHash -LiteralPath $queue).Hash
    $transfer.UndoOnRestart()
    Invoke-FixtureActivation
    if ((Get-FileHash -LiteralPath $queue).Hash -ne $changed -or $transfer.CanUndo -or
        (Get-FileHash -LiteralPath $source).Hash -ne $original) { throw 'Undo changed the edited queue or source.' }
    Write-Output 'PASS closed migration: original bytes, group, deduplication, local-first queue, restart, backup, edited queue retained on undo.'
} finally {
    if ($temp.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
        !$temp.Name.StartsWith('FlyPin-closed-import-')) { throw 'Unexpected fixture directory.' }
    Remove-Item -LiteralPath $temp.FullName -Recurse -Force
}

# Use only with a disposable, freshly installed copy.
function Invoke-UpdatePreferencesFixture([string]$app, [switch]$Dialog) {
    $check = Join-Path (Split-Path $app) "prefs-$([guid]::NewGuid().ToString('N')).exe"
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    & $compiler /nologo /platform:x64 /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$check" (Join-Path $PSScriptRoot 'UpdatePreferencesSmoke.cs')
    if ($LASTEXITCODE) { throw 'Update preferences fixture compilation failed' }
    if ($Dialog) {
        & python -Bu "$PSScriptRoot/verify-settings-desktop.py" $check $app
    } else { & $check $app }
    if ($LASTEXITCODE) { throw 'Update preferences fixture failed' }
}

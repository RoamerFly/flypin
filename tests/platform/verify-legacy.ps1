param(
    [Parameter(Mandatory)][string]$LegacyZip,
    [Parameter(Mandatory)][string]$CandidateZip,
    [Parameter(Mandatory)][string]$Samples,
    [switch]$ExerciseUpdater
)
$ErrorActionPreference = 'Stop'
$oldHash = (Get-FileHash -LiteralPath $LegacyZip).Hash
if ($oldHash -ne 'D2F0D4F1F92D2AD391A839DF76D385A5ABDFD80EB6635F3288A0CEB30B73E432') {
    throw 'Expected the original 1.0.0 portable ZIP'
}
$run = Join-Path (Split-Path (Split-Path $PSScriptRoot)) ('artifacts/verification/legacy-' + [guid]::NewGuid().ToString('N').Substring(0,8))
$old = Join-Path $run '旧版本 1.0.0'
$new = Join-Path $run '新版 副本'
$rollback = Join-Path $run '回退 副本'
Write-Output $run
Write-Output "Candidate SHA256 $((Get-FileHash -LiteralPath $CandidateZip).Hash)"
Expand-Archive -LiteralPath $LegacyZip -DestinationPath $old
Expand-Archive -LiteralPath $CandidateZip -DestinationPath $new
$source = Join-Path $Samples 'legacy/env/data'
Copy-Item -Path "$source/*" -Destination "$old/env/data" -Recurse
$history = '<ImageSaveHistory><LastFolder>env/data/输出 测试</LastFolder><LastFormat>.jpg</LastFormat><Favorites><string>env/data/收藏</string></Favorites></ImageSaveHistory>'
[IO.File]::WriteAllText("$old/env/data/image-save.xml",$history)

function Invoke-LegacyReader([string]$Root, [string]$Action) {
    $app = Join-Path $Root 'FlyPin.exe'
    $test = Join-Path $Root 'LegacyData.exe'
    if (!(Test-Path -LiteralPath $test)) {
        & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /codepage:65001 /platform:x64 "/out:$test" "/r:$app" /r:System.Drawing.dll /r:System.Windows.Forms.dll "$PSScriptRoot\LegacyData.cs"
        if ($LASTEXITCODE) { throw 'Reader compilation failed' }
    }
    & $test $Action
    if ($LASTEXITCODE) { throw "Incompatible data in $Root" }
}
function Get-DataInventory([string]$Root) {
    $data = Join-Path $Root 'env/data'
    Get-ChildItem $data -Recurse -File | Sort-Object FullName | ForEach-Object {
        "$($_.FullName.Substring($data.Length)) $((Get-FileHash -LiteralPath $_.FullName).Hash)"
    }
}
Invoke-LegacyReader $old write
Invoke-LegacyReader $old read
$original = Get-DataInventory $old
$original | Set-Content "$run/original.txt"
Copy-Item -Path "$old/env/data/*" -Destination "$new/env/data" -Recurse
Invoke-LegacyReader $new read
Invoke-LegacyReader $new write
Invoke-LegacyReader $new read
Get-DataInventory $new | Set-Content "$run/upgraded.txt"
if (Compare-Object $original (Get-DataInventory $old)) { throw 'Original data mutated' }
Expand-Archive -LiteralPath $LegacyZip -DestinationPath $rollback
Copy-Item -Path "$old/env/data/*" -Destination "$rollback/env/data" -Recurse
Invoke-LegacyReader $rollback read
if (Compare-Object $original (Get-DataInventory $rollback)) { throw 'Rollback changed data' }
Write-Output 'PASS data copy upgrade, rewritten data reopened, original and restored files byte-identical'
if ($ExerciseUpdater) {
    & (Join-Path $PSScriptRoot '../verify-update.ps1') -LegacyFixture "$old/env/data"
}

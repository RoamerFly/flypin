param([Parameter(Mandatory)][string]$Samples)
$ErrorActionPreference = 'Stop'
$folder = (Resolve-Path -LiteralPath $Samples).Path
$repo = Split-Path (Split-Path $PSScriptRoot)
foreach ($line in Get-Content -LiteralPath "$folder/SHA256SUMS.txt" -Encoding utf8) {
    $digest, $file = $line -split '  ', 2
    if ((Get-FileHash -LiteralPath (Join-Path $folder $file)).Hash -ne $digest) {
        throw "Changed input $file"
    }
}
[void][Reflection.Assembly]::LoadFrom("$repo/FlyPin.exe")
$data = "$folder/legacy/env/data"
$p = [Preferences]::Read("$data/settings.xml")
if ($p.Delay -ne 5 -or $p.PinOpacity -ne 80 -or $p.QuickFolder -ne 'env/data/输出 测试') {
    throw 'Preferences mismatch'
}
$review = [Review]::Load((Get-Item "$data/history/*.flypin").FullName)
try {
    if ($review.Info.Note -ne '截图测试 2048' -or $review.Changes.Count -lt 1 -or
        $review.Before.Width -ne 640 -or $review.After.Height -ne 320) {
        throw 'Unexpected review data'
    }
    Write-Output "PASS settings and history, changed regions $($review.Changes.Count)"
} finally {
    $review.Dispose()
}

param([Parameter(Mandatory)][string]$ProgramPath)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $ProgramPath).Path
$root = Split-Path $exe
$out = Join-Path $root 'env/temp/verification'
New-Item -ItemType Directory -Force -Path $out | Out-Null
foreach ($mode in 'self','media') {
    $report = Join-Path $out "$mode.txt"
    $target = $report
    if ($mode -eq 'media') {
        $target = $out
        $report = Join-Path $out 'result.txt'
    }
    $process = [Diagnostics.Process]::Start($exe, "--$mode-test `"$target`"")
    if (!$process.WaitForExit(120000)) {
        $process.Kill()
        throw "Timeout in $mode"
    }
    $result = Get-Content -LiteralPath $report -Raw -Encoding utf8
    if ($process.ExitCode -or !$result.StartsWith('PASS:')) { throw $result }
    $result
}

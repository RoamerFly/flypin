param([string]$NodePath)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'env'
$ocrDir = Join-Path $root 'ocr'
$models = Join-Path $ocrDir 'models'
foreach ($dir in @($ocrDir,$models,(Join-Path $root 'bin'),(Join-Path $root 'temp'))) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}
. (Join-Path $PSScriptRoot 'scripts/Receive-BuildDependency.ps1')
$node = Join-Path $root 'bin/node.exe'
if ($NodePath -or !(Test-Path $node)) {
    if (!$NodePath) { $NodePath = (Get-Command node.exe -ErrorAction Stop).Source }
    Copy-Item -LiteralPath $NodePath -Destination $node -Force
}
$package = Join-Path $root 'temp/ocr-core.tgz'
function Test-OcrCore {
    $expected = @{
        'tesseract-core-lstm.js' = '6510EFC4E8B45C5465DF30679B9911FFE0071CD2EE982FA064E6F5136EF2DE85'
        'tesseract-core-lstm.wasm' = '66B17DF6E20C5329A17FFA9C202A47EAA3E32500B253D4C7F38E7F2BC01457C3'
        'LICENSE' = 'C6596EB7BE8581C18BE736C846FB9173B69ECCF6EF94C5135893EC56BD92BA08'
    }
    foreach ($name in $expected.Keys) {
        $path = Join-Path $ocrDir $name
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $path).Hash -ne $expected[$name]) { return $false }
    }
    return $true
}
if (!(Test-OcrCore)) {
    Receive-BuildDependency 'https://registry.npmjs.org/tesseract.js-core/-/tesseract.js-core-6.1.1.tgz' $package '52839D8632E336952CE1131145D169518E978CD144C642E41E4F03E2B4D2F77E'
    tar -xzf $package --strip-components=1 -C $ocrDir package/tesseract-core-lstm.js package/tesseract-core-lstm.wasm package/LICENSE
    if ($LASTEXITCODE -or !(Test-OcrCore)) { throw 'Cannot extract OCR engine' }
}
$ref = '87416418657359cb625c412a48b6e1d6d41c29bd'
$base = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/$ref"
$api = "https://api.github.com/repos/tesseract-ocr/tessdata_fast/contents"
Receive-BuildDependency "$base/chi_sim.traineddata" (Join-Path $models 'chi_sim.traineddata') 'A5FCB6F0DB1E1D6D8522F39DB4E848F05984669172E584E8D76B6B3141E1F730' -GitHubContentsUri "$api/chi_sim.traineddata?ref=$ref"
Receive-BuildDependency "$base/eng.traineddata" (Join-Path $models 'eng.traineddata') '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2' -GitHubContentsUri "$api/eng.traineddata?ref=$ref"
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'runtime/ocr.cjs') -Destination $ocrDir -Force

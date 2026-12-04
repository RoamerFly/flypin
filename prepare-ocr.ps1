param([string]$NodePath)
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot 'env'
$ocrDir = Join-Path $root 'ocr'
$models = Join-Path $ocrDir 'models'
foreach ($dir in @($ocrDir,$models,(Join-Path $root 'bin'),(Join-Path $root 'temp'))) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
}
function Fetch-Checked($uri,$destination,$digest) {
    if ((Test-Path -LiteralPath $destination) -and (Get-FileHash -LiteralPath $destination).Hash -eq $digest) { return }
    $temp = "$destination.$([guid]::NewGuid()).part"
    try {
        Invoke-WebRequest -UseBasicParsing $uri -OutFile $temp
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $digest) { throw "Hash mismatch: $uri" }
        Move-Item -LiteralPath $temp -Destination $destination -Force
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}
$node = Join-Path $root 'bin/node.exe'
if ($NodePath -or !(Test-Path $node)) {
    if (!$NodePath) { $NodePath = (Get-Command node.exe -ErrorAction Stop).Source }
    Copy-Item -LiteralPath $NodePath -Destination $node -Force
}
$package = Join-Path $root 'temp/ocr-core.tgz'
if (!(Test-Path (Join-Path $ocrDir 'tesseract-core-lstm.wasm')) -or !(Test-Path (Join-Path $ocrDir 'tesseract-core-lstm.js'))) {
    Fetch-Checked 'https://registry.npmjs.org/tesseract.js-core/-/tesseract.js-core-6.1.1.tgz' $package '52839D8632E336952CE1131145D169518E978CD144C642E41E4F03E2B4D2F77E'
    tar -xzf $package --strip-components=1 -C $ocrDir package/tesseract-core-lstm.js package/tesseract-core-lstm.wasm package/LICENSE
    if ($LASTEXITCODE) { throw 'Cannot extract OCR engine' }
}
$base = 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/87416418657359cb625c412a48b6e1d6d41c29bd'
Fetch-Checked "$base/chi_sim.traineddata" (Join-Path $models 'chi_sim.traineddata') 'A5FCB6F0DB1E1D6D8522F39DB4E848F05984669172E584E8D76B6B3141E1F730'
Fetch-Checked "$base/eng.traineddata" (Join-Path $models 'eng.traineddata') '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'runtime/ocr.cjs') -Destination $ocrDir -Force

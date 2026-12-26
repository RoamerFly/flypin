param(
    [Parameter(Mandatory)][string]$ProgramPath,
    [Parameter(Mandatory)][string]$Frames
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path $ProgramPath).Path)
$type = $assembly.GetType('LongCapture', $true)
function Read-ScrollFrame([int]$offset) {
    $bitmap = [Drawing.Bitmap]::new((Resolve-Path "$folder/$offset.png").Path)
    if ($horizontal) { $bitmap.RotateFlip([Drawing.RotateFlipType]::Rotate90FlipNone) }
    return $bitmap
}
function Test-BrowserStitch([string]$axis, [bool]$reverse) {
    $folder = Join-Path $Frames $axis
    $horizontal = $axis -eq 'horizontal'
    $positions = @(0,93,186,279,372,464)
    if ($reverse) { [array]::Reverse($positions) }
    $previous = $positions[0]
    $first = Read-ScrollFrame $previous
    $reference = [Drawing.Bitmap]::new((Resolve-Path "$folder/reference.png").Path)
    try {
        $capture = [Activator]::CreateInstance($type, [object[]]@($first))
        foreach ($offset in $positions[1..5]) {
            $frame = Read-ScrollFrame $offset
            try {
                $delta = $capture.Append($frame)
                if ($delta -ne [Math]::Abs($offset - $previous)) { throw "Bad delta $delta at $offset" }
                $previous = $offset
            } finally { $frame.Dispose() }
        }
        $actual = $capture.Finish()
        if ($horizontal) { $actual.RotateFlip([Drawing.RotateFlipType]::Rotate270FlipNone) }
        if ($actual.Size -ne $reference.Size) { throw "Wrong output size $($actual.Size)" }
        for ($y = 0; $y -lt $reference.Height; $y++) {
            for ($x = 0; $x -lt $reference.Width; $x++) {
                if ($actual.GetPixel($x,$y).ToArgb() -ne $reference.GetPixel($x,$y).ToArgb()) {
                    throw "Browser pixels differ at $x,$y"
                }
            }
        }
        Write-Output "PASS $axis reverse=$reverse FlyPin LongCapture.Append and Finish match expanded browser viewport $($actual.Size)"
    } finally {
        if ($actual) { $actual.Dispose() }
        if ($capture) { $capture.Dispose() }
        $first.Dispose()
        $reference.Dispose()
    }
}
foreach ($axis in 'vertical','horizontal') {
    Test-BrowserStitch $axis $false
    Test-BrowserStitch $axis $true
}

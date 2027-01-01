# PowerShell on .NET 10. Exercise the desktop writer without touching a user profile.
param([Parameter(Mandatory)][string] $Editor)
$ErrorActionPreference = 'Stop'
if ([Environment]::Version.Major -lt 10) { throw "Requires a .NET 10 host" }
$assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Editor).Path)
$type = $assembly.GetType('FlyPin.Desktop.SaveWindow', $true)
$write = $type.GetMethod('ExportOcrText', [Reflection.BindingFlags]'NonPublic,Static')
$root = [IO.Directory]::CreateTempSubdirectory('FlyPin 校对稿 ')
try {
    $sample = "  校对中`t相机 📷`r`n`r`n末行$([char]1) `n"
    foreach ($format in '.txt', '.md', '.docx') {
        $path = [IO.Path]::Combine($root.FullName, "识别结果" + $format)
        $parameters = [object[]]::new(3)
        $parameters[0] = $path.PSObject.BaseObject
        $parameters[1] = $sample.PSObject.BaseObject
        $parameters[2] = [Threading.CancellationToken]::None
        $changed = $write.Invoke($null, $parameters)
        if ($format -ne '.docx') {
            if ($changed -or [Convert]::ToHexString([IO.File]::ReadAllBytes($path)) -ne [Convert]::ToHexString([Text.Encoding]::UTF8.GetBytes($sample))) {
                throw "$format lost text"
            }
            continue
        }
        if (!$changed) { throw "Expected XML replacement notice" }
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            $xml = [xml]::new()
            $xml.Load($zip.GetEntry('word/document.xml').Open())
            $ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
            $ns.AddNamespace('w','http://schemas.openxmlformats.org/wordprocessingml/2006/main')
            $paragraphs = $xml.SelectNodes('//w:body/w:p',$ns)
            if ($paragraphs.Count -ne 4 -or $paragraphs[0].InnerText -cne "  校对中相机 📷" -or
                $xml.SelectNodes('//w:tab',$ns).Count -ne 1 -or $paragraphs[2].InnerText -cne "末行� ") {
                throw "DOCX lost paragraph, spacing or tab"
            }
        }
        finally { $zip.Dispose() }
    }
    Write-Output "PASS OCR corrected text as UTF-8 TXT and Markdown, DOCX paragraphs, tab, emoji and XML replacement"
}
finally {
    foreach ($file in $root.GetFiles()) { $file.Delete() }
    $root.Delete()
}

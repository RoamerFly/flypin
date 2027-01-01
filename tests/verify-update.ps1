#requires -Version 7.0
param([string]$LegacyFixture, [string]$RuntimeRoot)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$scratch = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ('FlyPin-update-check-' + [guid]::NewGuid().ToString('N')))).FullName
$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$public = Join-Path $scratch 'public.xml'
$private = Join-Path $scratch 'private.dpapi'
$assets = Join-Path $scratch 'assets'
$notes = Join-Path $scratch 'notes.md'
$processes = [Collections.Generic.List[Diagnostics.Process]]::new()

function Fixture($name, $version) {
    $folder = (New-Item -ItemType Directory -Path (Join-Path $scratch $name)).FullName
    $target = Join-Path $folder 'FlyPin.exe'
    $versionFile = Join-Path $folder 'version.cs'
    Set-Content -LiteralPath $versionFile -Value "[assembly:System.Reflection.AssemblyVersion(`"$version.0`")]"
    $sources = @('UpdateClient.cs','UpdateInstaller.cs','ComponentRepair.cs','Portable.cs','tests/UpdateSmoke.cs') | ForEach-Object { Join-Path $root $_ }
    & $compiler /nologo /target:exe /platform:x64 /codepage:65001 /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll "/resource:$public,FlyPin.UpdatePublicKey.xml" "/out:$target" $versionFile @sources
    if ($LASTEXITCODE) { throw 'Could not compile the updater fixture.' }
    $files = 'env/bin/ffmpeg.exe','env/bin/node.exe','env/ocr/ocr.cjs','env/ocr/tesseract-core-lstm.js',
             'env/ocr/tesseract-core-lstm.wasm','env/ocr/models/chi_sim.traineddata','env/ocr/models/eng.traineddata'
    $lines = foreach ($file in $files) {
        $path = Join-Path $folder $file
        [void][IO.Directory]::CreateDirectory((Split-Path $path))
        [IO.File]::WriteAllText($path, "Test runtime $file")
        (Get-FileHash -LiteralPath $path).Hash + ' ' + $file
    }
    $lines | Set-Content -LiteralPath "$folder/env/bin/components.sha256" -Encoding ascii
    $target
}

function Verify-Install($old, $reject, $changeRuntime = $false) {
    $directory = Split-Path $old
    $data = (New-Item -ItemType Directory -Path (Join-Path $directory 'env/data') -Force).FullName
    $bin = (New-Item -ItemType Directory -Path (Join-Path $directory 'env/bin') -Force).FullName
    $token = [guid]::NewGuid().ToString('N')
    $stage = (New-Item -ItemType Directory -Path (Join-Path $directory "env/temp/update-$token") -Force).FullName
    $config = Join-Path $data 'settings.xml'
    $component = Join-Path $bin 'component.txt'
    Set-Content -LiteralPath $config '<Settings>Portable update fixture</Settings>'
    Set-Content -LiteralPath $component 'Portable dependency'
    $legacyFiles = @{}
    if ($LegacyFixture) {
        $source = (Resolve-Path -LiteralPath $LegacyFixture).Path
        foreach ($relative in "settings.xml","capture-regions.txt","image-save.xml","history/2026-01-01_00-00-00-000_00000001.flypin") {
            $inputFile = Join-Path $source $relative
            $targetFile = Join-Path $data $relative
            New-Item -ItemType Directory -Path (Split-Path $targetFile) -Force | Out-Null
            Copy-Item -LiteralPath $inputFile -Destination $targetFile -Force
            $legacyFiles[$targetFile] = (Get-FileHash -LiteralPath $inputFile).Hash
        }
    }
    $configHash = (Get-FileHash $config).Hash
    $componentHash = (Get-FileHash $component).Hash
    if ($reject) { Set-Content -LiteralPath (Join-Path $data 'reject-new') 'Simulate early exit' }
    $helperPath = Join-Path $stage 'updater.exe'
    Copy-Item -LiteralPath $old -Destination $helperPath
    Copy-Item -LiteralPath (Join-Path $assets 'latest.json') -Destination $stage
    $newFile = Join-Path $assets 'FlyPin-0.36.1-Windows-x64-update.exe'
    Copy-Item -LiteralPath $newFile -Destination (Join-Path $stage 'update.exe')
    $oldHash = (Get-FileHash $old).Hash
    $helper = Start-Process -FilePath $helperPath -ArgumentList @('--apply-update',$PID,([datetime](Get-Process -Id $PID).StartTime).ToUniversalTime().Ticks) -PassThru -WindowStyle Hidden
    $processes.Add($helper)
    if (!$helper.WaitForExit(15000) -or $helper.ExitCode -ne 1 -or (Get-FileHash $old).Hash -ne $oldHash -or
        (Get-Content -LiteralPath (Join-Path $data 'update-error.txt') -Raw) -notmatch '进程与安装目录不符') {
        throw 'The helper accepted an unrelated running process.'
    }
    Remove-Item -LiteralPath (Join-Path $data 'update-error.txt')
    Copy-Item -LiteralPath $old -Destination $helperPath -Force
    Copy-Item -LiteralPath (Join-Path $assets 'latest.json') -Destination $stage
    Copy-Item -LiteralPath $newFile -Destination (Join-Path $stage 'update.exe')
    Remove-Item -LiteralPath $helperPath
    $caller = Start-Process -FilePath $old -ArgumentList @('--handoff',$token) -PassThru -WindowStyle Hidden
    $processes.Add($caller)
    $pidFile = Join-Path $data 'helper-pid.txt'
    for ($i = 0; $i -lt 40 -and !(Test-Path -LiteralPath $pidFile) -and !$caller.HasExited; $i++) { Start-Sleep -Milliseconds 100 }
    $helper = Get-Process -Id ([int](Get-Content -LiteralPath $pidFile -Raw))
    $processes.Add($helper)
    $null = $helper.Handle
    if ($helper.WaitForExit(400) -or (Get-FileHash $old).Hash -ne $oldHash) { throw 'The helper did not wait for the old process.' }
    if ($changeRuntime) { Set-Content -LiteralPath "$directory/env/ocr/ocr.cjs" 'changed during handoff' }
    Set-Content -LiteralPath (Join-Path $data 'exit-old') 'Normal exit'
    if (!$caller.WaitForExit(5000) -or $caller.ExitCode -ne 0) { throw 'Old fixture did not exit cleanly.' }
    if (!$helper.WaitForExit(35000)) { throw 'Update helper failed to terminate.' }
    if ($changeRuntime) {
        if ($helper.ExitCode -ne 1 -or (Get-FileHash $old).Hash -ne $oldHash -or
            (Get-Content -LiteralPath "$data/update-error.txt" -Raw) -notmatch '运行组件已变化' -or
            (Test-Path "$data/started.txt")) { throw 'Replaced client after runtime change' }
        'PASS changed OCR during handoff prevented executable replacement'
        return
    }
    if ($reject) {
        if ($helper.ExitCode -ne 1 -or (Get-FileHash $old).Hash -ne $oldHash) { throw 'Failed startup did not restore the original exe.' }
        $receipt = Join-Path $data 'restored.txt'
        $result = '0.36.0'
    } else {
        if ($helper.ExitCode -ne 0 -or (Get-FileHash $old).Hash -ne (Get-FileHash $newFile).Hash) { throw 'Signed replacement did not succeed.' }
        $receipt = Join-Path $data 'started.txt'
        $result = '0.36.1'
    }
    for ($i = 0; $i -lt 30 -and !(Test-Path -LiteralPath $receipt); $i++) { Start-Sleep -Milliseconds 100 }
    if ((Get-Content -LiteralPath $receipt -Raw).Trim() -ne $result -or (Get-FileHash $config).Hash -ne $configHash -or
        (Get-FileHash $component).Hash -ne $componentHash -or (Test-Path -LiteralPath (Join-Path $stage 'previous.exe'))) {
        throw 'Restart, portable files, or cleanup could not be verified.'
    }
    foreach ($file in $legacyFiles.Keys) {
        if ((Get-FileHash -LiteralPath $file).Hash -ne $legacyFiles[$file]) {
            throw "Legacy file changed during handoff: $file"
        }
    }
    if ($legacyFiles.Count) {
        Write-Output "PASS: unchanged legacy files=$($legacyFiles.Count), rejected startup=$reject"
    }
    if (!$reject) {
        for ($i = 0; $i -lt 30 -and (Test-Path -LiteralPath $stage); $i++) { Start-Sleep -Milliseconds 100 }
        if (Test-Path -LiteralPath $stage) { throw 'The new instance did not remove the updater stage.' }
    }
}

try {
    if ($env:FLYPIN_UPDATE_SIGNING_KEY) { throw 'Run the test without production key environment variables' }
    & (Join-Path $root 'scripts/New-UpdateSigningKey.ps1') -PublicKeyPath $public -PrivateKeyPath $private | Out-Null
    $candidate = Fixture 'candidate' '0.36.1'
    $success = Fixture 'success' '0.36.0'
    $rollback = Fixture 'rollback' '0.36.0'
    Set-Content -LiteralPath $notes -Encoding utf8 '更新验收'
    & (Join-Path $root 'scripts/New-UpdateAssets.ps1') -Version '0.36.1' -MinimumVersion '0.36.0' -ProgramPath $candidate -NotesPath $notes -OutputDirectory $assets -PrivateKeyPath $private -PublicKeyPath $public
    # Exercise the actual default floor with an isolated signing key and local handler.
    $legacyClient = Fixture 'legacy-client' '1.0.0'
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'app.manifest') -Raw
    $identity = $manifest.DocumentElement.SelectSingleNode("*[local-name()='assemblyIdentity']")
    $runtimeVersion = ([version]$identity.GetAttribute('version')).ToString(3)
    $runtimeCandidate = Fixture 'bundled-runtime' $runtimeVersion
    if ($RuntimeRoot) {
        # Only copy the seven shipped files into the disposable signing fixture.
        $runtimeRoot = (Resolve-Path -LiteralPath $RuntimeRoot).Path
        $fixtureRoot = Split-Path $runtimeCandidate
        foreach ($relative in 'env/bin/ffmpeg.exe','env/bin/node.exe','env/ocr/ocr.cjs',
            'env/ocr/tesseract-core-lstm.js','env/ocr/tesseract-core-lstm.wasm',
            'env/ocr/models/chi_sim.traineddata','env/ocr/models/eng.traineddata') {
            Copy-Item -LiteralPath (Join-Path $runtimeRoot $relative) -Destination (Join-Path $fixtureRoot $relative) -Force
        }
    }
    $runtimeAssets = Join-Path $scratch 'runtime-assets'
    & (Join-Path $root 'scripts/New-UpdateAssets.ps1') -Version $runtimeVersion -ProgramPath $runtimeCandidate -NotesPath $notes -OutputDirectory $runtimeAssets -PrivateKeyPath $private -PublicKeyPath $public
    if ($RuntimeRoot) {
        & $runtimeCandidate --match-runtime $runtimeAssets $runtimeRoot
        if ($LASTEXITCODE) { throw 'Signed component list disagrees with the actual distribution' }
    }
    & $legacyClient --require-package $runtimeAssets
    if ($LASTEXITCODE) { throw '1.0.0 must receive a full package upgrade.' }
    Write-Output 'PASS: legacy 1.0.0 requires complete package, no EXE request or staging'
    $oldOcr = Fixture 'previous-ocr' '1.0.1'
    & $oldOcr --require-package $runtimeAssets
    if ($LASTEXITCODE) { throw '1.0.1 must receive the complete OCR runtime.' }
    'PASS 1.0.1 requires full package even with an intact component manifest'
    $mismatch = Fixture 'different-runtime' '0.36.0'
    & $mismatch --runtime-mismatch $assets
    if ($LASTEXITCODE) { throw 'Incompatible runtime was accepted' }
    & $success --check $assets
    if ($LASTEXITCODE) { throw 'Update download test failed.' }
    Verify-Install $success $false
    Verify-Install $rollback $true
    Verify-Install (Fixture 'runtime-drift' '0.36.0') $false $true
    Write-Output 'PASS: original process identity, signed executable swap, startup handshake, rollback after early exit, unchanged env files'
} finally {
    foreach ($child in $processes) {
        if (!$child.HasExited) { $child.Kill(); $null = $child.WaitForExit(5000) }
        $child.Dispose()
    }
    Remove-Item -LiteralPath $private -ErrorAction SilentlyContinue
    Write-Output "Test evidence: $scratch"
}

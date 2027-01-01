function Receive-BuildDependency {
    param(
        [Parameter(Mandatory)][uri]$Uri,
        [Parameter(Mandatory)][string]$Destination,
        [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Digest,
        [uri]$GitHubContentsUri
    )
    if ((Test-Path -LiteralPath $Destination -PathType Leaf) -and
        (Get-FileHash -LiteralPath $Destination).Hash -eq $Digest) { return }
    for ($attempt = 1; $attempt -le 4; $attempt++) {
        $part = "$Destination.$([guid]::NewGuid()).part"
        try {
            try {
                $source = $Uri
                $headers = @{}
                if ($GitHubContentsUri -and $attempt -gt 2) {
                    $source = $GitHubContentsUri
                    $headers.Accept = "application/vnd.github.raw+json"
                }
                Invoke-WebRequest -UseBasicParsing -Uri $source -Headers $headers -OutFile $part -TimeoutSec 90 -ErrorAction Stop
            } catch {
                $status = [int]$_.Exception.Response.StatusCode
                if ($attempt -eq 4 -or $status -notin 0,408,429,500,502,503,504) { throw }
                Write-Warning "Download failed ($status), from $($source.Host), retrying after attempt $attempt"
                Start-Sleep -Seconds (2 -shl ($attempt - 1))
                continue
            }
            if ((Get-FileHash -LiteralPath $part).Hash -ne $Digest) { throw "Hash mismatch: $Uri" }
            Move-Item -LiteralPath $part -Destination $Destination -Force
            return
        } finally {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
        }
    }
}

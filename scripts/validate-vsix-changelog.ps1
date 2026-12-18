param(
    [Parameter(Mandatory=$true)]
    [string]$VsixPath,
    [Parameter(Mandatory=$true)]
    [string]$ChangelogPath
)

$ErrorActionPreference = "Stop"
$zip = [System.IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $VsixPath).Path)
try {
    function Read-Entry([string]$Name) {
        $entry = $zip.GetEntry($Name)
        if (-not $entry) { throw "VSIX is missing $Name." }
        $reader = [System.IO.StreamReader]::new($entry.Open())
        try { $reader.ReadToEnd() } finally { $reader.Dispose() }
    }

    $notes = Read-Entry "extension/changelog.md"
    $source = Get-Content -LiteralPath $ChangelogPath -Raw
    function Normalize-Notes([string]$Content) {
        # VSCE expands plain issue references while retaining their visible text.
        [regex]::Replace($Content.Replace("`r`n", "`n").Trim(),
            '\[((?:[\w-]+/[\w.-]+)?#\d+)\]\(https://github\.com/[\w-]+/[\w.-]+/issues/\d+\)', '$1')
    }
    if ((Normalize-Notes $notes) -cne (Normalize-Notes $source)) {
        throw "The packaged changelog does not match CHANGELOG.md. Use absolute HTTPS links in release notes."
    }
    [xml]$manifest = Read-Entry "extension.vsixmanifest"
    $asset = $manifest.SelectNodes("//*[local-name()='Asset']") | Where-Object {
        $_.Type -ceq "Microsoft.VisualStudio.Services.Content.Changelog" -and
        $_.Path -ceq "extension/changelog.md"
    }
    if (@($asset).Count -ne 1) { throw "VSIX must expose exactly one changelog asset." }
} finally {
    $zip.Dispose()
}
Write-Host "[VALIDATE] VSIX exposes the reviewed changelog."

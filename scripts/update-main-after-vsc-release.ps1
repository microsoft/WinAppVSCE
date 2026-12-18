#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Update main after a WinApp VS Code Extension release branch is pushed
.DESCRIPTION
    Run after pushing vsc-rel/v{version}:
    1. Verifies you are on the main branch with a clean working tree and latest changes
    2. Copies the reviewed CHANGELOG.md from origin/vsc-rel/v{version}
    3. Bumps package.json to the next patch version for development
    4. Pushes bump/vsc-v{next} and opens a PR to main

    Prerequisites:
    - Git must be installed and authenticated with push access to origin
    - GitHub CLI (gh) must be installed and authenticated (for PR creation)
.PARAMETER Version
    The released version. Defaults to the version in package.json on main.
.PARAMETER SkipConfirmation
    Skip the interactive confirmation prompt
.PARAMETER DryRun
    Show what would happen without making any changes
.EXAMPLE
    .\scripts\update-main-after-vsc-release.ps1
.EXAMPLE
    .\scripts\update-main-after-vsc-release.ps1 -Version 0.5.0
#>

param(
    [string]$Version = "",
    [switch]$SkipConfirmation = $false,
    [switch]$DryRun = $false
)

$ErrorActionPreference = "Stop"
$ProjectRoot = $PSScriptRoot | Split-Path -Parent
$PackageJsonPath = Join-Path $ProjectRoot "package.json"
$PackageLockPath = Join-Path $ProjectRoot "package-lock.json"
$ChangelogPath = Join-Path $ProjectRoot "CHANGELOG.md"
$ChangelogScript = Join-Path $PSScriptRoot "changelog.mjs"

function Write-Step { param([string]$msg) Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Write-Info { param([string]$msg) Write-Host "    $msg" -ForegroundColor Gray }
function Write-Warn { param([string]$msg) Write-Host "    $msg" -ForegroundColor Yellow }

function Invoke-Checked {
    param([string]$Program, [string[]]$Arguments)
    if ($DryRun) {
        Write-Warn "[DRY RUN] $Program $($Arguments -join ' ')"
        return
    }
    Write-Info "$Program $($Arguments -join ' ')"
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

Push-Location $ProjectRoot
try {
    Write-Step "Checking main..."
    if ((git rev-parse --abbrev-ref HEAD).Trim() -ne "main") { throw "Run this from the 'main' branch." }
    if (git status --porcelain) { throw "Working tree is not clean. Please commit or stash your changes first." }
    Invoke-Checked git @("pull", "--ff-only", "origin", "main")

    if (-not $Version) { $Version = (Get-Content $PackageJsonPath -Raw | ConvertFrom-Json).version }
    $Version = $Version.Trim()
    if ($Version -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "Version '$Version' is not in Major.Minor.Patch format." }
    $nextVersion = "$($Matches[1]).$($Matches[2]).$([int]$Matches[3] + 1)"
    $releaseBranch = "vsc-rel/v$Version"
    $bumpBranch = "bump/vsc-v$nextVersion"

    Write-Step "Reading release notes from origin/$releaseBranch..."
    git fetch origin $releaseBranch --quiet
    if ($LASTEXITCODE -ne 0) { throw "origin/$releaseBranch not found. Push the release branch first." }
    if (git ls-remote --heads origin $bumpBranch) { throw "Branch '$bumpBranch' already exists on origin." }

    Write-Host ""
    Write-Host "  Released version: $Version" -ForegroundColor White
    Write-Host "  Next dev version: $nextVersion" -ForegroundColor White
    Write-Host "  PR branch       : $bumpBranch" -ForegroundColor White
    if (-not ($SkipConfirmation -or $DryRun)) {
        if ((Read-Host "  Copy the $Version changelog, bump to $nextVersion, and open a PR? (y/N)") -notin @("y", "Y", "yes", "Yes")) {
            Write-Warn "Cancelled."
            exit 0
        }
    }

    Invoke-Checked git @("checkout", "-b", $bumpBranch)
    Invoke-Checked git @("checkout", "FETCH_HEAD", "--", $ChangelogPath)
    if (-not $DryRun) {
        & node $ChangelogScript validate --version $Version
        if ($LASTEXITCODE -ne 0) { throw "CHANGELOG.md on $releaseBranch has no valid $Version entry." }

        $packageJson = Get-Content $PackageJsonPath -Raw | ConvertFrom-Json
        $packageJson.version = $nextVersion
        Set-Content -Path $PackageJsonPath -Value ($packageJson | ConvertTo-Json -Depth 100) -NoNewline
        npm install --package-lock-only --ignore-scripts 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Failed to update package-lock.json" }
        Write-Info "Updated package.json and package-lock.json to $nextVersion"
    }
    Invoke-Checked git @("add", $PackageJsonPath, $PackageLockPath, $ChangelogPath)
    Invoke-Checked git @("commit", "-m", "Add $Version release notes and bump VS Code extension version to $nextVersion")
    Invoke-Checked git @("push", "-u", "origin", $bumpBranch)

    Write-Step "Creating pull request..."
    $prTitle = "Add $Version release notes and bump version to $nextVersion"
    $prBody = "Auto-generated after releasing VS Code extension v$Version.`n`n- Adds the v$Version entry to ``CHANGELOG.md``, matching ``$releaseBranch``.`n- Bumps ``package.json`` to ``$nextVersion`` so prerelease builds pick up the new version number."
    if (-not $DryRun -and -not (Get-Command gh -ErrorAction SilentlyContinue)) {
        $prUrl = "https://github.com/microsoft/WinAppVSCE/compare/main...$($bumpBranch)?expand=1&title=$([uri]::EscapeDataString($prTitle))&body=$([uri]::EscapeDataString($prBody))"
        Write-Warn "GitHub CLI (gh) is not installed. Open this link to create the PR:"
        Write-Host "    $prUrl" -ForegroundColor Yellow
    } else {
        Invoke-Checked gh @("pr", "create", "--base", "main", "--head", $bumpBranch, "--title", $prTitle, "--body", $prBody, "--label", "skip-changelog")
    }

    Invoke-Checked git @("checkout", "main")
    Write-Host ""
    Write-Host "  Done. Review and merge the PR for $bumpBranch." -ForegroundColor Green
} catch {
    Write-Host ""
    Write-Host "ERROR: $_" -ForegroundColor Red
    if ($bumpBranch) {
        Write-Warn "To start over: git checkout -f main; git branch -D $bumpBranch"
    }
    exit 1
} finally {
    Pop-Location
}

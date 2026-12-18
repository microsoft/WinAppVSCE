#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Prepare a release branch for the WinApp VS Code Extension
.DESCRIPTION
    This script prepares a VS Code extension release locally:
    1. Verifies you are on the main branch with a clean working tree and latest changes
    2. Reads and optionally overrides the extension version from package.json
    3. Creates the local vsc-rel/v{version} branch
    4. Generates the CHANGELOG.md entry from PRs merged since the last published release and commits it

    Nothing is pushed. Review and edit the generated notes, commit, then push the branch yourself
    to start the release pipeline. Afterwards, run update-main-after-vsc-release.ps1.

    Prerequisites:
    - Git must be installed and authenticated with push access to origin
    - GitHub CLI (gh) must be installed and authenticated (for release notes)
.PARAMETER SkipConfirmation
    Skip the interactive confirmation prompts
.PARAMETER DryRun
    Show what would happen without making any changes (no branches, commits, or tags)
.PARAMETER Version
    Override the VS Code extension version instead of reading from package.json.
    Must be Major.Minor.Patch format.
.EXAMPLE
    .\scripts\start-vsc-release.ps1
.EXAMPLE
    .\scripts\start-vsc-release.ps1 -DryRun
.EXAMPLE
    .\scripts\start-vsc-release.ps1 -Version 0.5.0
#>

param(
    [switch]$SkipConfirmation = $false,
    [switch]$DryRun = $false,
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$ProjectRoot = $PSScriptRoot | Split-Path -Parent
$VscPackageJsonPath = Join-Path $ProjectRoot "package.json"
$VscPackageLockPath = Join-Path $ProjectRoot "package-lock.json"
$ChangelogPath = Join-Path $ProjectRoot "CHANGELOG.md"
$ChangelogScript = Join-Path $PSScriptRoot "changelog.mjs"

# ─── Helpers ────────────────────────────────────────────────────────────────────

function Write-Step  { param([string]$msg) Write-Host "`n==> $msg" -ForegroundColor Cyan }
function Write-Info  { param([string]$msg) Write-Host "    $msg" -ForegroundColor Gray }
function Write-Ok    { param([string]$msg) Write-Host "    $msg" -ForegroundColor Green }
function Write-Warn  { param([string]$msg) Write-Host "    $msg" -ForegroundColor Yellow }

function Confirm-Step {
    param([string]$Prompt)
    if ($script:SkipConfirmation -or $script:DryRun) { return }
    Write-Host ""
    $response = Read-Host "  $Prompt (y/N)"
    if ($response -notin @("y", "Y", "yes", "Yes")) {
        Write-Warn "Release cancelled by user."
        exit 0
    }
}

function Invoke-GitOrDryRun {
    param([string]$Description, [string[]]$Arguments)
    if ($DryRun) {
        Write-Warn "[DRY RUN] git $($Arguments -join ' ')"
    } else {
        Write-Info "git $($Arguments -join ' ')"
        & git @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "git $($Arguments -join ' ') failed with exit code $LASTEXITCODE"
        }
    }
}

# ─── Pre-flight checks ─────────────────────────────────────────────────────────

Push-Location $ProjectRoot
try {
    Write-Host ""
    Write-Host "╔══════════════════════════════════════════════╗" -ForegroundColor Magenta
    Write-Host "║   WinApp VS Code Extension - Release         ║" -ForegroundColor Magenta
    Write-Host "╚══════════════════════════════════════════════╝" -ForegroundColor Magenta

    if ($DryRun) {
        Write-Host ""
        Write-Warn "DRY RUN MODE — no changes will be made"
    }

    # 1. Check we are on main
    Write-Step "Checking current branch..."
    $currentBranch = (git rev-parse --abbrev-ref HEAD).Trim()
    if ($currentBranch -ne "main") {
        Write-Error "You must be on the 'main' branch to start a release. Current branch: '$currentBranch'. Please run: git checkout main"
        exit 1
    }
    Write-Ok "On branch: main"

    # 2. Check for clean working tree
    Write-Step "Checking working tree..."
    $status = git status --porcelain
    if ($status) {
        Write-Error "Working tree is not clean. Please commit or stash your changes first.`n$status"
        exit 1
    }
    Write-Ok "Working tree is clean"

    # 3. Pull latest from origin
    Write-Step "Pulling latest from origin/main..."
    Invoke-GitOrDryRun -Description "Fetch and pull latest" -Arguments @("pull", "--ff-only", "origin", "main")
    Write-Ok "Up to date with origin/main"
    # Release notes start from the last published vsc-v tag.
    git fetch origin --tags --quiet
    if ($LASTEXITCODE -ne 0) { throw "Failed to fetch release tags from origin" }

    # 4. Determine the release version
    if ($Version) {
        Write-Step "Using extension version override: $Version"
        $releaseVersion = $Version.Trim()
    } else {
        Write-Step "Reading version from package.json..."
        if (-not (Test-Path $VscPackageJsonPath)) {
            Write-Error "package.json not found at: $VscPackageJsonPath"
            exit 1
        }

        $packageJson = Get-Content $VscPackageJsonPath -Raw | ConvertFrom-Json
        $releaseVersion = $packageJson.version
        if (-not $releaseVersion) {
            Write-Error "Could not read 'version' property from package.json"
            exit 1
        }
    }
    Write-Ok "Extension version: $releaseVersion"

    # Validate version format
    if ($releaseVersion -notmatch '^\d+\.\d+\.\d+$') {
        Write-Error "Version '$releaseVersion' is not in the expected Major.Minor.Patch format"
        exit 1
    }

    $releaseBranch = "vsc-rel/v$releaseVersion"

    # 5. Check that the release branch doesn't already exist
    Write-Step "Checking for existing release branch..."
    $remoteBranches = git ls-remote --heads origin "vsc-rel/v*" 2>$null
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Failed to list remote release branches from origin"
        exit 1
    }

    $releasedVersions = @()
    foreach ($line in ($remoteBranches -split "`n")) {
        if ($line -match 'refs/heads/vsc-rel/v(.+)$') {
            $releasedVersions += $matches[1].Trim()
        }
    }

    if ($releasedVersions -contains $releaseVersion) {
        Write-Error "Release branch '$releaseBranch' already exists on origin. Has this version already been released?"
        exit 1
    }
    git rev-parse --quiet --verify "refs/heads/$releaseBranch" *> $null
    if ($LASTEXITCODE -eq 0) {
        Write-Error "Local branch '$releaseBranch' already exists. Continue on it, or delete it to start over: git branch -D $releaseBranch"
        exit 1
    }
    Write-Ok "Branch '$releaseBranch' does not exist yet — good to go"

    # 6. Find the previous published release; generated notes cover PRs merged since it
    $previousVersion = & node $ChangelogScript previous-version
    if ($LASTEXITCODE -ne 0) { throw "Could not read the previous release from CHANGELOG.md" }
    $previousTag = "vsc-v$previousVersion"
    git rev-parse --quiet --verify "refs/tags/$previousTag" *> $null
    $tagPreviousRelease = $LASTEXITCODE -ne 0
    if ($tagPreviousRelease) {
        git fetch origin "vsc-rel/v$previousVersion" --quiet
        if ($LASTEXITCODE -ne 0) { throw "Neither $previousTag nor vsc-rel/v$previousVersion exists on origin" }
    }

    Confirm-Step "Is '$releaseVersion' the correct version to release?"

    # 7. Confirm with user
    Write-Host ""
    Write-Host "  VSC Extension Release Plan" -ForegroundColor White
    Write-Host "  ─────────────────────────────────────────────" -ForegroundColor White
    Write-Host "  Release version : $releaseVersion" -ForegroundColor White
    Write-Host "  Release branch  : $releaseBranch (local)" -ForegroundColor White
    Write-Host "  Notes since     : $previousTag" -ForegroundColor White
    Write-Host "" -ForegroundColor White
    Write-Host "  Steps:" -ForegroundColor White
    if ($tagPreviousRelease) {
        Write-Host "  0. Tag and push $previousTag at the vsc-rel/v$previousVersion release branch" -ForegroundColor White
    }
    Write-Host "  1. Create '$releaseBranch'" -ForegroundColor White
    Write-Host "  2. Generate and commit the $releaseVersion CHANGELOG.md entry" -ForegroundColor White
    Write-Host "  Nothing else is pushed; you review the notes and push the branch." -ForegroundColor White
    Write-Host "  ─────────────────────────────────────────────" -ForegroundColor White

    Confirm-Step "Does this release plan look correct? Proceed?"

    if ($tagPreviousRelease) {
        Write-Step "Tagging previous release $previousTag..."
        Invoke-GitOrDryRun -Description "Tag previous release" -Arguments @("tag", $previousTag, "FETCH_HEAD")
        Invoke-GitOrDryRun -Description "Push previous release tag" -Arguments @("push", "origin", "refs/tags/$previousTag")
    }

    # ─── Step 1: Create the release branch ──────────────────────────────────────

    Write-Step "Step 1/2: Creating release branch '$releaseBranch'..."
    Invoke-GitOrDryRun -Description "Create release branch" -Arguments @("checkout", "-b", $releaseBranch)

    # ─── Step 2: Generate the release notes ─────────────────────────────────────
    # Generate before any local commit: GitHub can only resolve commits already on origin.

    Write-Step "Step 2/2: Generating CHANGELOG.md entry for $releaseVersion..."
    if ($DryRun -and $tagPreviousRelease) {
        Write-Warn "[DRY RUN] Skipping notes preview until $previousTag exists on origin"
    } else {
        $changelogArguments = @($ChangelogScript, "generate", "--version", $releaseVersion, "--previous-tag", $previousTag)
        if ($DryRun) { $changelogArguments += "--dry-run" }
        & node @changelogArguments
        if ($LASTEXITCODE -ne 0) { throw "Changelog generation failed" }
    }
    Invoke-GitOrDryRun -Description "Stage release notes" -Arguments @("add", $ChangelogPath)
    Invoke-GitOrDryRun -Description "Commit release notes" -Arguments @("commit", "-m", "Add generated $releaseVersion release notes to CHANGELOG.md")

    # If -Version was provided, update the package.json on the release branch
    if ($Version) {
        Write-Step "Writing extension version '$releaseVersion' into package.json on release branch..."

        if ($DryRun) {
            Write-Warn "[DRY RUN] Would update package.json version to $releaseVersion and commit on $releaseBranch"
        } else {
            $vscPackageJson = Get-Content $VscPackageJsonPath -Raw | ConvertFrom-Json
            $vscCurrentVersion = $vscPackageJson.version
            $vscPackageJson.version = $releaseVersion
            $updatedJson = $vscPackageJson | ConvertTo-Json -Depth 100
            Set-Content -Path $VscPackageJsonPath -Value $updatedJson -NoNewline
            Write-Info "Updated VS Code extension version: $vscCurrentVersion -> $releaseVersion"

            # Update package-lock.json to keep it in sync
            Push-Location $ProjectRoot
            npm install --package-lock-only --ignore-scripts 2>&1 | Out-Null
            Pop-Location
            Write-Info "Updated package-lock.json to match version $releaseVersion"
        }
        Invoke-GitOrDryRun -Description "Stage version update" -Arguments @("add", $VscPackageJsonPath, $VscPackageLockPath)
        Invoke-GitOrDryRun -Description "Commit version update" -Arguments @("commit", "-m", "Set VS Code extension version to $releaseVersion for release")
    }

    # ─── Done ───────────────────────────────────────────────────────────────────

    Write-Host ""
    Write-Host "  Release branch '$releaseBranch' is ready locally (not pushed)." -ForegroundColor Green
    Write-Host "  ─────────────────────────────────────────────" -ForegroundColor Green
    Write-Host "  Next steps:" -ForegroundColor Green
    Write-Host "  1. Edit the $releaseVersion entry in CHANGELOG.md into customer-facing notes" -ForegroundColor Green
    Write-Host "  2. Check it: npm run changelog:validate -- --version $releaseVersion" -ForegroundColor Green
    Write-Host "  3. Commit, then push to start the release pipeline:" -ForegroundColor Green
    Write-Host "       git push -u origin $releaseBranch" -ForegroundColor Green
    Write-Host "  4. Update main: .\scripts\update-main-after-vsc-release.ps1 -Version $releaseVersion" -ForegroundColor Green
    Write-Host "  ─────────────────────────────────────────────" -ForegroundColor Green
    Write-Host ""

} catch {
    Write-Host ""
    Write-Host "ERROR: $_" -ForegroundColor Red
    Write-Host ""
    Write-Warn "The release process did not complete. You may need to manually clean up:"
    Write-Warn "  - Check your current branch: git rev-parse --abbrev-ref HEAD"
    Write-Warn "  - Switch back to main:       git checkout -f main"
    if ($releaseBranch) {
        Write-Warn "  - Delete local release branch: git branch -D $releaseBranch"
    }
    exit 1
} finally {
    Pop-Location
}

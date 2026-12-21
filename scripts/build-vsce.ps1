#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Build the WinApp VS Code extension locally.
.DESCRIPTION
    Downloads CLI binaries (if not already present), installs dependencies,
    compiles TypeScript, runs linting and unit tests, and optionally packages a VSIX.

.PARAMETER SkipDownload
    Skip downloading CLI binaries (use existing bin/ contents).
.PARAMETER SkipTests
    Skip running unit tests.
.PARAMETER Package
    Also package the extension into a .vsix file after building.
.PARAMETER Stable
    When packaging, produce a stable version (no prerelease suffix).
.PARAMETER CliTag
    CLI release tag to download. Defaults to cli-version.json.
.PARAMETER Clean
    When the build ends, even on failure, remove out/, dist/, and the language server's bin/ and obj/
    (about 1 GB after -Package). The VSIX in artifacts/ and the CLI in bin/ are kept.

.EXAMPLE
    .\scripts\build-vsce.ps1
.EXAMPLE
    .\scripts\build-vsce.ps1 -Package
.EXAMPLE
    .\scripts\build-vsce.ps1 -Package -Clean
.EXAMPLE
    .\scripts\build-vsce.ps1 -SkipDownload -SkipTests
#>

param(
    [switch]$SkipDownload = $false,
    [switch]$SkipTests = $false,
    [switch]$Package = $false,
    [switch]$Stable = $false,
    [string]$CliTag,
    [switch]$Clean = $false
)

$ErrorActionPreference = "Stop"
$ProjectRoot = $PSScriptRoot | Split-Path -Parent

Push-Location $ProjectRoot
try {
    Write-Host ""
    Write-Host "╔══════════════════════════════════════════════╗" -ForegroundColor Cyan
    Write-Host "║   WinApp VS Code Extension - Build           ║" -ForegroundColor Cyan
    Write-Host "╚══════════════════════════════════════════════╝" -ForegroundColor Cyan
    Write-Host ""

    # Step 1: Download CLI binaries
    if (-not $SkipDownload) {
        Write-Host "[1/6] Downloading CLI binaries..." -ForegroundColor Blue
        $downloadScript = Join-Path $PSScriptRoot "download-cli.ps1"
        & $downloadScript -Tag $CliTag
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Failed to download CLI binaries"
            exit 1
        }
    } else {
        Write-Host "[1/6] Skipping CLI download (using existing bin/)" -ForegroundColor Gray
        if (-not (Test-Path "bin/win-x64/winapp.exe")) {
            Write-Warning "bin/win-x64/winapp.exe not found. Run without -SkipDownload or run: npm run download-cli"
        }
    }

    # Step 2: Install dependencies
    Write-Host ""
    Write-Host "[2/6] Installing dependencies..." -ForegroundColor Blue
    npm ci
    if ($LASTEXITCODE -ne 0) {
        Write-Error "npm ci failed"
        exit 1
    }

    # Step 3: Sync XSD schemas from Windows SDK
    Write-Host ""
    Write-Host "[3/6] Syncing manifest schemas..." -ForegroundColor Blue
    $syncScript = Join-Path $PSScriptRoot "sync-schemas.ps1"
    & $syncScript
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Schema sync failed. Run 'winapp restore' to download SDK packages."
        exit 1
    }

    # Step 4: Compile TypeScript
    Write-Host ""
    Write-Host "[4/6] Compiling TypeScript..." -ForegroundColor Blue
    npm run compile
    if ($LASTEXITCODE -ne 0) {
        Write-Error "TypeScript compilation failed"
        exit 1
    }

    # Step 5: Lint
    Write-Host ""
    Write-Host "[5/6] Running linter..." -ForegroundColor Blue
    npm run lint
    if ($LASTEXITCODE -ne 0) {
        Write-Warning "Lint found issues (non-blocking)"
    }

    # Step 6: Unit tests
    if (-not $SkipTests) {
        Write-Host ""
        Write-Host "[6/6] Running unit tests..." -ForegroundColor Blue
        npm run test:unit
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Unit tests failed"
            exit 1
        }
    } else {
        Write-Host ""
        Write-Host "[6/6] Skipping tests" -ForegroundColor Gray
    }

    # Optional: Package VSIX
    if ($Package) {
        Write-Host ""
        Write-Host "[PACK] Packaging VS Code extension..." -ForegroundColor Blue
        $packageScript = Join-Path $PSScriptRoot "package-vsc.ps1"
        & $packageScript -Stable:$Stable -CliBinariesPath (Join-Path $ProjectRoot "bin")
        if ($LASTEXITCODE -ne 0) {
            Write-Error "Packaging failed"
            exit 1
        }
    }

    if ($Package -and -not $Clean) {
        Write-Host ""
        Write-Host "[INFO] Language server build output in server/src/*/bin and obj can use about 1 GB. Pass -Clean to remove it after packaging." -ForegroundColor Gray
    }

    Write-Host ""
    Write-Host "[SUCCESS] Build completed successfully!" -ForegroundColor Green
    Write-Host ""

} finally {
    # Runs on failure too, so a build that ran out of disk does not leave its intermediates behind.
    if ($Clean) {
        Write-Host ""
        Write-Host "[CLEAN] Removing build intermediates..." -ForegroundColor Blue
        node (Join-Path $PSScriptRoot "clean-build-output.mjs")
        if ($LASTEXITCODE -ne 0) { Write-Warning "Cleaning build output failed" }
    }
    Pop-Location
}

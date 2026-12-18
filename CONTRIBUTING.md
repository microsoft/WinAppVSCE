# Contributing to WinApp VS Code Extension

Thanks for your interest in contributing to the WinApp VS Code Extension.

## Prerequisites

- Node.js 24
- Visual Studio Code
- PowerShell 7.4 or later for the build scripts (`build-vsce.ps1` and `download-cli.ps1`; downloading a pinned CLI CI build needs it), and the [GitHub CLI](https://cli.github.com/) signed in (`gh auth login`) to download the CLI
- The [.NET 10 SDK](https://dotnet.microsoft.com/download) — required to build, test, and locally publish the WinUI XAML language server (`server/`). The unit tests (`npm run test:unit`) do not need the SDK, but the server tests, the XAML integration/smoke suites, and local packaging do.
- **Visual Studio C++ build tools (MSVC / `link.exe`)** — required to publish the Native AOT server locally. `dotnet publish` invokes the ILC native linker, which fails with `MSB3073` (`link.exe exited with code 123`) when the C++ toolchain is missing or `vswhere.exe` is not resolvable. Install the "Desktop development with C++" workload in Visual Studio or the standalone Build Tools. If the toolchain is installed and the failure text still reports `'vswhere.exe' is not recognized`, add `C:\Program Files (x86)\Microsoft Visual Studio\Installer` to `PATH` and publish from a developer command prompt matching the target architecture (`vcvarsarm64.bat` for `win-arm64`).
- [WinApp CLI](https://github.com/microsoft/WinAppCli) (for syncing manifest schemas)

## Setup

After cloning the repository, restore the Windows SDK packages and sync the
AppxManifest XSD schema files:

```powershell
winapp restore
npm run sync-schemas
```

This downloads `Microsoft.Windows.SDK.BuildTools` and `Microsoft.Windows.SDK.CPP`
to the NuGet package cache and copies the required XSD files into `schemas/`.
The schema files are not checked into the repository — they are derived from
the SDK versions pinned in `winapp.yaml`.

## Build

From the repository root, run:

```powershell
.\scripts\build-vsce.ps1
```

This installs dependencies, compiles the extension, runs linting, and runs unit tests.

## Test

Run the existing test suites from the repository root:

```powershell
npm run test:unit
npm run test:e2e
```

`npm run test:unit` does not require the .NET SDK. In `npm run test:e2e`, the WinUI DevTools specs (tagged `@winui-app`) build and run WinUI fixture apps, which need the .NET 10 SDK: they skip when `dotnet` is not installed, but fail with an older SDK. Add `--grep-invert @winui-app` to `npx playwright test --config=playwright.config.ts` to leave them out.

The WinUI XAML language service has its own suites, which **require the .NET 10 SDK** (see [Prerequisites](#prerequisites)):

```powershell
npm run test:server      # .NET xUnit tests for the language server
npm run test:xaml-smoke  # stdio LSP smoke test
npm run bundle:server
npm run test:xaml-bundled # smoke the published Native AOT server binary end-to-end
npm test                 # VS Code integration tests (drives the real extension + server)
```

Before running server test projects directly, restore `test\fixtures\xaml\fixture\SmokeFixture.csproj`.
`npm run test:server` and the release pipeline perform this prerequisite automatically.

`npm test` runs a `pretest` step that compiles, lints, builds the language server, and restores the test fixture — so it needs the .NET SDK. `test:xaml-bundled` runs the already-published Native AOT server executable end-to-end; the .NET 10 runtime is still required so the server can spawn the out-of-process source-generator host. On a machine without the SDK, run `npm run test:unit` instead; build-dependent suites fail fast with a clear "dotnet not found" error rather than silently skipping.

See [XAML Native AOT support](docs/XAML-AOT.md) for the compiler/helper compatibility
boundary, trim-warning dispositions, and dependency-upgrade checks.

`npm run test:e2e` has two Playwright projects. The `vscode` project drives real VS Code, while
the `webview` project renders the webview in Chromium and needs that browser downloaded once:

```powershell
npx playwright install chromium
```

Without it the `webview` project fails. Use `npm run test:e2e -- --project=vscode` to skip it.
See [`src/test/e2e/README.md`](src/test/e2e/README.md) for details.

## WinApp CLI surface

`cli-surface.json` records the WinApp CLI commands and flags the extension has reviewed. Each
flag of a command the extension calls is `used` or `unused`, and out-of-scope commands are
`skip`. An `issue` number sends new surface for that command to an existing issue.

The **WinApp CLI surface watch** workflow runs weekly against the newest CLI release. For each
command with new flags, new commands, or removed items the extension uses, it opens or updates
a `cli-surface` issue, or comments on the linked issue. A removal is labelled `bug`. Close an
issue to decline its items; it reopens only if the list changes. To check locally:

```powershell
npm run download-cli:latest
npm run cli-surface -- check
npm run download-cli   # restore the pinned CLI before packaging
```

`npm run test:unit` fails if the CLI in `bin/` no longer has a `used` item. To record new
surface as reviewed, mark flags you wire up as `used` and run `npm run cli-surface -- update`
with that CLI in `bin/`. The update refuses to run while a `used` item is missing from the CLI.
Once the extension stops using it, mark it `unused` and run the update again.

## Package

To produce a VSIX package locally:

```powershell
.\scripts\build-vsce.ps1 -Package
```

Local packaging publishes a Native AOT server binary for every supported RID (`win-x64` and
`win-arm64`), because `scripts/validate-vsix-server.ps1` requires both in the VSIX. Set
`WINUI_XAML_SERVER_RIDS=win-arm64` to build just one while iterating. Packaging also emits the shared
framework-dependent generator host under `dist/server/generator-host/`. The
official release pipeline instead downloads the separately built and ESRP-signed server artifact,
which must contain binaries for every shipping architecture.

## Install locally

After packaging, install the VSIX into VS Code:

```powershell
$vsix = Get-ChildItem artifacts\winapp-*.vsix | Sort-Object LastWriteTime -Descending | Select-Object -First 1
code --install-extension $vsix.FullName
```

## Pull requests

- Follow the checklist in [.github/PULL_REQUEST_TEMPLATE.md](.github/PULL_REQUEST_TEMPLATE.md).
- Include tests and documentation updates when your change affects behavior or contributor workflows.
- Prefer focused PRs that are easy to review.
- Don't edit `CHANGELOG.md`; release notes are generated from merged PRs when the extension is
  released. Link the issue a PR fixes (`Fixes #123`) so its `bug` or `enhancement` label is copied,
  which groups the PR. Docs-only and tooling-only PRs are labeled automatically; add
  `skip-changelog` to leave a PR out.

## Code of Conduct

This project follows the Microsoft Open Source Code of Conduct. For more information, see [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

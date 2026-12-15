# WinUI XAML Preview (Visual Studio extension)

A Visual Studio extension that renders a live preview of WinUI 3 `.xaml` pages directly inside the editor tab beside your XAML markup.

## What it does

- **In-tab split and full preview** — Docks beside the XAML editor (Right, Left, Top, Bottom, or Full Preview) with pane swap and collapse controls (`Shift+F7` toggles between code and preview).
- **Live editing** — Updates as you type using the shared WinUI renderer (`../surface/`), hosted as a live reparented WinUI 3 window.
- **Element selection & Properties** — Click elements in the preview or move the editor caret to sync selection and inspect/edit properties in the **WinUI Preview Properties** window.
- **Themes, canvas sizes & sample data** — Switch Light / Dark / Visual Studio theme live, test responsive viewport presets or custom dimensions, and toggle design-time sample data.
- **Project-matched hosts** — Automatically assembles a cached host matching the project's restored Windows App SDK and third-party PRI-bearing control libraries via `ThinHostAssembler` (no extra `dotnet build`), falling back to the bundled host when unrestored or unsupported.

## Layout

| Path | Responsibility |
| --- | --- |
| `WinUIXamlPreview/` | Shipping net472 VS extension (`Editor/`, `UI/`, `Protocol/`, `Package/`, `Logging/`, `Telemetry/`, `SurfaceIdentity/`, `Build-Vsix.ps1`). |
| `SurfaceClient.UnitTests/` | Fast net472 unit tests for project discovery, WASDK version parsing, `ThinHostAssembler`, PE arch, and host resolution. |
| `SurfaceClient.FaultTests/` | Deterministic fault-injection tests driving `SurfaceClient` against a controllable fake surface. |
| `SurfaceClient.UITest/` | WPF UI harness and residual/reparenting checks (`--d2`, `--d2residual`). |
| `SurfaceClient.Smoke/` | Direct renderer smoke runner against `Surface.exe`. |
| `WinUIXamlPreview.IntegrationTests/` | End-to-end in-VS test suite driving a real Visual Studio instance (`Test-VsIntegration.ps1`). |
| `WinUIXamlPreview.TestAgent/` | Test-only VSIX installed alongside the product VSIX in the isolated `WinUIPreviewTest` hive. |

## Prerequisites

- **Visual Studio 2022 (17.14+)** or **Visual Studio 2026** (amd64 or arm64) with the Core Editor and Desktop MSBuild (`Find-DesktopMSBuild.ps1` locates MSBuild via `vswhere.exe`)
- **Windows 10/11 SDK** (`mt.exe` and `makepri.exe`)
- **[.NET 10 SDK](https://dotnet.microsoft.com/download)** (to build the shared `surface/` renderer and `Surface.Tests`)
- **PowerShell 7 (`pwsh`)** and **Node.js** (required by `surface/Test-Foundation.ps1`, invoked by `Test-Migration.ps1`)

## Build & install locally

From the repository root:

```powershell
# Build the shared x64 + ARM64 Surface payload and package the VSIX (never auto-deploys)
.\vs-extension\WinUIXamlPreview\Build-Vsix.ps1 -Configuration Release -NoDeploy
```

The VSIX is written to `vs-extension\WinUIXamlPreview\bin\<Configuration>\WinUIXamlPreview.vsix`.

To install into Visual Studio, close running `devenv.exe` instances and run `VSIXInstaller.exe` against the built VSIX (or double-click the `.vsix` file). For side-by-side testing with an isolated sparse-package identity, pass `-SurfaceIdentity Migration24e47e37` to `Build-Vsix.ps1`.

## Configuration & diagnostics

- **Options:** **Tools > Options > WinUI XAML Preview > General** lets you switch **Host mode** between `Automatic` (default) and `BundledOnly`.
- **Environment overrides:**
  - `WINUI_PREVIEW_HOST_MODE=auto|bundled` — overrides the Host mode option.
  - `WINUI_SURFACE_EXE=<path>` — points `SurfaceClient` at a custom `Surface.exe` build.
- **Design-time detection in custom controls:** The preview process sets `WINUI_XAML_DESIGN_MODE=1` (see [`../surface/README.md`](../surface/README.md#known-limitation-designmodeenabled-is-false)).
- **Logs:** `%LOCALAPPDATA%\WinUIXamlPreview\preview.log` records host selection, protocol lifecycle, fidelity notes, and errors.

## Testing

From the repository root:

```powershell
# Core suite: WPF UI checks, fault injection, extension unit tests, Surface.Tests, experimental identity, protocol compatibility
.\vs-extension\Test-Migration.ps1

# Optional flags on Test-Migration.ps1:
#   -IncludeRenderer   also runs real Surface.exe smoke tests
#   -IncludePackaging  rebuilds both VSIXes and validates payload / build guards
#   -IncludeVs         runs the full in-VS integration suite

# Validate VSIX archive layout and packaging failure gates (expects Debug VSIX built)
.\vs-extension\Test-BuildGuards.ps1

# Run in-VS integration tests in an isolated hidden desktop and dedicated WinUIPreviewTest hive
.\vs-extension\Test-VsIntegration.ps1
.\vs-extension\Test-VsIntegration.ps1 -Group Load,Margin
.\vs-extension\Test-VsIntegration.ps1 -SkipBuild -Visible   # debug on the visible desktop
```

CI runs these checks in [`.github/workflows/previewer-ci.yml`](../.github/workflows/previewer-ci.yml) across `windows-2022`, `windows-latest`, and `windows-11-arm`.

## Related documentation

- [Shared WinUI Surface foundation](../surface/README.md) — renderer build, rendering fidelity matrix, `ThinHostAssembler` cache, and `WINUI_XAML_DESIGN_MODE`.
- [Surface wire protocol v1](../surface/protocol/README.md) — JSON-over-TCP framing, handshake/version negotiation, launch token, and message schemas.
- [Previewer telemetry](TELEMETRY.md) — ETW events, opt-out controls, PII scrubbing, and release unstubbing.

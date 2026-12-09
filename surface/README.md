# Shared WinUI Surface foundation

Source ownership:

| Path | Responsibility |
| --- | --- |
| `Surface/` | Existing net10 renderer; frame-stream and optional native-HWND hosting. Runs both as the bundled host and as the engine inside project-matched assembled hosts. |
| `PreviewHost/` | Resource template, never launched. Builds the baseline merged `Surface.pri` and `Surface.template-baseline.txt` for the bundled host. |
| `Shared/HostPayload.cs` | Small internal linked net10/net472 payload helper (hardlink/copy, run-copy staging, manifest helpers); no public runtime library. |
| `protocol/` | Complete descriptive v1 wire specification, TS shapes and linked-production compatibility fixtures. |
| `Build-Payload.ps1` | Fresh x64 + ARM64 renderer build and bundled payload metadata (`Surface.wasdk.version`, `Surface.engine.stamp`, `Surface.template-baseline.txt`). |
| `TestUserApp/`, `TestFixtureApp/` | Non-shipping fixtures. |
| `LICENSE.winui-vsc.txt` | Original MIT notice for the shared imported sources. |

No LSP, WPF, VSSDK or VS Code API dependency belongs here. The net472 adapter,
editor/undo/UI concerns, sparse identity and desktop-MSBuild VSIX packaging remain
in `vs-extension`. The shipping VS Code build is unchanged.

## Build definition versus installed layout

From the repository root:

```powershell
.\surface\Build-Payload.ps1 -Configuration Debug
# Or build/package the VS adapter as well, NEVER deploy:
.\vs-extension\WinUIXamlPreview\Build-Vsix.ps1 -Configuration Debug -NoDeploy
# Explicit isolated VS demo identity (shipping identity remains the default):
.\vs-extension\WinUIXamlPreview\Build-Vsix.ps1 -Configuration Debug -NoDeploy `
  -SurfaceIdentity Migration24e47e37
```

Both accept `-WinUISurfaceWasdkVersion`; default **2.2.0**. Renderer and template
retain their original TFM and package pins. The adapter reads the packaged
`Surface/Surface.wasdk.version` to choose hosts. The wire `Ready.wasdk` field
reports the same build-time version (stamped into Surface.dll metadata) and is
logged as a cross-check.

Fresh staging/output is under `%TEMP%\wxp\<checkout hash>` (see `Get-PayloadWorkDir.ps1`; short so deep checkouts stay under MAX_PATH).
Shared building holds an exclusive `surface/obj/payload.lock`; a concurrent
shared build fails instead of deleting active build staging. Package generation
is a single-caller operation: do not start another shared payload build while a
package adapter is consuming that staging.

Each bundled `Surface\` / `Surface-arm64\` directory carries:

- `Surface.wasdk.version` — WinAppSDK version baked into the bundled host (default `2.2.0`).
- `Surface.engine.stamp` — SHA-256 of shared `Surface/`, `PreviewHost/`, and `Shared/` sources (invalidates assembled host cache entries when the engine changes).
- `Surface.template-baseline.txt` — PRI-bearing template packages baked into the bundled `Surface.pri`.

`vs-extension/WinUIXamlPreview/obj/IdentityPayload` is the VS-owned
shipping copy; only that copy gets the PE sparse identity, AppxManifest and logos.
No build script discovers prototype/cache output or deploys/registers anything.
The opt-in experimental adapter has separate `bin/Debug/Migration24e47e37` and
`obj/IdentityPayload-Migration24e47e37` outputs. Its archived PE/Appx identity and
compiled registration configuration are validated together; registration refuses
an existing different location and never unregisters it. AppX registration is
current-user, **not** isolated by a VS suffix. See the migration record for the
approved dedicated-hive deployment, actual IDE evidence, retained registration,
and the existing previewer-property source-writeback/undo limitation.

## Rendering fidelity

The VS preview hosts the page live in a real WinUI window that is reparented into
the tool window (native mode); it is not a still capture. Compositor effects
therefore render as they do in the app. User code (App startup, code-behind) never
runs, and there is no app `Window`.

| Content | Preview |
| --- | --- |
| In-app `AcrylicBrush`, `ThemeShadow` / `Translation` | Faithful |
| Control-template animations (`ProgressRing`, indeterminate `ProgressBar`, visual-state transitions) | Faithful, animating |
| Window backdrop (`Window.SystemBackdrop` Mica/DesktopAcrylic) behind a page with no opaque background | Approximated: the preview canvas paints `ApplicationPageBackgroundThemeBrush` (no wallpaper tint) |
| Storyboards begun by code-behind (`Begin()` in `Loaded`, etc.) | Not started; shows the initial frame |
| `{x:Bind}` values, resources added in `App.xaml.cs` | Placeholders (see sample data) |
| `Window` / `WindowEx` root | Its content, hosted as a `UserControl` (no title bar or `SystemBackdrop`) |
| `x:Uid` strings | Read from `Strings\<DefaultLanguage>\Resources.resw` (falls back to en-US, then any language) |

The approximated cases are logged once per render as `FIDELITY:` lines in
`preview.log` (`Surface/FidelityNotes.cs`). The off-screen frame-stream path
(`RenderTargetBitmap`) is not used by the VS preview; it cannot capture
backdrops.

### Known limitation: `DesignModeEnabled` is false

`Windows.ApplicationModel.DesignMode.DesignModeEnabled` (and `DesignMode2Enabled`)
reports the real process state, which is false in the preview host. A custom control
that skips runtime-only work behind that check (DI lookups, settings, hardware,
network) runs that work in the preview; if it throws, the control is shown as a
placeholder with its type name. The preview sets `WINUI_XAML_DESIGN_MODE=1` in its
process, so check both:

```csharp
bool designMode = Windows.ApplicationModel.DesignMode.DesignModeEnabled
    || Environment.GetEnvironmentVariable("WINUI_XAML_DESIGN_MODE") == "1";
```

Built-in WinUI controls are unaffected.

## Project-matched host assembly and cache

For projects targeting modular WinAppSDK 1.8+/2.x (or using third-party PRI-bearing
control libraries beyond `Surface.template-baseline.txt`), `ThinHostAssembler` in the
VS extension assembles a project-matched host directly from the project's restored
NuGet packages in `%USERPROFILE%\.nuget\packages` — no `dotnet build` or source
compilation is needed:

- Copies `Surface.exe` (to embed the merged WinRT SxS activation manifest via `mt.exe`),
  hardlinks the engine DLLs and the project's exact WinAppSDK component native/managed
  files, and merges component + third-party `.pri` files via `makepri.exe`.
- Publishes atomically into `%LOCALAPPDATA%\WinUISurface\host-cache\thin-v1\entries\<key>`
  with a `.thin.json` seal and LRU-prunes entries beyond the newest 8.
- Falls back cleanly to the bundled `2.2.0` host when the project isn't restored yet,
  targets WinAppSDK <= 1.7, or fails to start. Watching `project.assets.json` promotes
  automatically once restore completes.

`--user-pri` still mutates `Surface.pri` in the renderer, intentionally unchanged.
**Each SurfaceClient process**, including warmed spares, copies/links to a distinct
`%TEMP%\wsr-v2\<guid>` before passing `--user-pri`; only this private path is
launched and it is disposed after the owned process exits. Disposal retries for
up to 30 s on a background thread (the image commonly stays locked 1.5–6 s after
exit); anything left is reclaimed by the run-root sweep at VS package load or at
test-runner start, and test runners wait for pending cleanup before exiting.

## Validation and remaining gates

```powershell
.\vs-extension\Test-BuildGuards.ps1
.\vs-extension\Test-Migration.ps1 -IncludeRenderer
.\surface\Test-Foundation.ps1                       # PS7, protocol typecheck + compatibility
```

The last command runs concurrent real provisioning into a fresh ignored cache,
checks built/cached outcomes, CLI build/run-preparation cancellation, shared run copies and the real
matched smoke with actual `--user-pri`, including two simultaneous process copies.
The dependency-free fixtures invoke the production `--prepare-run` command
dispatch with cancellation injected synchronously before copying, after the
first copied file, and before validation. They assert exit/JSON, absent partial
outputs and unchanged hashes of the entire pristine host, plus preservation of
an existing destination and a destination created concurrently. These are
deterministic command-path regressions, not timer-dependent process tests;
the real-process suite separately exercises stdin EOF cancellation.
The **161** focused fixtures also exercise contained/equal destinations, canonical
case/trailing separators and harmless similarly-prefixed siblings. Deterministic
`--build` tests cancel during cache validation, before cached success, during
publication copying/validation, before/after generation commit and after pointer
replacement. Only external dotnet execution is replaced with fixture outputs;
production dispatch, building orchestration, hashing, validation, publication and
JSON/exit mapping execute. Tests assert immutable predecessor hashes, no partial
entry/index, cancellation without fallback/runnable paths, and retention and
validation of any already-committed generation.
It preserves `%TEMP%\wxpf\Foundation-*\results.json` (override the root with
`-CacheRoot`; kept short so deep checkouts stay under MAX_PATH) as test evidence and leaves
no owned child processes. It never uses the default user cache.

The full wire contract/test boundary is in [`protocol/README.md`](protocol/README.md).
Protocol v1 has no request IDs/stale-result guarantees or version enforcement;
SetTheme is a compatibility no-op. No renderer rewrite or SURFACE_GUARDS change.
PreviewHost's fixed Toolkit closure is still a release limitation, not arbitrary
application resource merging. Real IDE hot-swap, consent/trust, clean-machine
install, broader runtime/architecture matrix, signing, dependency-license audit,
publishing and CI ownership remain explicit later gates.

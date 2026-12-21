# End-to-End Tests

Automated Playwright tests that launch VS Code as an Electron app. The suite covers:

- **Manifest editor** — opens an AppxManifest file in the custom WinApp editor and interacts with every tab and control in the webview UI.
- **Sign command** — verifies the `winapp.sign` QuickPick artifact discovery flow.

## Quick start

```powershell
# Install dependencies (first time only)
npm install

# Download the AppxManifest XSD schemas (first time only).
# Without these the editor's validation throws before the form is populated,
# and specs fail with confusing "element not found" errors.
npm run sync-schemas

# Run the full E2E suite. The `pretest:e2e` hook verifies schemas/ first.
npm run test:e2e
```

> **Projects** – the suite is split in two. `vscode` drives real VS Code and needs no downloaded
> browser; `webview` (`webview-state.spec.ts` only) renders the generated webview document in
> Chromium, so run `npx playwright install chromium` once before using it. The release pipeline
> runs `--project=vscode` so it never fetches a browser from a public CDN. Use
> `npm run test:e2e -- --project=vscode` to skip the browser locally.

> **Prerequisites** – VS Code must be installed at the default location. Each run creates its own throwaway VS Code profile (`--user-data-dir` / `--extensions-dir`), so other VS Code windows can stay open.

> **`@playwright/test` version** – pinned to an exact version (`1.63.0`) rather than a range, because the approved package feed does not mirror every upstream release. An exact pin keeps `npm install` reproducible and keeps it from resolving to a version the feed cannot serve; bump it deliberately once the feed carries the newer release.

## Architecture

| File | Purpose |
|------|---------|
| `playwright.config.ts` | Playwright configuration – 60 s timeout, 1 retry, 1 worker, trace-on-failure |
| `helpers.ts` | Shared launch / teardown / interaction utilities (tab switching, field editing, validation checks, XML round-trip reads) |
| `shared-context.ts` | Singleton manager – launches one VS Code instance and reuses it across all specs via `ensureEditor()` and `resetManifest()` |
| `global-teardown.ts` | Calls `closeSharedEditor()` after the entire suite completes |

### Fixture manifests

Tests run against real AppxManifest files stored in `src/test/fixtures/`:

| Fixture | Used by |
|---------|---------|
| `winui-gallery.appxmanifest` | Default – used by the 7 core tab specs and the parse-error spec |
| `mrt-assets.appxmanifest` | `mrt-asset-resolution.spec.ts` |
| `push-notifications-sample.appxmanifest` | `push-notifications-fixture.spec.ts` |
| `background-task-sample.appxmanifest` | `background-task-fixture.spec.ts` |
| `widgets-sample.appxmanifest` | Unit tests for nested Capabilities and package-level Extensions |
| `edge-cases.appxmanifest` | Unit tests for edge-case / adversarial parsing |

`resetManifest(ctx, fixtureName?)` copies the selected fixture into the workspace before each spec file, waits for the editor to reload, and re-acquires the webview frame.

---

## Test inventory (263 tests)

### `webview-state.spec.ts` — 19 tests

Renders the generated webview document directly in Chromium (with a stubbed `acquireVsCodeApi`), so
UI-state behaviour can be verified without launching VS Code. Regression coverage for #192.

| # | Test | Validates |
|---|------|-----------|
| 1 | external updates preserve the active tab, app sub-tab and scroll position | A force-update from the extension keeps the selected tab, per-app sub-tab and scroll offset |
| 2 | a parse error is shown as an overlay without discarding the editor or its state | `parseError` shows the in-place overlay, leaves the editor document intact, and `update` clears it |
| 3 | UI state is restored after the webview document is rebuilt | State persisted via `vscode.setState()` restores the tab, sub-tab and scroll offset in a fresh script context |
| 4 | a saved tab that is hidden on the first update is restored once it becomes available | Restoration stays pending while the saved tab is hidden, instead of being consumed and lost |
| 5 | the parse-error overlay is modal, so the form behind it is inert | The overlay exposes "Open in Text Editor" and inerts the form behind it until recovery, leaving `aria-hidden` to the tab system |
| 6 | the overlay never moves focus, whether or not the webview is focused | The XML usually breaks while the user types in the text editor, so neither showing nor clearing the overlay may pull the caret into the webview |
| 7 | a parse error discards input still sitting in the debounce | In-flight webview input is dropped when the XML stops parsing, so the extension is never asked to rewrite unparseable XML |
| 8 | an external document change discards input still sitting in the debounce | Queued input typed against the pre-edit text is dropped as soon as the document changes, so it can't replay over the newer text-editor edit |
| 9 | a save flushes extension-field input still sitting in the debounce | Extension-field edits share the common debounce queue, so Ctrl+S captures them like any other field |
| 10 | two extension inputs sharing a field path queue independently | Two `<Host>` inputs bound to the same `data-ext-field` get distinct debounce keys, so neither keystroke silently replaces the other |
| 11 | a background re-render keeps an open dropdown open | A force-update landing while a dropdown menu is open reopens it, so the item the user is about to click is still there |
| 12 | a background re-render keeps an open custom select open | App-card selects use `.custom-select-options`, a different class from the dropdown above, and must survive a re-render the same way |
| 13 | a re-render that changes the app count does not reopen a select on another card | Select keys are application indices, so a re-render that adds or removes applications must not reopen a menu against different data |
| 14 | only the select that was open is reopened after a re-render | Sibling selects in one card share a class and have no id, so each needs a distinct key or restoring reopens all of them |
| 15 | the parse-error overlay is announced without taking focus | The overlay never moves focus, so an `aria-live` region is what tells a screen-reader user that editing paused and resumed |
| 16 | a parse error discards extension-field input still sitting in the debounce | The same queue means extension-field edits are also dropped when the XML stops parsing |
| 17 | Tab stays inside the parse-error dialog while it is open | Tab/Shift+Tab cycle between the dialog and its button instead of escaping the modal |
| 18 | a saved tab that never becomes available leaves a valid fallback selected | Endless restore retries don't strand an invalid selection or override a manual tab change |
| 19 | hiding a tab for a non-application package clears its button selection | Hiding a tab clears its `.tab-btn.active`, so only one tab button ever looks selected |

### `external-edit-state.spec.ts` — 6 tests

Full VS Code coverage for #192: edits made to the manifest outside the webview must not reset the
visual editor. Launches its own VS Code instance.

| # | Test | Validates |
|---|------|-----------|
| 1 | keeps the selected tab, app sub-tab and scroll position across an external edit that breaks the XML mid-way | Transiently-invalid XML (as produced by typing an element in the text editor) doesn't reset the editor |
| 2 | exactly one top-level tab button is marked active after an external edit | Tab button/panel selection stays in sync |
| 3 | shows an in-place overlay — not a rebuilt document — while the XML is invalid | Invalid XML shows the overlay, and recovering restores the previous view |
| 4 | a save flushes webview input that is still inside the debounce window | Ctrl+S before the 300 ms debounce elapses reaches the provider's flush handler and the value lands in the saved file |
| 5 | the save-flush echo refreshes validation instead of rebuilding the form | The document change the flush itself produces posts `validationErrors`, not a second `update`, so it never rebuilds the Applications inputs over text typed since the save |
| 6 | saving while the XML is unparseable stores the raw text instead of rewriting the document | The save-flush guard resolves with no edits when the document can't be parsed, so Ctrl+S persists the user's raw text and never hangs |

The remaining sections cover the VS Code suites with per-test tables. Four smaller specs are
not tabulated but are part of the total: `mrt-validation.spec.ts` (6),
`semantic-diagnostics.spec.ts` (4), `new-command-quickpick.spec.ts` (3), and
`new-command-scaffold.spec.ts` (2).

### `sign-quickpick.spec.ts` — 9 tests

Validates that `winapp.sign` discovers signable files and certificates in workspace QuickPicks.

| # | Test | Validates |
|---|------|-----------|
| 1 | shows QuickPick with .msix file and Browse option when artifacts exist | QuickPick appears with artifact rows and Browse… fallback |
| 2 | shows packages before executables and limits discovered files to 10 | Package-first ordering and the discovery cap |
| 3 | keeps Browse reachable when the typed filter matches no discovered file | Browse stays selectable when the filter excludes every discovered row |
| 4 | ranks MSIX packages above newer APPX packages and executables | Tier order beats mtime, and Browse appears after the ranked results |
| 5 | ignores files.exclude without showing dependency artifacts | `files.exclude` cannot hide signable output, while `node_modules` stays filtered |
| 6 | shows certificate QuickPick with .pfx file after selecting a package | Certificate QuickPick appears after package selection with .pfx rows and Browse… fallback |
| 7 | cancelling the artifact QuickPick aborts the sign flow | Cancelling before file selection stops signing |
| 8 | selecting Browse dismisses the QuickPick in a native-dialog smoke test | Browse hands off to the native file picker |
| 9 | cancelling the certificate QuickPick aborts the sign flow | Cancelling before certificate selection stops signing |

### `input-folder-validation.spec.ts` — 1 test

Validates that an invalid configured run input offers to open its owning debug configuration.

The `winapp` launch.json property is called `input`. `inputFolder` is its older
name, kept working so launch.json files written before project mode still run.
Error messages quote whichever of the two the user actually set —
`validateRunInput` takes the name as a parameter and `extension.ts` passes
`config.input ? 'input' : 'inputFolder'` — so this test sets the old name and
asserts the message says `inputFolder`. Quoting `"input"` at someone whose
launch.json does not contain that word would send them hunting for a property
they never wrote.

| # | Test | Validates |
|---|------|-----------|
| 1 | invalid inputFolder offers to open its debug configuration | Validation cancels debugging, shows the resource-neutral action, and opens the correct folder `launch.json` with its unique configuration content |

### `launch-offer.spec.ts` - 1 test

Regression for #320: the add-launch-configuration offer remembers "Not Now" per workspace.

| # | Test | Validates |
|---|------|-----------|
| 1 | "Not Now" keeps the launch configuration offer hidden after a reload | After "Not Now", relaunching on the same profile and workspace shows no offer in toasts or the Notification Center |

### `run-target-picker.spec.ts` — 22 tests

Covers run-target discovery for `winapp.run` / `winapp.runWithOptions`, which depends on VS Code's own `findFiles` indexing and workspace-folder resolution and so cannot be unit tested. Every test dismisses the picker with `cancelAndExpectNoFollowUp`, which presses `Escape` and then asserts the quick input is gone and no notification replaced it — so the CLI is never invoked, and a flow that swallowed the cancellation would fail rather than pass silently.

| # | Test | Validates |
|---|------|-----------|
| 1 | hides class libraries and test projects | Non-runnable projects are filtered out rather than offered as targets the CLI would reject |
| 2 | falls back to build output when the only project is a library | With nothing runnable found, the build-output scan still supplies targets |
| 3 | explains why an unbuilt native-only solution is not offered | A `.sln` containing only `.vcxproj` members, which discovery cannot list yet, and no built output reports that the solution was found and suggests building first or browsing to it, rather than claiming no solution exists |
| 4 | falls back to native build output when a solution has no supported members | A `.sln` containing only `.vcxproj` members does not hide runnable `.exe` output from the bundled CLI's folder mode |
| 5 | prefers the project over its own build output folder | A project and its `bin` output collapse to the project entry |
| 6 | finds output for a project-less app without surfacing node_modules | Electron/Rust-shaped workspaces reach the `.exe` scan, and excluded directories stay excluded |
| 7 | asks which project to run inside a multi-app solution | A multi-app `.sln` is auto-selected, then raises the second prompt that supplies `--project` |
| 8 | skips the project prompt when a solution holds one runnable app | A single-app solution goes straight on, landing on the build-configuration prompt |
| 9 | keeps every project reachable by typing when many are found | Typing a project name past the top of the list still finds it, because every candidate is handed to the QuickPick |
| 10 | lists every discovered project in the workspace | Both `.csproj` files appear alongside a single browse entry, with no separate build-output search row |
| 11 | Browse opens a sub-prompt that chooses between a file and a folder dialog | Selecting the single browse entry raises the "What would you like to browse for?" sub-prompt offering both a project/solution *file* dialog and a project-directory-or-build-output *folder* dialog, and Escape unwinds without opening a native dialog |
| 12 | shows a solution once rather than also listing its member projects | A `.sln` and its member `.csproj` collapse to a single entry |
| 13 | discovers projects in every folder of a multi-root workspace | Projects from *both* folders of a `.code-workspace` appear — previously only `workspaceFolders[0]` was searched |
| 14 | With Options command skips the target prompt for a single project | `winapp.runWithOptions` auto-selects the only candidate, matching `winapp.run`, and goes straight to the build prompt |
| 15 | F5 with no input in launch.json prompts for a run target | A `winapp` launch configuration that omits `input` falls through to the picker instead of failing with a missing-argument error |
| 16 | With Options skips the build prompts in folder mode | A build-output target goes straight to the toggle prompt, and project-only toggles stay hidden there |
| 17 | checking Download symbols also checks Capture debug output | Selecting the symbols toggle turns on the debug-output toggle it requires, so the pair cannot be submitted half-set |
| 18 | project packaging collects architectures, configuration, and signing | Project mode exposes its architecture, configuration, signing, and self-contained choices |
| 19 | project packaging resolves a solution to one concrete project | A solution input is resolved to an explicit `.csproj` before the architecture prompt |
| 20 | existing-output packaging keeps multi-folder bundle selection | Multiple discovered build outputs can be selected together for an MSIX bundle |
| 21 | existing-output packaging discovers folders across every workspace root | Build outputs from every folder in a multi-root workspace appear in one picker |
| 22 | existing-output packaging preselects the sole discovered folder | The single common-case output is checked initially, so Enter continues the flow |

> When matching the picker, assert on the full placeholder. The command palette's own placeholder is "Type the name of a command **to run**", so a loose `/to run/` match silently reads the palette's rows instead of the picker's.

### `live-run.spec.ts` — 3 tests (opt-in)

The only tests that actually execute the CLI. Everything else stops at the argument vector: the unit tests assert `buildRunArgs` emits what was intended, `run-cli-contract.test.ts` checks those flags against the CLI's schema, and `run-target-picker.spec.ts` escapes out before anything runs. These scaffold a real WinUI app with `dotnet new winui` and drive a full build, deploy, and launch through the command palette.

This also covers the only unverified layer in the palette path: `runWinappRun` joins the argv with `escapePowerShellArg` and sends it to a PowerShell terminal, so the arguments are re-parsed by a shell between the array under test and the process that runs.

**Opt-in**, because unlike the rest of the suite it mutates the machine — registering an MSIX package and launching a GUI app — and takes minutes:

```powershell
$env:E2E_LIVE_RUN=1; npx playwright test live-run
```

It skips with a diagnostic when the .NET SDK, WinUI templates, or the winapp CLI are unavailable. Assertions read the OS (`Get-AppxPackage`, `Get-Process`) rather than terminal text, so they verify what happened rather than what was printed.

| # | Test | Validates |
|---|------|-----------|
| 1 | builds, deploys, and launches a WinUI project | A single `.csproj` auto-selects, builds, registers in development mode, and the process starts |
| 2 | launches and attaches to a WinUI project with F5 | A real `winapp` launch configuration builds and starts the app and VS Code enters a debug session using the C# debugger |
| 3 | applies the With Options build prompts to a project-mode build | Answering the configuration and architecture prompts with `Release` and `x64` reaches the CLI — a `win-x64` Release build appears and the Debug default does not |

Notes for anyone changing this spec:

- Palette tests launch with `--disable-extensions`. C# Dev Kit otherwise recognises the scaffolded project, opens an announcement tab that steals focus from the palette, and builds the project itself, which corrupts the build-output assertions. The F5 test deliberately enables the C# debugger and CI installs it into the isolated extensions directory.
- Seed `User/settings.json` in the temp profile. A fresh profile opens the Welcome tab and focuses the chat input, and either swallows the palette shortcut; no CLI flag covers this.
- `terminal.integrated.gpuAcceleration: "off"` is required for the failure diagnostic. xterm renders to a canvas when accelerated, so `.xterm-rows` is empty and the diagnostic reports "no terminal was opened" even when one is open — actively misleading.
- Each scaffold generates a **new GUID package identity**, so a leaked package cannot be overwritten by a later run; it accumulates. Cleanup kills the app and waits for it to exit, waits for deregistration, then deletes — in that order, because each step holds handles the next one needs released.
- Cleanup is **verified, not best-effort**. If the run cannot remove its own app, package, or directory, `afterAll` throws and names what survived, so a leak fails the suite rather than printing a warning nobody reads. Residue from *earlier* runs is swept too, but only warns: a crashed run can leave VS Code holding its profile directory, which the current run cannot remove and is not responsible for.

### `editor-launch.spec.ts` — 11 tests

Validates that the custom editor launches correctly, all tabs render, and global UI elements are present.

| # | Test | Validates |
|---|------|-----------|
| 1 | manifest editor opens and shows tab bar | Custom editor webview loads and the tab bar is visible |
| 2 | Identity tab is active by default | Identity is selected and its panel is shown on open |
| 3 | all six tabs are visible | Identity, Properties, Dependencies, Resources, Applications, and Capabilities tabs exist |
| 4 | can switch to Properties tab | Tab switching to Properties works and hides Identity |
| 5 | can switch to Dependencies tab | Tab switching to Dependencies works |
| 6 | can switch to Resources tab | Tab switching to Resources works |
| 7 | can switch to Applications tab | Tab switching to Applications works |
| 8 | can switch to Capabilities tab | Tab switching to Capabilities works |
| 9 | can switch back to Identity tab | Returning to Identity works and it becomes selected |
| 10 | View XML button is visible | View XML button exists with the expected label |
| 11 | info banner with feedback link is visible | Info banner and GitHub feedback link are present |

### `identity-tab.spec.ts` — 19 tests

Validates all Identity tab fields, validation rules, processor architecture, ResourceID, and PhoneIdentity.

| # | Test | Validates |
|---|------|-----------|
| 1 | name field is populated from manifest | Manifest Name loads into the Identity Name field |
| 2 | publisher field is populated from manifest | Publisher loads into the Identity Publisher field |
| 3 | version field is populated from manifest | Version loads into the Identity Version field |
| 4 | editing name field updates the XML document | Name edits persist to `Name="..."` in XML |
| 5 | editing version field updates the XML document | Version edits persist to XML |
| 6 | clearing name shows validation error | Empty name triggers validation/error styling |
| 7 | entering valid name clears validation error | Valid name removes the error state |
| 8 | invalid version format shows validation error | Bad version format is rejected |
| 9 | valid version clears error | Valid version removes the error state |
| 10 | processor architecture custom select displays current value | Processor architecture select renders a current value |
| 11 | can change processor architecture | Selecting x64 writes `ProcessorArchitecture="x64"` to XML |
| 12 | add Resource ID button is visible | Optional Resource ID add button is present |
| 13 | clicking Add Resource ID shows the field | Clicking Add Resource ID reveals the field group |
| 14 | entering a Resource ID updates the XML | ResourceId edits persist to XML |
| 15 | Phone Identity section is visible | PhoneIdentity section appears when present in the fixture |
| 16 | Phone Identity fields are populated | Phone Product ID and Publisher ID populate from the manifest |
| 17 | editing Phone Identity updates the XML | Phone Product ID edits persist to XML |
| 18 | remove Phone Identity button removes the section | Removing PhoneIdentity deletes it from XML |

### `properties-tab.spec.ts` — 18 tests

Validates Properties tab fields, validation, logo browse button, and package type selector.

| # | Test | Validates |
|---|------|-----------|
| 1 | display name field is populated | DisplayName loads from the manifest |
| 2 | publisher display name is populated | PublisherDisplayName loads from the manifest |
| 3 | logo path is populated | Logo path loads from the manifest |
| 4 | editing display name updates the XML | DisplayName edits persist to XML |
| 5 | editing publisher display name updates the XML | PublisherDisplayName edits persist to XML |
| 6 | editing logo path updates the XML | Logo edits persist to XML |
| 7 | clearing display name shows validation error | Empty DisplayName triggers validation |
| 8 | clearing publisher display name shows validation error | Empty PublisherDisplayName triggers validation |
| 9 | restoring values clears errors | Restoring both values clears error states |
| 10 | package type selector is visible | Package type dropdown is rendered |

### `dependencies-tab.spec.ts` — 17 tests

Validates target device families, package dependencies, and all dependency sub-types (add/edit/remove).

| # | Test | Validates |
|---|------|-----------|
| 1 | shows existing target device family from fixture | Target device family entries are loaded |
| 2 | target device family fields are populated | Target family title contains Windows.Desktop |
| 3 | add target device family dropdown is visible | Add-family control is present |
| 4 | can add a target device family via dropdown | Adding a family increases the list count |
| 5 | can edit target device family minVersion | MinVersion edits persist to XML |
| 6 | can remove a target device family | Removing a family decreases the list count |
| 7 | add package dependency button is visible | Package dependency add control exists |
| 8 | can add a package dependency | Adding a dependency increases the list count |
| 9 | can edit package dependency name | Package dependency name edits persist to XML |
| 10 | can remove a package dependency | Removing a dependency decreases the list count |
| 11 | add main package dependency button is visible | Main package dependency add control exists |
| 12 | add driver constraint button is visible | Driver constraint add control exists |
| 13 | add OS package dependency button is visible | OS package dependency add control exists |
| 14 | add host runtime dependency button is visible | Host runtime dependency add control exists |
| 15 | add external dependency button is visible | External dependency add control exists |
| 16 | can add and remove a main package dependency | Main package dependency round-trip works |

### `resources-tab.spec.ts` — 7 tests

Validates resource list rendering, add/edit/move/remove operations.

| # | Test | Validates |
|---|------|-----------|
| 1 | shows existing resources from fixture | Resources list is initially populated |
| 2 | resource language field is populated | First resource language loads as `x-generate` |
| 3 | add resource button is visible | Add resource button exists |
| 4 | can add a new resource | Clicking add increases the resource count |
| 5 | can edit resource language | Resource language edits persist to XML |
| 6 | can remove a resource | Removing a resource decreases the count |

### `applications-tab.spec.ts` — 58 tests

Validates application cards, sub-tabs (Info, Extensions, Visual Assets), extension CRUD, visual asset CRUD, and add/remove applications.

| # | Test | Validates |
|---|------|-----------|
| 1 | shows at least one application card | At least one app card renders |
| 2 | application card has title | App card title is visible |
| 3 | app Info sub-tab is visible by default | Info is the default sub-tab |
| 4 | app id field is populated | App ID loads as `App` |
| 5 | app executable field is populated | Executable field is populated |
| 6 | editing app id updates the XML | App ID edits persist to XML |
| 7 | editing app executable updates the XML | Executable edits persist to XML |
| 8 | can switch to Extensions sub-tab | Extensions sub-tab becomes visible |
| 9 | existing extensions are shown | Extension items render if present |
| 10 | can add a Protocol Activation extension and fill its fields | Adding extension via dropdown works, filling Name field persists to XML |
| 11 | can remove the newly added extension | Removing an extension decreases the count |
| 12 | can switch to Visual Assets sub-tab | Visual Assets sub-tab becomes visible |
| 13 | visual asset fields are present | Visual asset inputs are rendered |
| 14 | can add a Splash Screen visual asset via dropdown | Adding optional Splash Screen asset via dropdown works and persists to XML |
| 15 | add application button is visible | Add application button exists |
| 16 | can add a new application | Adding an app increases card count |
| 17 | can remove the newly added application | Removing an app decreases card count |
| 18 | browse executable button is visible | Executable browse button exists |

### `capabilities-tab.spec.ts` — 20 tests

Validates all four capability categories, checkbox toggling, hover descriptions, and custom capability CRUD.

| # | Test | Validates |
|---|------|-----------|
| 1 | General capabilities section is visible | General category renders |
| 2 | Restricted capabilities section is visible | Restricted category renders |
| 3 | Device capabilities section is visible | Device category renders |
| 4 | Custom Capability section is visible | Custom category renders |
| 5 | runFullTrust capability is checked (from fixture) | Restricted `runFullTrust` capability is preselected |
| 6 | can check internetClient capability | Toggling internetClient on updates UI and XML |
| 7 | can uncheck internetClient capability | Toggling internetClient off updates UI and XML |
| 8 | can toggle a device capability | Device capability can be checked and unchecked |
| 9 | description panel exists | Capability description panel is present |
| 10 | hovering a capability shows description | Hovering populates description text |
| 11 | custom capability input is visible | Custom capability input and add button are present |
| 12 | adding empty custom capability shows error | Empty submission shows a required error |
| 13 | adding invalid format custom capability shows error | Invalid format is rejected |
| 14 | typing in input clears validation error | Typing clears the custom capability error |
| 15 | adding valid custom capability succeeds | Valid custom capability is accepted and written to XML |
| 16 | custom capability appears in the custom capabilities list | New custom capability appears in the list |

### `mrt-asset-resolution.spec.ts` — 7 tests

Validates MRT-aware resolution of visual asset paths (issue #191). Uses the `mrt-assets.appxmanifest` fixture together with qualifier-suffixed asset files written into the workspace.

| # | Test | Validates |
|---|------|-----------|
| 1 | unqualified logo backed only by MRT variants is not reported as missing | `Assets\MrtLogo.png` resolves through `MrtLogo.scale-200.png`, so no not-found warning is shown |
| 2 | logo preview falls back to the resolved MRT variant | Store logo thumbnail loads the resolved qualified variant |
| 3 | application visual assets resolve through MRT variants | Visual asset fields on the Applications tab use the same MRT resolution |
| 4 | application logo preview falls back to the resolved MRT variant | Applications tab thumbnail loads the resolved qualified variant |
| 5 | an unqualified file that exists is used as-is | A literal file on disk resolves exactly, with no message |
| 6 | a non-variant sibling does not satisfy the reference | `OnlyBackup.backup.png` is not treated as a variant of `OnlyBackup.png` |
| 7 | a genuinely missing asset still warns | A reference with neither literal file nor variants still warns |

### `parse-error.spec.ts` — 3 tests

Validates error handling for malformed manifests. This spec launches its own VS Code instance with broken XML.

| # | Test | Validates |
|---|------|-----------|
| 1 | shows the parse-error overlay for malformed XML | Malformed manifest XML raises the shared parse-error overlay with its message and "Open in Text Editor" action |
| 2 | "Open in Text Editor" keeps the visual editor open beside it | The overlay's recovery action opens the raw XML in a second editor group instead of replacing the custom editor, so the promised automatic resume is possible |
| 3 | recovers into the editor once the XML is fixed | Repairing the file on disk clears the overlay and populates the form |

### `open-manifest-editor-command.spec.ts` — 2 tests

Validates the two invocation paths of `winapp.openManifestEditor`. This spec launches its own VS Code instance with two manifests in the workspace.

| # | Test | Validates |
|---|------|-----------|
| 1 | title bar button opens the active manifest without a quick pick | Editor title bar button passes the active resource through and opens it directly in the custom editor — no manifest picker |
| 2 | Command Palette invocation shows the manifest quick pick | Palette invocation (no resource argument) lists workspace manifests plus the Browse… entry |

### `push-notifications-fixture.spec.ts` — 8 tests

Validates the editor against the push-notifications-sample fixture, covering identity, properties, dependencies, applications, and capabilities.

| # | Test | Validates |
|---|------|-----------|
| 1 | identity fields are populated correctly | Identity fields load from the push notifications fixture |
| 2 | properties fields are populated correctly | Properties fields (DisplayName, PublisherDisplayName, Logo) load correctly |
| 3 | has one target device family (Windows.Universal) | Exactly one target device family exists and is Windows.Universal |
| 4 | application card is present with correct id | App card exists and its ID is `App` |
| 5 | application has extensions | Extension elements are present in the application |
| 6 | internetClient capability is checked | internetClient is enabled in the fixture |
| 7 | runFullTrust restricted capability is checked | Restricted `rescap:runFullTrust` is enabled in the fixture |
| 8 | editing identity name persists to XML | Editing the name writes back to XML |

### `background-task-fixture.spec.ts` — 17 tests

Validates the editor against the background-task-sample fixture, which exercises PhoneIdentity, multiple device families, all five dependency sub-types, empty resources, custom capabilities, and restricted capabilities.

| # | Test | Validates |
|---|------|-----------|
| 1 | identity fields are populated correctly | Identity fields load from the background task fixture |
| 2 | PhoneIdentity section is visible | PhoneIdentity section is present |
| 3 | PhoneIdentity fields are populated | PhoneIdentity values are loaded correctly |
| 4 | properties fields are populated correctly | Properties fields (DisplayName, PublisherDisplayName, Logo) load correctly |
| 5 | has two target device families | Exactly two target device families exist |
| 6 | first device family is Windows.Universal | First target family is Windows.Universal |
| 7 | second device family is Windows.Desktop | Second target family is Windows.Desktop |
| 8 | main package dependencies are present | Main package dependencies exist |
| 9 | driver constraints are present | Driver constraints exist |
| 10 | OS package dependencies are present | OS package dependencies exist |
| 11 | host runtime dependencies are present | Host runtime dependencies exist |
| 12 | external dependencies are present | External dependencies exist |
| 13 | resources section has no items (empty Resources element) | Resources list is empty |
| 14 | application card is present | App card exists with ID `App` |
| 15 | runFullTrust restricted capability is checked | Restricted `rescap:runFullTrust` is enabled |
| 16 | custom capability is listed | Custom capabilities are rendered |
| 17 | editing display name persists to XML | DisplayName edits write back to XML |

---

## Known flaky tests

These tests occasionally fail on the first attempt but pass on retry (Playwright's built-in retry handles them):

| Test | Reason |
|------|--------|
| `background-task-fixture.spec.ts` › identity fields are populated correctly | Timing — editor may not have fully reloaded after fixture swap |
| `parse-error.spec.ts` › all tests | Shared `beforeAll` launches its own VS Code instance — sensitive to startup timing, so a slow launch fails every test in the file |

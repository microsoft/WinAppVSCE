<p align="center">
  <img src="images/hero.png" alt="WinApp: Run, debug, and package Windows applications right inside Visual Studio Code" width="100%" />
</p>

# WinApp: VS Code Extension

The **WinApp** extension brings the [Windows App Development CLI (WinApp CLI)](https://github.com/microsoft/WinAppCli) into Visual Studio Code so you can initialize, debug, package, and sign Windows applications without leaving the editor.

> **Status: Public Preview**. The WinApp CLI and this extension are experimental and in active development. We'd love your feedback! [File an issue](https://github.com/microsoft/WinAppVSCE/issues).

## Get Started

> The WinApp VS Code Extension is now available in the VS Code Marketplace.

Try the WinApp extension today: [**VS Code Markplace**](https://marketplace.visualstudio.com/items?itemName=Microsoft-WinAppCLI.winapp)

## Features

### Workspace Trust

In an untrusted workspace, XAML syntax highlighting and manifest editing and
IntelliSense remain available. WinApp CLI commands and the manifest editor's
**Regenerate Assets** button are hidden, and the XAML language server stays off.
Starting a WinApp debug session shows VS Code's trust prompt first.

### Command Palette

All commands are accessible from the Command Palette (`Ctrl+Shift+P`). Type **WinApp** to find CLI,
packaging, and language-service commands.

| Command | Description |
|---------|-------------|
| **WinApp: Create WinUI App** | Scaffold a new WinUI 3 app from an official Windows App SDK template. Pick a template, name it, and choose where it goes. Works with no folder open. Requires the .NET SDK. |
| **WinApp: Initialize Project** | Set up a new project with the Windows SDK and/or Windows App SDK. Prompts for SDK channel (stable, preview, experimental, or none). |
| **WinApp: Create Sparse Identity Manifest** | Generate an identity-only `appxmanifest.xml` for an existing executable, without installing SDKs or restructuring the project. Step 1 of the sparse packaging workflow. |
| **WinApp: Create Sparse Identity Package** | Package a sparse identity manifest into an identity-only `.msix`. Step 2 of the sparse packaging workflow. |
| **WinApp: Embed Identity into Executable** | Embed a generated sparse identity into an executable (or write it to a side-by-side `.manifest`). Step 3 of the sparse packaging workflow. |
| **WinApp: Restore Packages** | Restore project packages and dependencies. |
| **WinApp: Update Packages** | Update packages and dependencies to the latest versions. |
| **WinApp: Run Application** | Build and run your app as a loose-layout packaged application with full package identity, which is great for testing APIs that require identity. Select a project (`.csproj`), a solution (`.sln`/`.slnx`), or an already-built output folder. |
| **WinApp: Run Application With Options...** | Same as **Run Application**, but prompts for the build configuration, target architecture, and options such as cleaning app data, skipping the build, detaching, or unregistering on exit. |
| **WinApp: Create Debug Identity** | Add sparse package identity to an existing executable so you can launch and debug it directly from VS Code with identity. |
| **WinApp: Unregister Package** | Unregister a sideloaded development package (e.g., one registered via Run or Create Debug Identity). |
| **WinApp: Create MSIX Package or Bundle** | Build and package a `.csproj`, or package existing build output. Select multiple project architectures or build output folders to produce a multi-architecture `.msixbundle`. Project mode supports Release, Debug, and custom build configurations and can honor project signing, generate a development certificate, or create unsigned output. On completion, a notification names the artifact and offers **Reveal in Explorer**, **Sign**, and **Install** actions. |
| **WinApp: Generate Manifest** | Generate an `AppxManifest.xml` from a template (packaged or sparse). |
| **WinApp: Add Manifest Execution Alias** | Add an execution alias to the manifest so the packaged app can be launched from the command line. |
| **WinApp: Update Manifest Assets** | Auto-generate all required app icon assets from a single source image (PNG, JPG, GIF, or BMP). |
| **WinApp: Generate Certificate** | Create a development certificate for signing, with an option to also install (trust) it. Installing prompts for admin via a UAC window when VS Code isn't elevated. |
| **WinApp: Install Certificate** | Install (trust) an existing `.pfx` or `.cer` certificate in the machine store. Prompts for admin via a UAC window when VS Code isn't elevated. |
| **WinApp: Certificate Info** | Display certificate details (subject, thumbprint, expiry) to verify a certificate matches your manifest. |
| **WinApp: Open Manifest Editor** | Discover workspace manifests, select one (or **Browse…** for another file), and open it in the AppxManifest Editor. |
| **WinApp: Sign File** | Sign an MSIX/APPX package, executable, or library with a certificate. |
| **WinApp: Run SDK Tool** | Run Windows SDK tools (`makeappx`, `signtool`, `mt`, `makepri`) with custom arguments. |
| **WinApp: Get WinApp Path** | Show paths to installed SDK components. |
| **WinApp: Show XAML Language Server Status** | Show whether the WinUI XAML language server is running, the editor is in syntax-only mode, or IntelliSense is disabled in Settings. |
| **WinApp: Restart Language Server** | Restart the WinUI XAML language server (e.g. after changing server settings). |
| **WinApp: Attach DevTools to Running App** | Open [WinUI DevTools](#winui-devtools) for a WinUI 3 app that is already running. |
| **WinApp: Show DevTools Panel** | Reopen the DevTools panel for an app that still has DevTools attached. |
| **WinApp: Open DevTools Comments** | Read and manage saved DevTools comments without running the app. |

#### Workspace & Multi-Project Support

The extension supports workspaces where the app project is **not** at the root, such as monorepos, multi-app repositories, or nested project structures.

**How it works:**

When you run a project-context WinApp command (such as **Initialize Project**, **Restore/Update Packages**, **Generate Manifest**, **Update Manifest Assets**, **Add Manifest Execution Alias**, **Generate Certificate**, **Unregister Package**, or **Get WinApp Path**), the extension resolves the target project directory using this priority:

1. **`winapp.appDirectories` setting**: If specified in `.vscode/settings.json`, the extension uses these paths directly (no scanning). With one entry, it auto-selects; with multiple, it shows a QuickPick.
2. **Project at workspace root**: If a recognized project exists at the root, commands run there immediately.
3. **Automatic scan**: Searches the workspace for compatible projects and prompts if multiple are found.

Commands that already take an explicit target, such as **Create Sparse Identity Package** (sparse manifest), **Create Sparse Identity Manifest** and **Embed Identity into Executable** (executable pickers), **Sign File** (workspace QuickPick with file-dialog fallback), **Install Certificate**, and **Certificate Info** (file pickers), operate on the file or folder you select and do not run project detection.

**Run Application**, **F5**, and project-mode **Create MSIX Package or Bundle** share runnable `.csproj` and `.sln` discovery rather than the project-directory detection above. Run falls back to build output when no runnable project is available; packaging asks up front whether to build a project or package existing output. You can always pick something that wasn't listed with **Browse…**. Running or packaging a build output folder needs a `Package.appxmanifest` (or `AppxManifest.xml`) in it. Run **WinApp: Generate Manifest** if you don't have one.

**Configuration (optional):**

To skip automatic scanning, add the `winapp.appDirectories` setting to your workspace:

```jsonc
// .vscode/settings.json
{
  "winapp.appDirectories": [
    "apps/my-app",
    "apps/shell"
  ]
}
```

| Scenario | Behavior |
|----------|----------|
| Setting has 1 entry | Project-context commands auto-target that directory |
| Setting has multiple entries | QuickPick prompt to choose which project |
| Setting is absent or empty | Falls back to auto-detection (see below) |

**Auto-detection behavior (when setting is not configured):**

| Scenario | Behavior |
|----------|----------|
| Project at workspace root | Command runs directly (no prompt) |
| No project at root, 1 project found elsewhere | Auto-selects that project |
| No project at root, multiple projects found | Shows a QuickPick list to choose which project to target |
| No projects found anywhere | Falls back to workspace root (the CLI will report an error if initialization is required) |

**Supported project types:** .NET (WPF, WinForms, WinUI 3, Console), Electron, Tauri, Flutter, Rust, and C++ (CMake).

The **WinApp: Initialize Project** command has additional behavior: when no project is at the root, it searches and lets you pick which project to initialize. If no projects are found at all, it offers to initialize in the current directory anyway.

> **Note:** If more than 10 projects are discovered, the search stops and the QuickPick indicates that the list may be incomplete.

### Integrated Debugging

The extension provides a **custom `winapp` debug type** that launches your app with package identity and automatically attaches the appropriate debugger, all from a single **F5** press.

You can press F5 without creating `launch.json` first: WinApp contributes a default configuration and prompts for the run target when needed. When a WinApp workspace has no launch configuration yet, an activation-time notification also offers to add the default entry to `.vscode/launch.json`.

**How it works:**

1. You press **F5** (or start a debug session).
2. The extension resolves what to run from `input` in `launch.json`. If `input` isn't set, it searches every workspace folder for projects and solutions, falling back to scanning for build output folders, and prompts you to pick one.
3. If the target is a project or solution, WinApp restores and builds it first. If it's a build output folder, WinApp launches it as-is.
4. It launches your app via `winapp run` to give it package identity, using the manifest specified via `manifest` in `launch.json` or auto-detected by the CLI.
5. A child debug session attaches to the running process using the debugger you specified.

> **Point `input` at a project to get builds for free.** When `input` is a `.csproj`, `.vcxproj`, `.sln`, or `.slnx`, `winapp run` restores and builds before launching, so your code changes are always reflected. When `input` is a build output folder, WinApp **does not** build; you must rebuild yourself (or use a `preLaunchTask`) after making code changes.

> When `input` is a build output folder, you can automate the build step by adding a `preLaunchTask` to your `launch.json` configuration. This tells VS Code to run a build task before every debug session, so your changes are always compiled before launch. Apps without a project file, such as Electron, Rust, and CMake-based C++ apps, always run this way, so a `preLaunchTask` is the way to keep their builds current.
>
> 1. Define a build task in `.vscode/tasks.json`. Any build command works; this example uses .NET, but `npm run build`, `cargo build`, or an MSBuild invocation work the same way:
>    ```jsonc
>    {
>        "version": "2.0.0",
>        "tasks": [
>            {
>                "label": "build",
>                "command": "dotnet",
>                "type": "process",
>                "args": ["build", "${workspaceFolder}"],
>                "problemMatcher": "$msCompile"
>            }
>        ]
>    }
>    ```
> 2. Reference it in your `launch.json`:
>    ```jsonc
>    {
>        "type": "winapp",
>        "request": "launch",
>        "name": "WinApp: Launch and Attach",
>        "preLaunchTask": "build"
>    }
>    ```

**Supported debuggers:**

| `debuggerType` | Language | Required Extension |
|----------------|----------|--------------------|
| `coreclr` | C# / .NET | [C#](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csharp) |
| `cppvsdbg` | C / C++ | [C/C++](https://marketplace.visualstudio.com/items?itemName=ms-vscode.cpptools) |
| `node` | Node.js / Electron | Built-in |

> On your first debug session, if the extension for the selected `debuggerType` isn't installed, WinApp offers to install it and continues the session automatically, no manual reload needed in most cases. If no `debuggerType` is set and none is installed yet, WinApp lets you pick the debugger that matches your project (C#, C/C++, or built-in Node.js/Electron).

**Example `launch.json`:**

```jsonc
{
    "version": "0.2.0",
    "configurations": [
        {
            "type": "winapp",
            "request": "launch",
            "name": "WinApp: Launch and Attach",
        }
    ]
}
```

**Configuration properties:**

`input` accepts either a **project or solution** (project mode: WinApp restores, builds, and then launches) or a **build output folder** (folder mode: WinApp launches what is already built). Properties marked *project mode only* are ignored when `input` is a build output folder.

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `input` | string | | What to run: a project (`.csproj` or C++ `.vcxproj`), a solution (`.sln`/`.slnx`), a directory containing one, or a build output folder (e.g., `${workspaceFolder}/bin/Debug/net8.0-windows10.0.22621`). If not set, you will be prompted to select a target. |
| `inputFolder` | string | | **Deprecated.** Use `input`, which also accepts projects and solutions. Still honored for existing configurations; if both are set, `input` wins. |
| `project` | string | | *Project mode only.* Selects which project to launch, by name or path, when `input` is a solution or a directory containing more than one runnable app project. |
| `configuration` | string | `Debug` | *Project mode only.* Build configuration to use. |
| `arch` | string | current process arch | *Project mode only.* Target architecture (`x64`, `arm64`, or `x86`). Ignored when `runtime` is set. |
| `framework` | string | | *Project mode only.* Target framework moniker to build, for multi-targeted projects (e.g., `net8.0-windows10.0.19041.0`). |
| `runtime` | string | | *Project mode only.* Runtime identifier to build for (e.g., `win-x64`). Overrides `arch`. Only Windows RIDs are supported. |
| `properties` | object | | *Project mode only.* MSBuild properties to pass to the build, as name/value pairs. |
| `noBuild` | boolean | `false` | *Project mode only.* Run the existing build output without rebuilding. |
| `noRestore` | boolean | `false` | *Project mode only.* Do not restore the project before building. Has no effect alongside `noBuild`. |
| `aot` | boolean | `false` | *Project mode only.* Run the project's configured .NET Native AOT publish instead of an ordinary build. Requires an effective `PublishAot=true`. Native AOT has no managed CLR, so WinApp selects `cppvsdbg`; if `debuggerType` is explicitly set, it must be `cppvsdbg`. |
| `clean` | boolean | `false` | Remove the existing package's application data (LocalState and settings) before deploying. |
| `unregisterOnExit` | boolean | `false` | Remove the development package registration after the application exits. |
| `withAlias` | boolean | `false` | Launch through the app's execution alias so stdin/stdout are inherited, instead of through AUMID activation. Console apps (`OutputType=Exe`) already launch this way, so this is for forcing it for a windowed app. The CLI adds the `uap5:ExecutionAlias` to the manifest it stages, so no manifest edit is needed. Cannot be combined with `withoutAlias`. |
| `withoutAlias` | boolean | `false` | Launch through AUMID activation even for a console app, which would otherwise use its execution alias. The app then runs without a console. Cannot be combined with `withAlias`. |
| `executable` | string | auto-detect | *Folder mode only.* Which executable to launch, relative to the input folder, when the manifest uses a `$targetnametoken$` placeholder and the folder holds more than one `.exe`. |
| `manifest` | string | auto-detect | Path to the package manifest. The CLI locates an existing `Package.appxmanifest` or `AppxManifest.xml` in the input folder or current directory; it never generates one. |
| `debuggerType` | string | | Optional underlying debugger override (`coreclr`, `cppvsdbg`, or `node`). If omitted, WinApp reuses an installed debugger or prompts you to pick one. |
| `workingDirectory` | string | workspace folder | Working directory for the application. |
| `args` | string | | Command-line arguments to pass to the application. |
| `outputAppxDirectory` | string | | Output directory for the loose-layout package. Defaults to an `AppX` folder inside the input folder. |
| `devTools` | string | CLI default | [WinUI DevTools](#winui-devtools) mode, the same as `winapp run --devtools`: `on` (with the in-app toolbar), `headless` (no toolbar; the VS Code panel still works), or `off`. Omit to use the CLI's default. An app that isn't WinUI 3 still starts, without DevTools, and a warning says why. |
| `noDebug` | boolean | `false` | Launch the app without attaching a debugger. DevTools still works, and no debugger extension is required. Equivalent to **Run Without Debugging** (Ctrl+F5). |

### WinUI DevTools

For a **WinUI 3 app** (a `.csproj` with `UseWinUI`, or a C++ `.vcxproj` that uses the Windows App SDK and has XAML pages), **F5** also starts **WinUI DevTools**, a live view of the running app's XAML tree. It follows the CLI's saved default, which is on unless you run `winapp config set run.devtools off`, and the app still launches if DevTools can't attach. Set `devTools` to `on` or `headless` to request it explicitly, including for a build output folder; a WinUI app then fails to launch if DevTools can't attach, so you see why. Other app types, such as WPF, Windows Forms, or Electron, launch without DevTools, with a warning if you requested it.

DevTools has two halves, and you can use either on its own:

- **The in-app overlay:** a small toolbar drawn over your running app. Use it to point at an element on screen and highlight it.
- **The DevTools panel in VS Code:** opens beside your code when the app starts. This is where you read and change the tree.

**In the panel:**

| | |
|---|---|
| **Visual tree** | The live element tree. Hovering highlights an element; selecting a row also synchronizes the engine selection. Expand a truncated branch to load its children. |
| **Filter** | Type to match element types, names and their on-screen text; prefix with `#` to search names only. The selected element stays visible while filtering. |
| **Pick element** (Ctrl+Shift+C) | Click an element in the running app to select it in the tree. |
| **Track keyboard focus** | Follow focus through the app as you tab around it, useful for chasing down accessibility and tab-order bugs. |
| **Layout adorners** | Draw margin, padding and alignment over the selected element, in the app and as a box model in the panel. |
| **Just my XAML** | Hide framework-internal elements so the tree matches the markup you wrote. On by default. If an app has no XAML source information (DevTools attached after it started), the panel says so and shows the full tree. |
| **Property grid** | Read and edit properties live. **Computed** shows every property's resolved value; **Set** shows only what was authored, grouped by where it came from. Colors open a themed picker with common presets, enums become dropdowns, and a bound property shows its path, mode and why it is or isn't resolving. |
| **Resources and bindings** | Assign a resource key (suggested from the keys that fit the property), install a binding (its path is checked against the DataContext as you type), switch an `x:Bind` to a `{Binding}`, or write a test value through a TwoWay binding to its source. **Restore original** undoes a resource or binding change when the app can save what it replaced. A test value has no undo; the panel shows the old value so you can write it back. |
| **Go to source** | The properties header names the file and line that declared the selected element. Click it to open that XAML in an adjacent editor group. |
| **References** | Lists the element's links to and from other elements, such as `AutomationProperties.LabeledBy` and XY focus targets. |
| **Reactor apps** | For a [Microsoft.UI.Reactor](https://github.com/microsoft/microsoft-ui-reactor) app, tree rows show components, C# names and call sites, and **Just my XAML** becomes **Just my code**. The header links to the C# that created the element, and a component section shows its props and hooks. You can edit state hooks live and run event handlers. |
| **Comments** | Select an element and use **Comment** in its header to leave a note; its saved note shows there with **Edit** and **Resolve**. The Comments tab lists open notes by file, marks the ones whose element is not on screen, and selects an element when you click its note. Each note follows the element's declaration in your source. |

**Launching without a debugger.** DevTools does not need one. Set `"noDebug": true` and you get the overlay and the panel with no debugger extension involved:

```jsonc
{
    "type": "winapp",
    "request": "launch",
    "name": "WinApp: Inspect UI",
    "noDebug": true
}
```

**Notes and limits:**

- **Attach to an existing app:** run **WinApp: Attach DevTools to Running App** and choose the app. If more than one workspace project could have built it, you're asked which. This attaches DevTools, not a language debugger.
- **Reopen a closed panel:** run **WinApp: Show DevTools Panel** and choose the app.
- **Comments without a running app:** run **WinApp: Open DevTools Comments**. Saved comments can be read, resolved, deleted, and opened in source without launching the app. Live DevTools panels also stay open after debugging stops, with live controls disabled and saved comments available. Comment creation still requires a live element selection.
- **One inspector:** the extension registers as the app's inspector, so the toolbar's inspect button, its comments list, **Open in DevTools**, and picks in the app all open the VS Code panel instead of a separate inspector window.
- Picking reveals the VS Code panel and clears its text filter. A picked element that isn't in the tree, such as part of a control template, appears as an extra root.
- **Packaged apps need App execution aliases enabled** in Windows Settings for DevTools to attach.
- Editing a property changes the running app only. It does not write back to your XAML; rebuild to keep a change.
- Writing a test value through a binding, and restoring an app's original binding, need a .NET app.
- In a Reactor app, a property set in C# is reapplied when its component re-renders with a changed value, so a live edit to it can be overwritten.
- Set `"devTools": "headless"` to keep the VS Code panel but stop drawing the toolbar over your app, for example while recording a demo or taking screenshots.

> The `--detach` and `--no-launch` CLI options are deliberately not available in `launch.json`: both leave no running process for the debugger to attach to. Use **WinApp: Run Application With Options...** if you need them. The same applies to `--debug-output` and `--symbols` — `--debug-output` attaches the CLI's own debugger, and only one debugger can attach to a process at a time.

**Choosing build settings:**

**Run Application** builds with the CLI's own defaults and prompts only for the target. To change the configuration, architecture, or any of the run toggles, use **WinApp: Run Application With Options...**, which prompts for them per run. For a setting you want applied every time, put it in a `launch.json` configuration and start with F5.

### AppxManifest Visual Editor

The extension includes a **visual editor** for `AppxManifest.xml` and `.appxmanifest` files. Instead of hand-editing XML, you get a form-based UI organized into tabs:

| Tab | What you can edit |
|-----|-------------------|
| **Identity** | Package name, publisher, version, processor architecture, phone identity (optional), and resource ID |
| **Properties** | Display name, publisher display name, description, and store logo path |
| **Dependencies** | Target device families (min/max versions), package dependencies, main package dependencies, driver constraints, OS package dependencies, host runtime dependencies, and external dependencies |
| **Resources** | BCP-47 language declarations (e.g. `en-us`, `fr-fr`) |
| **Capabilities** | General, restricted, device, and custom capabilities (e.g. Internet Client, Run Full Trust, Microphone) |
| **Applications** | Application entries including executable path, entry point, trust level, runtime behavior, visual elements (logos, splash screen, tile options), and extensions (protocol activation, COM servers, background tasks, file type associations, app services, and more) |

**Key features:**

- **Real-time validation** — inline errors for required fields, format rules (publisher DN, version, GUIDs, BCP-47, hex colors), and extension field requirements
- **Asset generation** — "Regenerate Assets" button invokes the CLI to auto-generate all icon sizes from a single source image
- **Extension management** — add/remove typed extensions (Protocol Activation, COM Server, Background Tasks, File Type Association, App Execution Alias, Startup Task, Share Target, App Service, Toast Notification Activation, MCP Server) with pre-filled templates
- **Reorderable lists** — drag dependencies and resources up/down to control XML element order
- **Format-preserving edits** — changes are applied surgically to the XML text, preserving your whitespace, comments, and attribute ordering
- **State-preserving refresh** — editing the XML in a text editor updates the form in place, keeping your selected tab, expanded fields, and scroll position
- **Recoverable parse errors** — while the XML can't be parsed the form is covered by an explanatory overlay instead of closing, and editing resumes as soon as the XML is valid again

**How to open:**

When you open an `AppxManifest.xml` or `.appxmanifest` file, VS Code will offer the visual editor as an option alongside the default text editor. You can switch between them at any time by right clicking on the file and selecting the **Open With…** command.

### WinApp XAML IntelliSense

**WinApp XAML IntelliSense** provides a XAML language service for WinUI 3 (`.xaml`) files. Beyond syntax highlighting, it provides project-aware editing that understands your app's types, `x:Class`, `x:Bind` targets, and `App.xaml` resources.

| Feature | What it does |
|---------|--------------|
| **Completion / IntelliSense** | Elements, properties, events, attached properties, enum and bool values, markup extensions, and resource keys, resolved against your app source and its references. Custom controls reuse an existing prefix or get the `xmlns` declaration added for you. |
| **Hover** | Type and member information for elements, properties, and resource references. |
| **Go to Definition (F12)** | Jump to C# declarations for event handlers and `x:Bind` members, and to `x:Name` and resource-key declarations. SDK and NuGet types are compiled metadata with no source to open, so F12 does nothing there — hover to inspect them instead. |
| **Diagnostics** | Syntactic diagnostics as you type, plus semantic validation against the resolved type system. |
| **Find All References / Rename** | For `x:Name` declarations and resource keys. Rename declines ambiguous external-dictionary references and theme variants rather than making partial edits. |
| **Formatting** | Whole-document and range formatting. |
| **Semantic tokens** | Type-aware colorization layered on top of the TextMate grammar. |
| **Code actions** | Press **Ctrl+.** to fix misspelled types, properties, and values, import and qualify unresolved types, add namespace declarations, insert `x:DataType`, repair bindings, names, and Setter properties, or generate event handlers. |

The server starts automatically when you open a `.xaml` file. It ships as a self-contained native executable, so it runs whether or not .NET is installed — .NET is a requirement of the *project-aware* features, not of the editor.

#### Language support

Project-aware features require a confirmed WinUI 3 `.csproj`: a standard .NET SDK project targeting Windows, with `UseWinUI` enabled and an explicit `Microsoft.WindowsAppSDK` or `Microsoft.WindowsAppSDK.WinUI` package reference. Imported project settings and central package versions are supported. A matching type or XAML namespace alone does not qualify.

- **Confirmed C# WinUI 3 projects** get the full feature set, with the .NET 10 SDK installed. Without it the server still runs and the status bar reports **WinApp: .NET SDK Required for XAML IntelliSense** with an install link. WinApp never installs .NET for you; it links to the official download.
- **Other or unconfirmed projects** retain syntax-only editing and show **WinApp: WinUI 3 Required for XAML IntelliSense**. WinApp does not automatically restore or build them for XAML IntelliSense. This applies to unfamiliar XAML frameworks too, not just WPF or MAUI. Ordinary .NET libraries referenced by an eligible WinUI project remain usable.
- **C++/WinRT** gets language-independent editing only — formatting, folding, outline, close-tag completion, document links, and syntax diagnostics. Completion, hover, and F12 are unavailable, because the server cannot yet read types from a `.vcxproj`.

Full IntelliSense for C++/WinRT is planned. [Let us know](https://github.com/microsoft/WinAppVSCE/issues) if this matters to you.

#### Loading and status

Features light up in stages so editing stays responsive: formatting, folding, outline, and syntax diagnostics work immediately, then WinUI SDK and package types, then your own types and semantic diagnostics. The status bar tracks the active document and clears once it reports **WinApp: XAML IntelliSense Ready**.

Other statuses appear only when something needs attention — unrestored packages, a reference that failed to build, or a missing .NET SDK. A notification offers the fix (restore, build, or install the SDK); selecting the status item itself shows the details in the output channel. A project that has never been built still resolves, and packages are restored for you in a trusted workspace. If the server cannot start at all, XAML editing falls back to syntax highlighting and a notification names the cause. Use **WinApp: Show XAML Language Server Status** for server status and **WinApp: Restart Language Server** to restart it.

| Setting | Default | Description |
|---------|---------|-------------|
| `winapp.xaml.intelliSense.enable` | `true` | Starts the XAML language server when XAML files are opened. Disabling it keeps syntax highlighting active. |
| `winapp.xaml.diagnostics.level` | `all` | Controls XAML diagnostics: `all`, `errorsOnly`, or `off`. Changes apply immediately to open XAML documents. |
| `winapp.xaml.formatting.provider` | `auto` | Avoids competing formatters by using the C# extension's XAML formatter when its XAML tools are enabled. Set to `winapp` to opt into WinApp formatting, or `disabled` to register neither WinApp formatter. |

#### C# code-behind IntelliSense

The XAML language service covers `.xaml` files. For IntelliSense in `.xaml.cs` code-behind, install the [C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit), which requires the .NET SDK your project targets. Open the folder containing the `.csproj` (not a single file), then restore and build once before reloading VS Code:

```powershell
dotnet restore path\to\App.csproj
dotnet build path\to\App.csproj -p:Platform=x64
```

Older C# Dev Kit builds reported false `CS0103` errors in code-behind for `InitializeComponent()` and `x:Name` fields, because the workspace omitted the partial classes generated by the WinUI XAML compiler. A fix for [this issue](https://github.com/microsoft/vscode-dotnettools/issues/2990) has shipped — update C# Dev Kit if you still see these errors.

### AppxManifest IntelliSense

When you edit an `AppxManifest.xml` or `.appxmanifest` file in the text editor, the extension provides schema-aware IntelliSense powered by bundled AppxManifest XSD schemas from the Windows SDK. That means completions, hovers, validation, and navigation are based on the same schema definitions used by Windows manifests.

**What you get:**

- **Element completions**: context-aware child element suggestions for the current XML location
- **Attribute completions**: valid attributes for the current element
- **Attribute value completions**: allowed enum values from XSD restrictions
- **Hover documentation**: element and attribute descriptions from XSD annotations
- **Diagnostics**: errors for missing required attributes/elements, invalid values, and pattern violations; warnings for undeclared attributes
- **Go to Definition**: **F12** / **Ctrl+Click** jumps to the relevant schema definition

**Supported files:**

- `**/[Aa]ppx[Mm]anifest.xml`
- `**/*.appxmanifest`

**Switching between text and visual editors:**

When viewing a manifest in the text editor, click the **preview icon** (📋) in the editor title bar to switch to the visual editor. From the visual editor, click **View XML** to switch back.

**Disabling IntelliSense:**

If you prefer to use the extension's other features (run, pack, sign, etc.) without IntelliSense, you can disable it in your settings:

```jsonc
// .vscode/settings.json or User Settings
{
  "winapp.manifest.intelliSense.enable": false
}
```

You can also disable just the diagnostic underlines while keeping completions and hover:

```jsonc
{
  "winapp.manifest.diagnostics.level": "off"
}
```

**Configuration:**

| Setting | Description |
|---------|-------------|
| `winapp.manifest.intelliSense.enable` | Enable or disable all IntelliSense features (completions, hover, diagnostics, Go to Definition). Default: `true`. |
| `winapp.manifest.diagnostics.level` | Filter manifest diagnostics: `off` disables validation, `warning` shows all diagnostics, and `error` shows only errors. Default: `warning`. |
| `winapp.manifest.intelliSense.diagnostics.strictChildPlacement` | When enabled, report known manifest elements that appear under an unexpected parent even when substitution-group coverage is incomplete. |

## Scenarios

### Create a new WinUI app

Run **WinApp: Create WinUI App** to scaffold a WinUI 3 app from an official Windows App SDK template. The command:

1. **Loads the templates** — Fetches the available WinUI templates, installing the template pack on first run. If a pack is already on your machine, you're asked whether to use it or install the latest (a machine-wide change that affects all `dotnet new` tooling).
2. **Asks for a template** — Choose from the templates the CLI reports, such as the blank app, the MVVM app, or a class library.
3. **Asks for a name and a location** — Pick the folder to create the app in; the project lands in `<folder>/<name>`. If the CLI reports that the directory already has files, you're offered the chance to create there anyway.
4. **Confirms where it landed** — A notification names the new app and its full path.

The [.NET SDK](https://dotnet.microsoft.com/download) 8.0.100 or later is required — this is the only WinApp command that needs it. If it's missing or older than 8.0.100, the command stops before prompting and offers a link to the installer.

### Initialize and set up a project

Run **WinApp: Initialize Project** to configure your project with the Windows SDK and/or Windows App SDK. The command:

1. **Detects your project**: If there's a recognized app project at the workspace root, it proceeds immediately. Otherwise, it searches the workspace and presents a list of discovered projects for you to choose from.
2. **Asks for SDK channel**: Select stable, preview, experimental, or none (for projects like Rust/Tauri that bring their own SDK bindings).
3. **Runs `winapp init`**: Sets up the manifest, SDK packages, and configuration for the selected project.

### Debug with package identity

Many Windows APIs (notifications, background tasks, on-device AI, share targets) require your app to have **package identity**. The WinApp debug type gives your app identity automatically when you press F5, so you can test these APIs during development without building a full MSIX installer.

For scenarios where you need to debug startup code from the very first instruction, use **WinApp: Create Debug Identity** to register a sparse package for your executable, then launch it normally with your preferred debugger.

When you're done testing, use **WinApp: Unregister Package** to clean up sideloaded packages without leaving VS Code.

### Inspect a running WinUI app

Press **F5** on a WinUI 3 app and [WinUI DevTools](#winui-devtools) comes up with it: an overlay on the app and a panel in VS Code showing the live visual tree. Select an element to see its properties, edit one to try a change without rebuilding, or use **Pick element** to go the other way and find the markup behind something you can see on screen.

You don't need a debugger for this. Set `"noDebug": true` in your launch configuration and you can inspect the UI without installing a debugger extension. That is useful for a quick look at someone else's app, or for watching focus move through a dialog you're making accessible.

### Generate manifests and assets


Use **WinApp: Generate Manifest** to create an `Package.appxmanifest` from a template, then **WinApp: Update Manifest Assets** to auto-generate all required app icons from a single source image. Use **WinApp: Add Manifest Execution Alias** to add a command-line alias so your packaged app can be launched by typing its name in a terminal.

### Package and sign

Use **WinApp: Create MSIX Package or Bundle** to package either a .NET `.csproj` or existing build output. A single target produces an `.msix`; selecting multiple architectures or build output folders produces an `.msixbundle`.

When packaging finishes, you can reveal, sign, or install the generated package. Use **WinApp: Sign File** to sign MSIX/APPX packages, `.exe` files, and `.dll` files with a `.pfx` certificate.

Use **WinApp: Create Sparse Identity Package** for an identity-only manifest. It produces a `.identity.msix` and offers **Reveal** and **Sign**, but not the normal **Install** action because registration also requires the external application location.

### Give an existing app package identity (sparse packaging)

Sparse packaging grants package identity to an app that already builds and ships as a plain desktop executable, with no project restructuring, SDK install, or deployment change. The app keeps running from its normal install location; only a small identity package is registered alongside it.

Run these three commands in order:

1. **WinApp: Create Sparse Identity Manifest**: Pick the executable you want to grant identity to. WinApp generates an identity-only `appxmanifest.xml` plus placeholder `Assets/` in a `sparse/` folder beside the project. Package name, publisher, and version are inferred from the executable's file version info; open the generated manifest in the **AppxManifest Editor** if you want to change them. If a manifest is already there, WinApp asks before overwriting it.
2. **WinApp: Create Sparse Identity Package**: Select the generated `sparse/appxmanifest.xml`. This produces a `.identity.msix`. Sign it with **WinApp: Sign File** (or let the pack step generate a development certificate). To trust that generated certificate, run **WinApp: Install Certificate**, which handles the required administrator prompt.
3. **WinApp: Embed Identity into Executable**: Point at the same executable. WinApp records the package identity so Windows will associate the running process with the registered package.

> **Important:** Embedding identity into an `.exe` rewrites the binary in place, which invalidates any existing Authenticode signature. WinApp displays a reminder while embedding; sign the executable *after* embedding, not before. Choosing a side-by-side `.manifest` target instead leaves the binary untouched.

For local testing, finish the workflow by deploying the generated assets beside
the executable and registering the identity package against that external
location:

```powershell
Copy-Item .\sparse\Assets -Destination .\bin\Release\Assets -Recurse -Force
Add-AppxPackage -Path .\MyApp.identity.msix `
  -ExternalLocation (Resolve-Path .\bin\Release)
```

The external location must be the directory that contains the executable and
the `Assets\` layout referenced by the sparse manifest. This is why sparse
packages offer **Reveal** and **Sign**, but not the normal **Install** action:
registration requires the application-specific external location. Production
installers should copy the app, assets, and identity MSIX, then perform the same
external-location registration. Unregister during cleanup with:

```powershell
Get-AppxPackage -Name <manifest Identity Name> | Remove-AppxPackage
```

### Access Windows SDK tools

**WinApp: Run SDK Tool** gives you direct access to `makeappx`, `signtool`, `mt`, and `makepri`: no need to find SDK installation paths or open a separate Developer Command Prompt. Arguments are passed directly to the selected tool without shell interpretation; double-quote values that contain spaces.

## Supported Frameworks

The winapp CLI (and this extension) works with any Windows app framework:

- **.NET**: WPF, WinForms, Console, WinUI 3
- **C / C++**: Win32, CMake, MSBuild
- **Electron** / **Node.js**
- **Rust**
- **Tauri**
- **Flutter**

## Requirements

- Windows 10 or later
- Visual Studio Code 1.109.0 or later
- The [.NET SDK](https://dotnet.microsoft.com/download), for two optional features: 8.0.100 or later for **WinApp: Create WinUI App**, which delegates scaffolding to `dotnet new`, and .NET 10 for project-aware XAML IntelliSense in C# projects. The extension never installs or bundles it, and the XAML language server itself needs no .NET. See [WinApp XAML IntelliSense](#winapp-xaml-intellisense).

The winapp CLI is bundled with the extension: no separate installation required.

For debugging, install the debugger extension that matches your app's language (see [Supported debuggers](#integrated-debugging) above).

[WinUI DevTools](#winui-devtools) needs no extra install, but applies to WinUI 3 apps only. Packaged apps additionally need **App execution aliases** enabled in Windows Settings.

## Troubleshooting

| Problem | Cause | Solution |
|---------|-------|----------|
| **Invalid `input` notification when pressing F5** | The configured path is missing, or (in folder mode) is not a directory or contains no `.exe`. | Select **Open debug configuration** in the notification to open the relevant debug or launch configuration, then correct `input`. |
| **Debugger doesn't attach** | The required debugger extension isn't installed. | Install the matching extension for your language — see [Supported debuggers](#integrated-debugging). |
| **App launches but changes aren't visible** | `input` points at a build output folder, which WinApp launches as-is without building. | Point `input` at your `.csproj` or `.sln` so WinApp builds before launching, rebuild manually before pressing F5, or add a `preLaunchTask` (see the tip in [Integrated Debugging](#integrated-debugging)). |
| **Certificate trust error when running** | The development certificate isn't installed or has expired. | Run **WinApp: Generate Certificate** and choose to also install it, or run **WinApp: Install Certificate** with your existing `.pfx` file. Both prompt for admin (UAC) when VS Code isn't elevated. |
| **DevTools panel doesn't open on F5** | `devTools` is `off`, the app isn't a WinUI 3 app, or the CLI's saved default is off. | Set `"devTools": "on"` for a WinUI 3 app. If you requested DevTools for another app type, a warning explains why it was skipped. |
| **DevTools panel opens but never connects** | The app is packaged and App execution aliases are off, or the app closed before DevTools attached. | Enable **App execution aliases** in Windows Settings and relaunch. The panel reports the reason it couldn't connect. |
| **A property edit disappeared after rebuilding** | Edits in the property grid change the running app only. | Make the change in your XAML to keep it; the grid is for trying things out, not for authoring. |
| **"Access denied" or permission errors** | Some operations (package registration) require elevation. Certificate install now prompts for admin automatically. | Approve the UAC prompt when it appears, or run VS Code as Administrator. |

## Feedback and Support

- [File an issue or feature request](https://github.com/microsoft/WinAppVSCE/issues)
- [Support Guide](https://github.com/microsoft/WinAppVSCE/blob/main/SUPPORT.md)

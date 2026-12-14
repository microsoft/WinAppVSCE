# Run and Debug

WinApp runs your app with **package identity**, so you can test APIs that need it (notifications, background tasks, on-device AI, share targets) without building an MSIX installer. Run it from the Command Palette, or press **F5** to launch it and attach a debugger in one step.

## Get started

1. Open your app's folder.
2. Press **F5** and choose **WinApp** if asked. You don't need a `launch.json`: WinApp prompts for what to run. When a WinApp workspace has no launch configuration, a notification also offers to add one.
3. Pick a project, solution or build output folder. WinApp builds it if needed, launches it with identity and attaches the debugger.

## Run without debugging

| Command | What it does |
|---|---|
| **WinApp: Run Application** | Builds and runs a `.csproj`, `.sln`/`.slnx`, or build output folder as a loose-layout package, using the CLI's defaults. |
| **WinApp: Run Application With Options...** | Same, but prompts for the build configuration, architecture and the options below. |

| Option | What it does |
|---|---|
| **Clean application data** | Removes the package's LocalState and settings before deploying. |
| **Skip build** / **Skip restore** | Runs existing output, or builds without restoring. Projects only. |
| **Native AOT publish** | Runs the project's Native AOT publish. Needs `PublishAot=true`. Projects only. |
| **Launch and return immediately** | Doesn't wait for the app to exit. |
| **Register only, do not launch** | Registers the package without starting the app. |
| **Launch via execution alias** | Runs in the terminal with stdin/stdout, even for a windowed app. |
| **Unregister on exit** | Removes the development package when the app exits. |
| **Capture debug output** | Captures `OutputDebugString` and first-chance exceptions. No other debugger can attach while it's on. |
| **Download symbols for crash analysis** | Uses the Microsoft Symbol Server for richer native stacks. Turns on **Capture debug output**. |

For settings you want every time, use a `launch.json` configuration instead.

## How F5 works

1. WinApp reads `input` from `launch.json`. If it's not set, WinApp searches the workspace for projects and solutions, then build output folders, and asks you to pick.
2. For a project or solution, WinApp restores and builds it. A build output folder is launched as-is.
3. `winapp run` launches the app with identity, using `manifest` or the manifest the CLI finds.
4. A child debug session attaches with your debugger.

> **Point `input` at a project to get builds for free.** With a build output folder, rebuild yourself or add a `preLaunchTask`. Apps without a project file, such as Electron, Rust and CMake apps, always run this way.

```jsonc
// .vscode/launch.json
{
    "version": "0.2.0",
    "configurations": [
        {
            "type": "winapp",
            "request": "launch",
            "name": "WinApp: Launch and Attach",
            "input": "${workspaceFolder}/MyApp.csproj"
        }
    ]
}
```

To build before launching a folder, add a task to `.vscode/tasks.json` and reference it with `"preLaunchTask": "build"`. Any command works, such as `dotnet build`, `npm run build` or `cargo build`.

## Debuggers

| `debuggerType` | Language | Required extension |
|---|---|---|
| `coreclr` | C# / .NET | [C#](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csharp) |
| `cppvsdbg` | C / C++, and .NET Native AOT | [C/C++](https://marketplace.visualstudio.com/items?itemName=ms-vscode.cpptools) |
| `node` | Node.js / Electron | Built-in |

If the debugger extension isn't installed, WinApp offers to install it and continues the session. If `debuggerType` isn't set and none is installed, WinApp asks which one matches your app.

## Launch configuration

`input` is either a **project or solution** (project mode: restore, build, launch) or a **build output folder** (folder mode: launch only). Project-only properties are ignored in folder mode.

| Property | Default | Description |
|---|---|---|
| `input` | prompt | A `.csproj`, `.vcxproj`, `.sln`/`.slnx`, a folder containing one, or a build output folder. |
| `inputFolder` | | **Deprecated.** Use `input`. If both are set, `input` wins. |
| `project` | | *Project mode.* Which project to launch when `input` holds more than one. |
| `configuration` | `Debug` | *Project mode.* Build configuration. |
| `arch` | current process | *Project mode.* `x64`, `arm64` or `x86`. Ignored when `runtime` is set. |
| `framework` | | *Project mode.* Target framework for multi-targeted projects. |
| `runtime` | | *Project mode.* Windows runtime identifier, such as `win-x64`. Overrides `arch`. |
| `properties` | | *Project mode.* MSBuild properties as name/value pairs. |
| `noBuild` | `false` | *Project mode.* Run existing output without rebuilding. |
| `noRestore` | `false` | *Project mode.* Skip restore. No effect with `noBuild`. |
| `aot` | `false` | *Project mode.* Run the Native AOT publish. Uses `cppvsdbg`. |
| `clean` | `false` | Remove the package's app data before deploying. |
| `unregisterOnExit` | `false` | Remove the package registration when the app exits. |
| `withAlias` | `false` | Launch through the execution alias to inherit stdin/stdout. Can't combine with `withoutAlias`. |
| `withoutAlias` | `false` | Launch through AUMID activation, even for a console app. Can't combine with `withAlias`. |
| `executable` | auto | *Folder mode.* Which `.exe` to launch when the folder has several and the manifest uses `$targetnametoken$`. |
| `manifest` | auto | Path to the package manifest. The CLI never generates one. |
| `debuggerType` | auto | `coreclr`, `cppvsdbg` or `node`. |
| `workingDirectory` | workspace folder | Working directory for the app. |
| `args` | | Command-line arguments for the app. |
| `outputAppxDirectory` | `AppX` in the input folder | Where the loose-layout package is written. |

The CLI's `--detach`, `--no-launch`, `--debug-output` and `--symbols` aren't available in `launch.json`, because each leaves nothing for the debugger to attach to. Use **Run Application With Options...** for them.

## Debug from the first instruction

**WinApp: Create Debug Identity** registers a sparse package for an existing executable. Launch it with any debugger and it has identity from startup.

## Clean up

**WinApp: Unregister Package** removes a development package registered by Run, F5 or **Create Debug Identity**.

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| "Invalid `input`" notification on F5 | The path is missing, or the folder has no `.exe`. | Select **Open debug configuration** and correct `input`. |
| The debugger doesn't attach | The debugger extension isn't installed. | Install the extension from [Debuggers](#debuggers). |
| Code changes don't show up | `input` is a build output folder, which isn't rebuilt. | Point `input` at the project, or add a `preLaunchTask`. |
| Certificate trust error | The development certificate isn't installed or has expired. | See [Package and sign](packaging-and-signing.md#certificates). |
| "Access denied" errors | Package registration needs elevation. | Approve the UAC prompt, or run VS Code as Administrator. |

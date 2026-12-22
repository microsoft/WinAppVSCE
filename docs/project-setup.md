# Create and Set Up a Project

WinApp can scaffold a new WinUI 3 app, or set up an existing app of any framework with the Windows SDK and Windows App SDK. These commands wrap `winapp new`, `winapp init`, `winapp restore` and `winapp update`.

## Create a new WinUI app

Run **WinApp: Create WinUI App**. It works with no folder open.

1. WinApp loads the available WinUI templates, installing the template pack on first run. If a pack is already installed, you choose whether to use it or install the latest. Installing is a machine-wide change that affects all `dotnet new` tooling.
2. Pick a template, such as the blank app, the MVVM app or a class library.
3. Enter a name and pick a folder. The project is created in `<folder>/<name>`. If the folder already has files, you can create there anyway.
4. A notification names the new app and its full path.

This is the only WinApp command that needs the [.NET SDK](https://dotnet.microsoft.com/download) (8.0.100 or later). If it's missing or older, the command stops before prompting and links to the installer.

## Set up an existing project

Run **WinApp: Initialize Project** to add the Windows SDK and/or Windows App SDK to a project.

1. WinApp finds your project. If more than one is found, you pick which one (see [Workspaces and multi-project repos](workspace.md)). If none are found, it offers to initialize the workspace folder anyway.
2. Pick an SDK channel:

   | Channel | Use it for |
   |---|---|
   | `stable` | Released SDKs. The default. |
   | `preview` | Preview SDK releases. |
   | `experimental` | Experimental SDK releases. |
   | `none` | Projects that bring their own SDK bindings, such as Rust or Tauri. |

3. WinApp runs `winapp init` with defaults, which sets up the manifest, SDK packages and configuration.

Supported project types: .NET (WPF, WinForms, WinUI 3, Console), Electron, Tauri, Flutter, Rust and C++ (CMake).

## Keep packages current

| Command | What it does |
|---|---|
| **WinApp: Restore Packages** | Restores the project's packages and dependencies (`winapp restore`). |
| **WinApp: Update Packages** | Updates packages to the latest versions on the channel you pick: stable, preview or experimental (`winapp update`). |

## Windows SDK tools

| Command | What it does |
|---|---|
| **WinApp: Run SDK Tool** | Runs `makeappx`, `signtool`, `mt`, `makepri`, or another SDK tool by name, without finding SDK paths or opening a Developer Command Prompt. Arguments are passed without shell interpretation; double-quote values that contain spaces. |
| **WinApp: Get WinApp Path** | Shows where SDK components are installed: the local `.winapp` folder in the project, or the global shared cache. |

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| **Create WinUI App** stops with a .NET message | The .NET SDK is missing or older than 8.0.100. | Install the SDK from the link in the notification, then run the command again. |
| A command targets the wrong project | Several projects were found, or the wrong one was auto-selected. | Set `winapp.appDirectories` (see [Workspaces and multi-project repos](workspace.md)). |
| Commands are missing from the Command Palette | The workspace isn't trusted. | Trust the workspace (see [Workspace trust](workspace.md#workspace-trust)). |

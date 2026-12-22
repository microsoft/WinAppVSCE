# WinUI XAML IntelliSense

WinApp includes a XAML language service for WinUI 3 `.xaml` files. Beyond syntax highlighting, it understands your app's types, `x:Class`, `x:Bind` targets and `App.xaml` resources.

The language server starts when you open a `.xaml` file. It's a self-contained native executable, so the editor itself needs no .NET; the .NET SDK is only required for project-aware features.

## Features

| Feature | Description |
|---|---|
| **Completion** | Elements, properties, events, attached properties, enum and bool values, markup extensions and resource keys, from your app and its references. Custom controls reuse an existing prefix or get an `xmlns` added. |
| **Hover** | Type and member information for elements, properties and resources. |
| **Go to Definition** (F12) | Jumps to C# event handlers and `x:Bind` members, and to `x:Name` and resource-key declarations. SDK and NuGet types have no source; hover them instead. |
| **Diagnostics** | Syntax errors as you type, plus semantic checks against your types. |
| **Find All References / Rename** | For `x:Name` and resource keys. Rename declines ambiguous cases rather than making partial edits. |
| **Formatting** | Whole-document and selection formatting. |
| **Semantic colors** | Type-aware colorization on top of syntax highlighting. |
| **Code actions** (Ctrl+.) | Fix misspelled types, properties and values; import unresolved types; add namespaces; insert `x:DataType`; repair bindings, names and Setter properties; generate event handlers. |

## What your project gets

| Project | Support |
|---|---|
| **C# WinUI 3** | Everything above, with the .NET 10 SDK installed. The project must be an SDK-style `.csproj` targeting Windows, with `UseWinUI` and a `Microsoft.WindowsAppSDK` or `Microsoft.WindowsAppSDK.WinUI` package reference. |
| **C++/WinRT** | Formatting, folding, outline, close-tag completion, document links and syntax diagnostics. No completion, hover or F12 yet. |
| **Other XAML** (WPF, MAUI, unconfirmed projects) | Syntax-only editing. |

Full C++/WinRT support is planned. [Let us know](https://github.com/microsoft/WinAppVSCE/issues) if it matters to you.

## Loading and status

Features arrive in stages so editing stays responsive: formatting, folding, outline and syntax errors first, then SDK and package types, then your own types and semantic checks. The status bar shows **WinApp: XAML IntelliSense Ready** when loading finishes.

| Status | Meaning |
|---|---|
| **WinApp: .NET SDK Required for XAML IntelliSense** | Install the .NET 10 SDK from the link. WinApp never installs it for you. |
| **WinApp: WinUI 3 Required for XAML IntelliSense** | The project isn't a confirmed WinUI 3 project, so editing is syntax-only. |
| Restore or build needed | A notification offers to restore packages or build a reference. In a trusted workspace, packages are restored for you. |

Select the status item for details in the output channel. If the server can't start, XAML falls back to syntax highlighting and a notification names the cause.

Project-aware features cover XAML files inside an open workspace folder. Adding or removing a folder in a multi-root workspace restarts the server with the new folder list, so no manual restart is needed.

## Commands

| Command | What it does |
|---|---|
| **WinApp: Show XAML Language Server Status** | Shows whether the server is running, in syntax-only mode, or turned off in Settings. |
| **WinApp: Restart Language Server** | Restarts the server, for example after changing a setting. |

## Settings

| Setting | Default | Description |
|---|---|---|
| `winapp.xaml.intelliSense.enable` | `true` | Starts the language server for XAML files. Off keeps syntax highlighting. |
| `winapp.xaml.diagnostics.level` | `all` | `all`, `errorsOnly` or `off`. Applies immediately. |
| `winapp.xaml.formatting.provider` | `auto` | `auto` defers to C# Dev Kit's XAML formatter when it's installed and enabled. `winapp` always uses WinApp's formatter; `disabled` uses neither. Restart the server after changing it. |

## C# code-behind

For IntelliSense in `.xaml.cs` files, install [C# Dev Kit](https://marketplace.visualstudio.com/items?itemName=ms-dotnettools.csdevkit). Open the folder that holds the `.csproj`, then restore and build once and reload VS Code:

```powershell
dotnet restore path\to\App.csproj
dotnet build path\to\App.csproj -p:Platform=x64
```

If you see false `CS0103` errors for `InitializeComponent()` or `x:Name` fields, update C# Dev Kit; [the fix](https://github.com/microsoft/vscode-dotnettools/issues/2990) has shipped.

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| Only syntax highlighting works | The server is off, failed to start, or the project isn't WinUI 3. | Run **Show XAML Language Server Status** to see which. |
| Your own types aren't suggested | Packages aren't restored or a reference failed to build. | Accept the restore or build notification, or select the status item for details. |
| Two formatters compete | C# Dev Kit's XAML tools are also formatting. | Set `winapp.xaml.formatting.provider` and restart the server. |
| The server is off in this folder | The workspace isn't trusted. | Trust the workspace (see [Workspace trust](workspace.md#workspace-trust)). |

# Workspaces and Multi-Project Repos

WinApp works when your app isn't at the workspace root, such as in monorepos, multi-app repositories or nested project folders. This page explains how commands choose a project and how workspace trust affects the extension.

## How commands find your project

Project commands (**Initialize Project**, **Restore Packages**, **Update Packages**, **Generate Manifest**, **Update Manifest Assets**, **Add Manifest Execution Alias**, **Generate Certificate**, **Unregister Package** and **Get WinApp Path**) pick a project directory in this order:

1. **`winapp.appDirectories`**, if set. One entry is used directly; several show a picker.
2. **A project at the workspace root.** The command runs there without prompting.
3. **A workspace scan.**

   | Found | Behavior |
   |---|---|
   | One project | Selected automatically. |
   | Several projects | A picker lists them. The scan stops at 10 and the picker notes the list may be incomplete. |
   | None | The command runs in the workspace root, and the CLI reports if setup is needed. |

## Pin your app folders

To skip scanning, list your app folders, relative to the workspace root:

```jsonc
// .vscode/settings.json
{
  "winapp.appDirectories": [
    "apps/my-app",
    "apps/shell"
  ]
}
```

## Commands with their own pickers

Some commands don't use project detection:

- **Run Application**, **F5** and project-mode **Create MSIX Package or Bundle** search for runnable `.csproj` and `.sln` files. Run falls back to build output folders when no project is found.
- **Create Sparse Identity Manifest**, **Create Sparse Identity Package**, **Embed Identity into Executable**, **Sign File**, **Install Certificate** and **Certificate Info** act on the file you pick.

Every picker has **Browse…** for a target that wasn't listed. A build output folder you run or package needs a `Package.appxmanifest` or `AppxManifest.xml`; run **WinApp: Generate Manifest** if you don't have one.

## Workspace trust

In an untrusted workspace:

| Still available | Hidden or off |
|---|---|
| XAML syntax highlighting | All WinApp CLI commands |
| The AppxManifest Editor and manifest IntelliSense | The manifest editor's **Regenerate Assets** button |
| | The XAML language server |

Starting a WinApp debug session shows VS Code's trust prompt first.

## Settings

| Setting | Default | Description |
|---|---|---|
| `winapp.appDirectories` | none | Relative paths to app project folders. When set, commands target these instead of scanning. |

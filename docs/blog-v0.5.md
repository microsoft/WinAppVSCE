<!--
Editorial note (remove before publishing):
- Assumes #295 (WinUI DevTools) and #443 (XAML error severity) merge before release.
- #295 currently pins a CI build of the WinApp CLI. Confirm the bundled CLI is v0.9 at release.
- Re-check the requirements list against the final package.json.
- Demo media is in "Demo Videos\v0.5 VSCE" on OneDrive; each placeholder names its file.
-->

# Announcing WinUI DevTools in the WinApp VS Code Extension

![WinApp VS Code Extension v0.5, featuring WinUI DevTools in VS Code.](../images/blog-v0.5/header-v0.5.png)

From creating your first project to writing UI and debugging with package identity, the WinApp extension helps you build Windows apps right in VS Code. It combines language support for WinUI XAML and app manifests with tools to create, run, debug, inspect, package, and sign your app, bringing more of your everyday development workflow into the editor.

**Get it now:** Install the [WinApp extension from the VS Code Marketplace](https://marketplace.visualstudio.com/items?itemName=Microsoft-WinAppCLI.winapp).

We're excited to announce the release of v0.5. This release brings an experimental preview of WinUI DevTools into VS Code, so you can inspect and tweak your running app beside your code. It also adds MSIX bundles and project builds to packaging, introduces a sparse identity workflow for existing desktop apps, and makes XAML IntelliSense more accurate.

## WinUI DevTools in VS Code (Preview)

Your XAML tells you what your UI should look like. Your running app tells you what it actually looks like. When the two don't match, you need to see the live element tree, the values each property resolved to, and where those values came from.

With v0.5, pressing **F5** on a WinUI 3 app starts **WinUI DevTools** alongside it: a toolbar over the running app and a panel beside your code showing its live XAML tree. It uses the same DevTools engine as `winapp run --devtools` in the WinApp CLI and brings it into the editor. To learn more about DevTools in the WinApp CLI, read the [WinApp CLI v0.8 announcement](https://devblogs.microsoft.com/ifdef-windows/windows-app-development-cli-v0-8/).

**WinUI DevTools is an experimental preview.** Please [report issues](https://github.com/microsoft/WinAppVSCE/issues) to help shape the feature.

**[GIF PLACEHOLDER: 01-devtools-inspect.gif. Start Debugging on the sample app opens the DevTools panel beside the code; Pick element selects the Save project button and shows its properties.]**

#### Inspect your running app

- **Live visual tree:** Browse the app's element tree. Hover a row to highlight the element in the app, and filter by type, name, or on-screen text.
- **Pick element:** Click something in the running app to find it in the tree, then follow the link to the XAML file and line that declared it.
- **Properties:** See every resolved value, only what you authored, or expand a property to see every value competing for it and which one won.
- **Size and spacing:** View margin, padding, and size as a box model, and turn on layout adorners to draw them over the app.
- **Track keyboard focus:** Follow focus as you tab through the app to catch tab-order and accessibility bugs.

#### Try changes without rebuilding

Expand a property to edit it in place. Change a literal value, point it at a different `{ThemeResource}` or `{StaticResource}`, or switch it to a `{Binding}` whose path is checked against the DataContext as you type. Nothing changes in the app until you click **Apply**, and **Restore original** puts back what you replaced.

Edits change the running app only, not your XAML. Once you find the value you want, copy it into your markup to keep it.

**[GIF PLACEHOLDER: 02-devtools-edit.gif. The button's Background is switched from a ThemeResource to a purple literal and applied live, then the in-app toolbar switches the app to light theme.]**

#### Leave comments for your team or your agent

Select an element and click **Comment** to leave a review note on it, or comment directly from the in-app toolbar. Comments are saved in `.winapp/ui-comments.json` in your repository and follow the element's declaration as your source changes. An agent can read them with `winapp devtools comments list`, so you can point at a problem on screen and hand it off.

Run **WinApp: Open DevTools Comments** to review, resolve, or delete comments without running the app.

**[IMAGE PLACEHOLDER: 03-devtools-comments.webp. The Comments tab lists two open comments by file, with comment markers on the matching elements in the running app.]**

#### Getting started

Add a WinApp configuration to `.vscode/launch.json` and press **F5**. If your workspace doesn't have one, the extension offers to add it. Use the `devTools` property to choose `on`, `headless`, or `off`:

```json
{
    "type": "winapp",
    "request": "launch",
    "name": "WinApp: Launch with DevTools",
    "devTools": "on"
}
```

You don't need a debugger to use DevTools. Set `"noDebug": true`, or use **Run Without Debugging** (**Ctrl+F5**), to inspect the UI without installing a debugger extension. To inspect an app that's already running, use **WinApp: Attach DevTools to Running App**.

DevTools works with WinUI 3 apps, including [Microsoft.UI.Reactor](https://github.com/microsoft/microsoft-ui-reactor) apps, where the tree shows your components and hooks. Other app types still launch, without DevTools. Packaged apps also need **App execution aliases** enabled in Windows Settings. See the [WinUI DevTools guide](https://github.com/microsoft/WinAppVSCE/blob/main/docs/devtools.md) for the full tour.

## Package for every architecture

**WinApp: Create MSIX Package or Bundle** now supports both of the WinApp CLI's packaging modes.

- **Build and package a .NET project:** Choose a discovered `.csproj`, `.sln`, or `.slnx`. Pick one architecture (x64, arm64, or x86) to create an `.msix`, or several to create an `.msixbundle`. Use the Release default, choose Debug, or type a custom configuration.
- **Package existing build output:** Select one folder to create an `.msix`, or several to create an `.msixbundle`. This works for any app, not just .NET.

Signing choices match your source. In project mode, you can keep your project's signing settings, generate and install a development certificate, or produce unsigned output.

**[GIF PLACEHOLDER: 06-msix-bundle.gif. Create MSIX Package or Bundle builds the sample project for x64 and arm64 and produces WinAppSample_1.0.0.0_arm64_x64.msixbundle.]**

## Give an existing app package identity

Some Windows APIs, such as notifications and share targets, require your app to have package identity. With a sparse package, an existing desktop executable can get identity without restructuring how it's built or installed.

v0.5 adds three Command Palette commands for this workflow:

1. **WinApp: Create Sparse Identity Manifest:** Select your `.exe` to generate a sparse `appxmanifest.xml` and its assets.
2. **WinApp: Create Sparse Identity Package:** Build an identity-only `.msix` from that manifest, with **Reveal** and **Sign** actions when it's done.
3. **WinApp: Embed Identity into Executable:** Write the matching identity into your executable, or into a side-by-side `.manifest` file.

Your regular packaging flow is unchanged. Use these commands when you want identity without moving to a full MSIX package.

**[IMAGE PLACEHOLDER: 05-sparse-identity-commands.png. Command Palette filtered to "WinApp: identity" showing the sparse identity commands.]**

## More improvements in v0.5

### XAML IntelliSense

- **Typo Quick Fixes:** Press **Ctrl+.** on a misspelled property or value, such as `Txet` or `Ture`, to fix it.
- **Fewer false positives:** Diagnostics report only what the WinUI XAML compiler or runtime actually rejects.
- **New diagnostics:** More build-time and run-time problems, such as a resource without an `x:Key`, are caught as you type.
- **Error severity:** XAML problems that will fail your build are reported as errors rather than warnings.
- **Safer rename:** Renaming an element no longer changes which element an `ElementName` binding points to.

**[GIF PLACEHOLDER: 04-xaml-quick-fix.gif. Typing a TextBlock with Txet and Ture shows two diagnostics; Quick Fix changes them to Text and True.]**

### Restricted Mode

- **Untrusted workspaces:** Syntax highlighting, the manifest editor, and manifest IntelliSense work in Restricted Mode. WinApp commands appear once you trust the workspace.

### AppxManifest visual editor

- **Repeated elements:** Editing the second `<Task>` or `<uap:FileType>` no longer overwrites the first.
- **CDATA:** Text inside `<![CDATA[...]]>` keeps its wrapper when you edit it.
- **Multiple instances:** **Add Supports Multiple Instances** is hidden for packaged desktop apps, where it doesn't apply.

### Under the hood

- **WinApp CLI:** The bundled CLI is updated to v0.9.
- **Changelog:** The extension now ships with a changelog you can read in the Extensions view.

## Get started

The **WinApp VS Code extension** is available in public preview on the [Visual Studio Code Marketplace](https://marketplace.visualstudio.com/items?itemName=Microsoft-WinAppCLI.winapp).

**Install from VS Code:**

1. Open VS Code
2. Go to the Extensions view (`Ctrl+Shift+X`)
3. Search for **WinApp**
4. Click **Install**

Or from the command line:

```shell
code --install-extension Microsoft-WinAppCLI.winapp
```

**Requirements:**

- Windows 10 or later and Visual Studio Code 1.109.0 or later
- Windows x64 or ARM64 for XAML IntelliSense
- The .NET 10 SDK for WinUI app creation and full C# WinUI XAML IntelliSense
- For debugging, the debugger extension matching your app's language: C#, C/C++, or built-in Node.js

The WinApp CLI is bundled with the extension; no separate CLI installation is required.

## We want your feedback

This is still a **public preview**, and your feedback directly shapes what we build next.

- [File a bug](https://github.com/microsoft/WinAppVSCE/issues)
- [Open a feature request](https://github.com/microsoft/WinAppVSCE/issues)
- Browse [open extension issues](https://github.com/microsoft/WinAppVSCE/issues) to upvote and comment on what matters to you

Happy coding!

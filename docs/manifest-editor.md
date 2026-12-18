# AppxManifest Editor

The AppxManifest Editor is a form-based editor for `AppxManifest.xml` and `.appxmanifest` files. You edit identity, capabilities, applications and extensions in tabs instead of hand-editing XML, and your file's formatting and comments are preserved.

## Open the editor

- Run **WinApp: Open Manifest Editor** and pick a manifest from the workspace, or **Browse…** for another file.
- Or right-click a manifest and choose **Open With…** > **AppxManifest Editor**.
- From the text editor, click the preview icon in the editor title bar. From the visual editor, click **View XML** to switch back.

## Tabs

| Tab | What you can edit |
|---|---|
| **Identity** | Package name, publisher, version, processor architecture, phone identity and resource ID. |
| **Properties** | Display name, publisher display name, description and store logo. |
| **Dependencies** | Target device families, package and main package dependencies, driver constraints, OS package, host runtime and external dependencies. |
| **Resources** | BCP-47 languages, such as `en-us` or `fr-fr`. |
| **Capabilities** | General, restricted, device and custom capabilities, such as Internet Client, Run Full Trust or Microphone. |
| **Applications** | Executable, entry point, trust level, runtime behavior, visual elements (logos, splash screen, tiles) and extensions. |

## Features

| Feature | Description |
|---|---|
| **Validation** | Inline errors for required fields and formats: publisher DN, version, GUIDs, BCP-47 tags, hex colors and extension fields. |
| **Extensions** | Add or remove Protocol Activation, COM Server, Background Tasks, File Type Association, App Execution Alias, Startup Task, Share Target, App Service, Toast Notification Activation and MCP Server, from pre-filled templates. |
| **Regenerate Assets** | Generates every icon size from one source image. Hidden in untrusted workspaces. |
| **Reorderable lists** | Move dependencies and resources up or down to set their XML order. |
| **Format-preserving edits** | Only the changed XML is rewritten. Whitespace, comments and attribute order stay as they were. |
| **Live sync** | Edits in the text editor update the form in place, keeping your tab, expanded fields and scroll position. |
| **Parse errors** | While the XML is invalid, an overlay explains why. Editing resumes once the XML is valid. |

## Manifest commands

| Command | What it does |
|---|---|
| **WinApp: Generate Manifest** | Creates a `Package.appxmanifest` from a template: `packaged` for a full MSIX, or `sparse` for identity only. |
| **WinApp: Update Manifest Assets** | Generates all required app icons from one PNG, JPG, GIF or BMP image. |
| **WinApp: Add Manifest Execution Alias** | Adds an execution alias so the packaged app can be launched by name from a terminal. |

These commands use the project detection in [Workspaces and multi-project repos](workspace.md).

For schema-aware completion and validation while you edit the XML directly, see [AppxManifest IntelliSense](manifest-intellisense.md).

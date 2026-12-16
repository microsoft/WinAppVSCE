# AppxManifest IntelliSense

When you edit an `AppxManifest.xml` or `.appxmanifest` file as text, WinApp provides IntelliSense from the AppxManifest XSD schemas in the Windows SDK. Completions, hovers and validation follow the same definitions Windows uses.

It applies to files matching `**/[Aa]ppx[Mm]anifest.xml` and `**/*.appxmanifest`, and works in untrusted workspaces.

## Features

| Feature | Description |
|---|---|
| **Element completion** | Valid child elements for the current location, including elements from namespaces the manifest hasn't declared yet. Accepting one adds the `xmlns` declaration to `<Package>`. |
| **Attribute completion** | Valid attributes for the current element, with the same automatic `xmlns` declaration. |
| **Value completion** | Allowed values from the schema's enumerations. |
| **Hover** | Descriptions of elements and attributes from the schema. |
| **Diagnostics** | Errors for missing required attributes or elements, elements repeated beyond their schema limit or combined with an exclusive sibling, invalid values and pattern violations. Warnings for undeclared attributes. |
| **Go to Definition** | **F12** or **Ctrl+Click** jumps to the schema definition. |

To edit the manifest as a form instead, see [AppxManifest Editor](manifest-editor.md).

## Settings

| Setting | Default | Description |
|---|---|---|
| `winapp.manifest.intelliSense.enable` | `true` | Turns all manifest IntelliSense on or off. Other WinApp features keep working. |
| `winapp.manifest.diagnostics.level` | `warning` | `warning` shows all diagnostics, `error` shows only errors, and `off` turns validation off while keeping completion and hover. |
| `winapp.manifest.intelliSense.diagnostics.strictChildPlacement` | `false` | Reports known elements under an unexpected parent, even where the schema's substitution groups are only partly covered. |

```jsonc
// .vscode/settings.json
{
  "winapp.manifest.diagnostics.level": "error"
}
```

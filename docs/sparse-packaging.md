# Sparse Packaging

Sparse packaging gives package identity to an app that already ships as a plain desktop executable. There's no project restructuring, SDK install or deployment change: the app keeps running from its install folder, and a small identity package is registered alongside it.

Use it when you need identity-only Windows APIs (notifications, share targets, background tasks) in an existing app. For a quick identity while debugging, [Create Debug Identity](run-and-debug.md#debug-from-the-first-instruction) is simpler.

## Get started

Run these three commands in order:

| Step | Command | What it does |
|---|---|---|
| 1 | **WinApp: Create Sparse Identity Manifest** | Pick your executable. WinApp writes an identity-only `appxmanifest.xml` and placeholder `Assets/` to a `sparse/` folder beside the project. Name, publisher and version come from the executable's file version info. If a manifest is already there, WinApp asks before overwriting. |
| 2 | **WinApp: Create Sparse Identity Package** | Pick the `sparse/appxmanifest.xml`. WinApp produces a `.identity.msix` and can generate a development certificate to sign it. |
| 3 | **WinApp: Embed Identity into Executable** | Pick the same executable, or a side-by-side `.manifest`. WinApp records the package identity so Windows associates the running process with the package. |

To change the name, publisher or version, open the generated manifest in the [AppxManifest Editor](manifest-editor.md) before step 2.

> **Sign after embedding.** Embedding identity into an `.exe` rewrites the binary, which invalidates any existing signature. Choose a side-by-side `.manifest` target to leave the binary untouched.

## Sign and trust

Sign the `.identity.msix` with **WinApp: Sign File**, or let step 2 generate a certificate. Trust that certificate with **WinApp: Install Certificate**, which handles the administrator prompt. See [Package and sign](packaging-and-signing.md#certificates).

## Register for local testing

The package must be registered against the folder that holds your executable, so the completion notification offers **Reveal** and **Sign** but not **Install**. Copy the assets beside the executable, then register:

```powershell
Copy-Item .\sparse\Assets -Destination .\bin\Release\Assets -Recurse -Force
Add-AppxPackage -Path .\MyApp.identity.msix `
  -ExternalLocation (Resolve-Path .\bin\Release)
```

Production installers do the same: copy the app, assets and identity package, then register with the external location.

To unregister:

```powershell
Get-AppxPackage -Name <manifest Identity Name> | Remove-AppxPackage
```

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| `Add-AppxPackage` fails with a trust error | The identity package's certificate isn't trusted. | Run **WinApp: Install Certificate** with the signing certificate. |
| `Add-AppxPackage` can't find assets | `Assets\` isn't beside the executable in the external location. | Copy `sparse\Assets` into the executable's folder. |
| The app runs without identity | Identity wasn't embedded, or the package was registered against a different folder. | Rerun step 3, and pass the executable's folder to `-ExternalLocation`. |
| Signature errors after embedding | The executable was signed before step 3. | Sign it again after embedding. |

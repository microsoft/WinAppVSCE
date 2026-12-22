# Package and Sign

WinApp builds MSIX packages and bundles, signs them, and manages the development certificates you need to install them locally. These commands wrap `winapp pack`, `winapp sign` and `winapp cert`.

## Create a package

Run **WinApp: Create MSIX Package or Bundle** and choose what to package:

| Source | Steps |
|---|---|
| **Project** | Pick a `.csproj` (or a solution, then a project), one or more architectures, and a build configuration (Release by default). |
| **Build output** | Pick one or more folders that already contain your built app and a manifest. |

Then choose how to sign and whether to bundle the Windows App SDK runtime (self-contained):

| Signing | Description |
|---|---|
| **Use project signing settings** | *Projects only, recommended.* Honors the certificate and signing properties in the project. |
| **Generate and install a development certificate** | Creates and trusts a local development certificate, then signs the package. |
| **Create an unsigned package** | *Recommended for build output.* For Store submission or an external signing pipeline. |

One target produces an `.msix`. Two or more architectures or folders produce an `.msixbundle`. When it finishes, a notification names the package and offers:

| Action | What it does |
|---|---|
| **Reveal in Explorer** | Opens the folder that holds the package. |
| **Sign** | Opens **Sign File** with the package selected. |
| **Install** | Runs `Add-AppxPackage` in a terminal. The package must be signed with a trusted certificate. |

## Sign a file

**WinApp: Sign File** signs an `.msix`, `.appx`, `.exe` or `.dll`. Pick the file from the workspace (or **Browse…**), then pick a `.pfx` certificate.

## Certificates

| Command | What it does |
|---|---|
| **WinApp: Generate Certificate** | Creates a development certificate, optionally installing it too. The publisher comes from the project's manifest; without one, you enter it, and it must match the manifest's `Identity/@Publisher`. If a certificate already exists, you choose to overwrite or reuse it. |
| **WinApp: Install Certificate** | Trusts an existing `.pfx` or `.cer` in the machine store. |
| **WinApp: Certificate Info** | Shows a certificate's subject, thumbprint and expiry, to check it matches your manifest. The password is never written to the terminal. |

Installing a certificate needs administrator rights. When VS Code isn't elevated, WinApp asks through a UAC prompt.

## Identity-only packages

**WinApp: Create Sparse Identity Package** packages a sparse manifest into an identity-only `.identity.msix`. It offers **Reveal** and **Sign** but not **Install**, because registration needs the app's install location. See [Sparse packaging](sparse-packaging.md).

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| **Install** fails with a trust error | The package is unsigned, or its certificate isn't trusted. | Sign it, then run **Install Certificate** with the same certificate. |
| Signing fails with a publisher mismatch | The certificate subject doesn't match the manifest's `Identity/@Publisher`. | Check with **Certificate Info**, then regenerate with the right publisher. |
| Packaging a folder fails | The folder has no `Package.appxmanifest` or `AppxManifest.xml`. | Run **WinApp: Generate Manifest**. |
| Packaging fails with no detail | The CLI reported an error. | Open the **WinApp** output channel. |

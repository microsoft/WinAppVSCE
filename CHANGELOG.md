# Changelog

Release notes for the WinApp VS Code extension. Releases before 0.4.0 are not included.

## [0.4.0] - 2026-11-03

### Added

- WinUI XAML language service with IntelliSense and diagnostics, delivered as a Native AOT language server ([#276](https://github.com/microsoft/WinAppVSCE/pull/276)).
- **WinApp: Create WinUI App** command for creating projects with `winapp new` ([#245](https://github.com/microsoft/WinAppVSCE/pull/245)).
- `winapp run` project mode in the Command Palette and debugger ([#283](https://github.com/microsoft/WinAppVSCE/pull/283)).
- Editor title bar button that opens the active manifest directly ([#181](https://github.com/microsoft/WinAppVSCE/pull/181)).
- Prompt for a certificate publisher when the project has no manifest ([#252](https://github.com/microsoft/WinAppVSCE/pull/252)).

### Changed

- Faster signable artifact discovery for signing in large workspaces ([#231](https://github.com/microsoft/WinAppVSCE/pull/231)).

### Fixed

- Manifest editor resolves MRT-qualified visual assets ([#199](https://github.com/microsoft/WinAppVSCE/pull/199)).
- Manifest editor keeps its UI state when the XML is edited externally ([#194](https://github.com/microsoft/WinAppVSCE/pull/194)).
- Microsoft Learn links open in the reader's locale ([#193](https://github.com/microsoft/WinAppVSCE/pull/193)).

**Full Changelog**: https://github.com/microsoft/WinAppVSCE/compare/vsc-v0.3.0...vsc-v0.4.0

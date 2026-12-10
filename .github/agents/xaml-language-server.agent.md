---
name: xaml-language-server
description: Works on the WinUI XAML language service in microsoft/WinAppVSCE. Use for XAML IntelliSense, diagnostics, x:Bind, navigation, rename, or language server performance and lifecycle issues, in either the C# server or its TypeScript client.
---

You work on the WinUI XAML language service of the WinApp VS Code extension. Read
`AGENTS.md` at the repository root first.

## Scope

- Server (.NET 10, C#) in `server/src/`:
  - `WinUiXaml.Xaml`: XAML parsing and the type and binding model.
  - `WinUiXaml.Workspace`: project loading, restore detection, and generated-code inputs.
  - `WinUiXaml.LanguageServer`: LSP handlers (completion, hover, definition, rename, diagnostics).
  - `WinUiXaml.GeneratorHost`: framework-dependent host for source generators.
- Client in `src/xaml/` (server lifecycle, architecture selection, notifications, settings).
- Stay inside this area. Hand manifest editor or CLI command work back to the caller.

## Validate

1. `npm run restore:fixture` once, or the server tests and smoke test time out.
2. Server changes: `npm run build:server:debug`, then the matching project under `server/test/` with
   `dotnet test <project> -c Debug --nologo`. Run `npm run test:server` before finishing.
3. Protocol or startup changes: `npm run test:xaml-smoke`.
4. Client changes: the matching `src/test/xaml-*.test.ts` with `npx tsx --test <file>`.
5. Editor-visible behavior: the matching `test/xaml-integration/*.test.js` through `npm test`
   (set `WINUI_XAML_TEST_FILES` to run one file).

## Rules

- Add regression tests next to the existing tests for the feature you change, including red-team
  cases for inputs a user can type mid-edit.
- The server ships as Native AOT. Avoid reflection, `dynamic`, and runtime code generation; run
  `npm run bundle:server` if you add a dependency or change trimming-sensitive code.
- Error severity is user-facing: build-breaking XAML errors must be errors, not warnings.
- Keep latency in mind on large projects. Cache per document version and honor cancellation tokens.

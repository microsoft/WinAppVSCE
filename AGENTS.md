# Agent guide for WinAppVSCE

The WinApp VS Code extension (`Microsoft-WinAppCLI.winapp`). It wraps the
[WinApp CLI](https://github.com/microsoft/winappcli) in Command Palette commands and a
`winapp` debugger, adds an AppxManifest visual editor and IntelliSense, and ships a
Native AOT WinUI XAML language server. Development and tests run on Windows.

## Layout

| Path | What lives there |
|---|---|
| `src/` | Extension (TypeScript). `extension.ts` registers commands; `run-*`, `pack-*`, `sign-*`, `cert-*` wrap CLI commands |
| `src/manifest-editor/`, `src/manifest-intellisense/`, `src/manifest-schema/` | AppxManifest custom editor (webview) and XSD-driven IntelliSense |
| `src/xaml/` | Language client for the XAML server |
| `src/test/*.test.ts` | Unit tests (`node:test` via tsx; `project-detection` runs under mocha) |
| `src/test/e2e/` | Playwright E2E tests that launch VS Code |
| `server/src/` | XAML language server (.NET 10, C#) |
| `server/test/` | xUnit server tests and the LSP smoke test |
| `test/xaml-integration/` | XAML integration tests run in VS Code by `npm test` |
| `test/fixtures/xaml/fixture/` | WinUI project the XAML tests open |
| `scripts/` | Build, packaging, release, and CI helpers; `scripts/test/` holds their tests |
| `cli-version.json` | WinApp CLI release bundled into the extension |

## Build and test

| Task | Command |
|---|---|
| Full local build (downloads CLI, lints, unit tests) | `.\scripts\build-vsce.ps1` |
| Compile extension | `npm run compile` |
| Lint | `npm run lint` |
| Unit tests | `npm run test:unit` |
| Server build / tests | `npm run build:server:debug` / `npm run test:server` |
| LSP smoke test | `npm run test:xaml-smoke` |
| XAML integration tests | `npm test` |
| E2E tests | `npm run test:e2e` |
| Download the pinned CLI to `bin/` | `npm run download-cli` |
| Copy manifest XSDs to `schemas/` | `npm run sync-schemas` |

Run the smallest command that covers your change. If disk space matters, run `npm run clean`
when you are done. It deletes `bin/`, `out/`, `dist/`, and the language server's `bin/` and `obj/`,
but keeps `artifacts/`. Pass `-Clean` to `build-vsce.ps1` to do the same after packaging, keeping `bin/`.

## Gotchas

- Run `npm run restore:fixture` before server tests or the smoke test, or they time out with "restore required".
- `*-cli-contract.test.ts` read the CLI in `bin/` and skip when it is absent. Download it to really run them.
- `test:unit` lists every test file by hand. Add new test files to it; `scripts/check-test-registration.mjs` fails otherwise.
- Manifest editor webview JS is built from TS template literals, so regex escapes must be doubled (`\\d`).
- Every command title, setting, and `launch.json` field must appear in `README.md`; `package-contributions.test.ts` enforces it.
- Don't edit `CHANGELOG.md` on `main`. It is generated from PR titles and labels at release time.
- Never pass `--source` or `--registry` to NuGet or npm; use the configured feeds.

## Conventions

- Keep changes surgical and add focused tests for new behavior in existing test files.
- Fill in `.github/PULL_REQUEST_TEMPLATE.md` for PRs. Labels drive the changelog
  (`bug`, `enhancement`, `documentation`, `breaking-change`, `build`, `skip-changelog`).
- Area labels: `manifest-editor`, `debugger`, `command-palette`, `intellisense`,
  `xaml-language-server`, `performance`, `security`, `testing`.

## Agent tooling

Skills live in `.github/skills/` and custom agents in `.github/agents/`.

| Skill | Use it to |
|---|---|
| `pr-review` / `spec-review` | Review a PR or a design |
| `pr-lifecycle` | Take a PR through readiness |
| `release` | Cut an extension release |
| `vsce-testing` | Drive the extension live in VS Code |
| `issue-triage` | Label, deduplicate, and request info on new issues |
| `bug-repro` | Reproduce a bug issue live and report evidence |
| `bug-bash` | Write a bug bash doc that has an agent test a feature and report prioritized bugs |
| `ci-triage` | Diagnose and fix a failed CI run |
| `cli-bump` | Move to a new WinApp CLI release |

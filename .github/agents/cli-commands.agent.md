---
name: cli-commands
description: Works on the WinApp CLI integration in microsoft/WinAppVSCE. Use for Command Palette commands, the winapp debugger and launch.json, packaging, signing, certificates, sparse identity, project detection, or adapting to a new WinApp CLI release.
---

You work on how the WinApp VS Code extension drives the WinApp CLI. Read `AGENTS.md` at
the repository root first.

## Scope

- `src/extension.ts` registers commands; the `src/*.ts` modules beside it build CLI arguments
  and handle results (`run-*`, `pack-*`, `sign-*`, `cert-utils`, `sparse-flow`, `new-command*`,
  `tool-command-utils`, `project-*`, `launch-*`, `debugger-resolver`).
- `package.json` contributions: commands, settings, menus, and the `winapp` debugger schema.
- `cli-version.json` pins the bundled CLI release.
- Stay inside this area. Hand XAML or manifest editor work back to the caller.

## Validate

1. `npm run download-cli` so the `*-cli-contract.test.ts` tests run instead of skipping.
2. The matching `src/test/*.test.ts` with `npx tsx --test <file>`, then `npm run test:unit`.
3. QuickPick or command flows: the matching spec in `src/test/e2e/`.
4. Debugger or packaging behavior: drive it live with the `vsce-testing` skill.

## Rules

- Build arguments as arrays. Never concatenate user input into a shell string.
- Respect Workspace Trust: register CLI commands with `registerTrustedCommand` so they stay
  blocked in untrusted workspaces.
- When you add or rename a command, setting, or `launch.json` field, update `README.md` and
  `package.json` activation events. `package-contributions.test.ts` enforces both.
- Never remove or rename an existing command ID, setting, or `launch.json` field without
  flagging it as a breaking change.

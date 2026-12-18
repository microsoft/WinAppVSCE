---
name: cli-bump
description: Move microsoft/WinAppVSCE to a new WinApp CLI release. Activate for "bump the CLI", "update to winapp CLI v0.9.0", "adopt the new CLI release", or an automated "Bump WinApp CLI" issue. Updates cli-version.json, reads the CLI release notes, runs the contract and unit tests, adapts the extension to changed flags or output, and surfaces new CLI features worth exposing. Pushes only with explicit confirmation.
infer: true
---

# WinApp CLI bump

When a new stable CLI ships, `cli-version-bump.yml` pushes an `automation/winapp-cli-<tag>`
branch and opens an issue with the test results. Use this skill to fix that branch when its
tests fail, or to bump the CLI by hand.

## Authority

- Editing the branch and running tests locally are allowed.
- **Ask first** before pushing, opening a PR, or moving to a prerelease CLI.
- **Never** delete or weaken a contract test to make a bump pass.

## Steps

1. Pick the release: the bump PR's tag, the one the user named, or the latest stable:
   `gh release view -R microsoft/winappcli --json tagName,body`.
2. Read the release notes from the pinned tag (`cli-version.json`) up to the new tag. List
   changes to commands the extension calls: renamed or removed flags, new required
   arguments, changed `--json` output, and new commands or flags.
3. Set `releaseTag` in `cli-version.json` (replacing a `ciBuild` pin, if there is one), then:

   ```powershell
   npm run download-cli
   npm run sync-schemas
   npm run compile
   npm run check-devtools-schema
   npm run test:unit
   ```

   The `*-cli-contract.test.ts` tests compare the extension's flags with the CLI's
   `--cli-schema`. Fix the extension (argument builders such as `pack-args.ts` and
   `run-options.ts`, and result parsers) rather than the contract. If
   `check-devtools-schema` reports that the CLI's DevTools protocol changed, follow the
   `devtools-cli-sync` skill to adapt the DevTools panel and re-pin
   `schemas/devtools/winapp-devtools-schema.json`.
4. For changes to `run`, `pack`, `sign`, or `new`, also run the matching E2E spec in
   `src/test/e2e/` or drive it with the `vsce-testing` skill.
5. Report: what changed in the CLI, what you adapted, test results, and new CLI features the
   extension could expose (as follow-up suggestions, not part of this change).

## Rules

- Keep the bump PR to the version change and the adaptations it needs.
- A new user-visible command or setting also needs README docs; `package-contributions.test.ts` enforces it.
- Mark flags you wired up as `used` in `cli-surface.json`, then run `npm run cli-surface -- update` so the weekly surface watch stops reporting the reviewed items.

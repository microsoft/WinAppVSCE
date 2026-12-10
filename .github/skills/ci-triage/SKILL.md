---
name: ci-triage
description: Diagnose and fix a failed CI run in microsoft/WinAppVSCE. Activate for "why did CI fail", "fix CI", "the build is red", "triage this failed run", or a link to a failed Actions run. Reads the failed jobs and logs, classifies the failure, reproduces it locally with the smallest command, and fixes it on the PR branch. Pushes only with explicit confirmation. Never re-runs, cancels, or skips checks to make CI green.
infer: true
---

# CI triage

`ci-failure-summary.yml` comments on PRs with the failed steps and error lines. This skill
takes it from there.

## Authority

- Reading runs, logs, and the PR, and running commands locally are allowed.
- **Ask first** before pushing a fix or re-running a job you believe is flaky.
- **Never** disable, skip, or loosen a test or check to make CI pass, and never edit the
  workflow to hide a failure. If a test is wrong, explain why and fix the test with evidence.

## Steps

1. Find the run: from the PR (`gh pr checks <n>`), a link, or the latest failure:

   ```powershell
   gh run list -R microsoft/WinAppVSCE -w "Build and Test" -s failure -L 5
   gh run view <run-id> -R microsoft/WinAppVSCE --log-failed
   ```

2. Classify the failure:
   - **Code**: compile, lint, or a test that fails because of the change.
   - **Environment**: CLI download, NuGet or npm restore, VS Code download, runner image.
   - **Flaky**: passes on re-run with the same SHA, or the failure has no link to the change.
   - **Main is broken**: the same step fails on the latest `main` run.
3. Map the failed step in `.github/workflows/build.yml` to its local command (most are
   `npm run <script>`; see `AGENTS.md`) and reproduce with the smallest one. For one unit
   test file use `npx tsx --test <file>`; for one E2E spec use `npm run test:e2e -- <spec>`.
4. Fix code failures on the PR branch with a focused change and rerun the local command.
   For environment or flaky failures, report the evidence and propose a re-run instead.
5. Report: the cause, the evidence (log excerpt and local result), the fix or the proposed
   action, and anything still unverified.

## Gotchas

- The live build-and-launch E2E step is `continue-on-error`; its failure doesn't fail CI.
- `test:unit` fails first if a test file isn't registered in it.
- Server tests and the LSP smoke test need `npm run restore:fixture`.
- `Upload VSIX artifact` failing with "No files were found" means an earlier step failed
  before packaging. Look above it.

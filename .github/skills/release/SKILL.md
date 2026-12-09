---
name: release
description: Cut a WinApp VS Code extension release in microsoft/WinAppVSCE. Activate for "start a release", "cut a release", "release the extension", "prepare release notes", "draft the changelog for the release", "update main after the release", or "check release status". Confirms the version, prepares the local release branch with generated notes, curates them into customer-facing notes, and opens the follow-up PR to main. Pushes the release branch only with explicit confirmation. Never merges PRs or re-queues the pipeline.
infer: true
---

# Release

Use this for releasing this repository's VS Code extension.
[`docs/RELEASE.md`](../../../docs/RELEASE.md) is the canonical runbook: read it before
acting and don't restate it to the user. This skill adds how an agent drives it.

## Authority

- Reading Marketplace, branch, tag, and PR state, running `start-vsc-release.ps1 -DryRun`,
  and editing notes on the local release branch are allowed when the user asks for a release.
- **Ask first** before anything visible outside this machine: running
  `start-vsc-release.ps1` without `-DryRun` (it may push the previous release's tag),
  `git push` of the release branch (it starts signing and Marketplace publishing), and
  `update-main-after-vsc-release.ps1` (it pushes a branch and opens a PR).
- **Never** merge the version-bump PR, re-queue or cancel the release pipeline, delete
  `vsc-rel/v*` branches or `vsc-v*` tags, or edit `CHANGELOG.md` on `main` directly.
  Hand those to a human.

## 1. Confirm the version

1. Find the last published version and the version on `main`:

   ```powershell
   git fetch origin --tags
   npx --yes @vscode/vsce show Microsoft-WinAppCLI.winapp --json | ConvertFrom-Json | ForEach-Object { $_.versions[0].version }
   git show origin/main:package.json | ConvertFrom-Json | ForEach-Object version
   git ls-remote --heads origin "vsc-rel/v*"
   ```

2. The newest dated entry in `CHANGELOG.md` must match the published version. If it
   doesn't, stop: a previous release never published (see the runbook).
3. `package.json` on `main` only holds the next **patch** version. For a minor or major
   release, compute it from the published version (`0.4.0` gives `0.5.0` or `1.0.0`) and
   pass it as `-Version`.
4. Confirm the version with the user in one `ask_user` form, showing the published
   version, the `main` version, and whether `-Version` is needed. Don't continue until
   they confirm.

## 2. Prepare the release branch

1. Make sure the checkout is on `main`, clean, and up to date (`git pull --ff-only`).
   In a worktree session, run this from the main checkout only if the user asks.
2. Run `.\scripts\start-vsc-release.ps1 -DryRun` (plus `-Version <VERSION>` if needed) and
   show the user the plan and generated notes. If the plan includes tagging the previous
   release, say so: that tag push is the only thing the real run pushes.
3. Only after the user confirms, run it again without `-DryRun` and with
   `-SkipConfirmation` (the user just confirmed the same plan; the shell can't answer
   y/N prompts). It leaves you on the local `vsc-rel/v<VERSION>` branch with the
   generated entry committed. Nothing else is pushed.

If the script fails, follow the cleanup it prints and the runbook.

## 3. Curate the notes

Rewrite the new entry in `CHANGELOG.md` following the runbook's curation rules:

- Group under `### Added`, `### Changed`, `### Fixed` (and `### Breaking Changes` when
  something users rely on changes, with what to do instead).
- One line per change in plain, user-facing language: what users can now do or what no
  longer goes wrong. Keep the absolute PR link. Read the PR (`gh pr view <n>`) when the
  title is unclear.
- Drop dependency bumps, version bumps, CI, pipeline, test, docs-only, and repository
  tooling changes. Sort anything under "Other Changes".
- Keep the heading `## [<VERSION>] - <YYYY-MM-DD>` exactly as generated.

Then validate, commit, and show the user the final entry:

```powershell
npm run changelog:validate -- --version <VERSION>
git commit -am "Curate <VERSION> release notes"
git --no-pager show --stat HEAD
```

## 4. Push the release branch

These notes ship to the Marketplace and can't be changed without another release.
Ask the user to approve the exact entry. Only then run:

```powershell
git push -u origin vsc-rel/v<VERSION>
```

The push starts the Azure release pipeline. Ask the user for the run link if they want
status; don't re-queue it.

## 5. Update main

Ask before running, then:

```powershell
git checkout main
.\scripts\update-main-after-vsc-release.ps1 -Version <VERSION> -SkipConfirmation
```

Report the PR link. A human reviews and merges it.

## 6. Check status

Report what's done and what's pending:

```powershell
npx --yes @vscode/vsce show Microsoft-WinAppCLI.winapp --json | ConvertFrom-Json | ForEach-Object { $_.versions[0].version }
git ls-remote --heads origin vsc-rel/v<VERSION>
gh pr list --repo microsoft/WinAppVSCE --head bump/vsc-v<NEXT_VERSION> --state all
```

The release is done when the Marketplace serves `<VERSION>` and the bump PR is merged.
If publishing failed, the fix is to rerun the pipeline for the same branch, not to start
a new version (see the runbook).

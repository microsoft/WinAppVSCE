# Release checklist — WinApp VS Code extension

This checklist tracks decisions and prerequisites for cutting a release, so recurring release-time
concerns are documented and accepted rather than left as inline TODOs in the pipeline.

## Release steps

Agents follow these steps through the [release skill](../.github/skills/release/SKILL.md).

1. **Check the last published version.** Run `npx vsce show Microsoft-WinAppCLI.winapp --json` and
   confirm it matches the newest version entry in `CHANGELOG.md`.
2. **Prepare the release branch:** from an authenticated, clean `main`, run
   `.\scripts\start-vsc-release.ps1` (add `-Version Major.Minor.Patch` to override, or `-DryRun`
   to preview). It creates the local `vsc-rel/v<version>` branch and commits a `CHANGELOG.md`
   entry generated from PRs merged since the last published release. The branch is not pushed.
3. **Curate the entry into customer-facing notes** (see below), check it with
   `npm run changelog:validate -- --version <version>`, and commit. To regenerate from scratch,
   return to `main`, delete the local branch, and rerun the script.
4. **Push the release branch:** `git push -u origin vsc-rel/v<version>`. This starts the release
   pipeline. Packaging verifies the changelog ships in the VSIX.
5. **Update main:** run `.\scripts\update-main-after-vsc-release.ps1` (with the same `-Version`, if
   any). It copies the pushed `CHANGELOG.md` and bumps the patch version in a PR to main, labeled
   `skip-changelog`. Review and merge it.

If publishing fails, fix and rerun the pipeline for the same release branch. Do not start a new
version: the next release treats the newest `CHANGELOG.md` entry as published.

Pipeline runs may select a specific `CliReleaseTag`; leaving it empty uses the build pinned in
`cli-version.json`. Production publishing requires `DoEsrp=true`, while `SkipPublish=true`
produces artifacts without publishing.

## Changelog

`CHANGELOG.md` ships with the extension and supplies the standard VS Code changelog view. It only
holds published releases, starting at 0.4.0, and changes only through the release steps above.
Contributors do not edit it.

### Generating the release entry

`start-vsc-release.ps1` generates notes from PRs merged since the previous release. It uses GitHub's
release notes API with the categories and exclusions in `.github/release.yml`. The previous release
is the newest `CHANGELOG.md` entry, identified by the tag `vsc-v<version>`. If that tag is missing,
the script creates it at the head of `vsc-rel/v<version>` and pushes it with your Git credentials;
this tag is the only thing the script pushes. Release branches may carry release-only commits, so
the tag only needs history shared with `main`, not ancestry. Notes are generated before the
`-Version` commit, because GitHub can only resolve commits that are already on origin.

To preview the generated entry without creating anything, run
`.\scripts\start-vsc-release.ps1 -DryRun`.

### Category labels

Generated notes are grouped by PR labels. `.github/workflows/label-prs.yml` applies them without
manual work:

- Labels from issues the PR closes (`Fixes #123`) are copied: `bug`, `enhancement`,
  `documentation`, and `breaking-change`. Issue templates apply the first three when issues are
  filed; an unlabeled issue falls back to its template title prefix (`[Bug]`, `[Feature]`,
  `[Docs]`).
- `.github/labeler.yml` labels `documentation` or `build` when every changed file is docs or
  repository tooling.
- The pr-lifecycle skill labels agent-created PRs when neither rule applies, and the PR opened by
  `update-main-after-vsc-release.ps1` is labeled `skip-changelog`.

Unlabeled PRs land under "Other Changes" and are sorted during curation. Add `skip-changelog` to
omit a PR.

### Curating the entry

- Group under `### Added`, `### Changed`, and `### Fixed` (plus `### Breaking Changes` if needed).
- Rewrite PR titles as short user-facing descriptions, keeping the absolute PR links.
- Drop dependency bumps, version bumps, CI, pipeline, test, docs-only, and repository tooling
  changes.

Stable packaging requires dated, nonempty notes for the exact version. Development packaging
includes the committed changelog without a new version entry or GitHub authentication. Packaging
checks the VSIX contents and changelog asset before signing; never edit a signed VSIX.

## Azure Artifacts feeds

Both release build jobs use `.pipelines/templates/nuget-feed.yml` before restoring packages.
References use a repository-rooted path with `@self` so the external 1ES template resolves
them from this repository rather than its own.
Following the WinApp CLI Azure pipelines, it installs `.pipelines/release-nuget.config` at
repository and agent-user scope, clears inherited sources, and authenticates with
`NuGetAuthenticate@1`. Only the `pde-oss_Internal` Azure Artifacts feed is enabled.
User scope also covers temporary test projects outside the checkout. This setup runs only
on release agents; local builds keep using the machine's configured feeds.

Server tests pin xUnit to `2.3.1`, the highest currently approved version. Keep the exact
version constraint until a newer version is approved and available through the release feed.
Workspace test collections run serially to avoid integration-suite hangs with this runner;
individual tests still exercise concurrent operations where required.

## Server signing

The ESRP task uses newline-separated minimatch patterns to sign the native server executables
and managed generator host. Comma-separated patterns match neither file type. Keep the
independent signature verification step enabled so unmatched or unsigned binaries block release;
third-party DLLs retain their publisher signatures and are verified too.

## WinApp CLI bundle

The release pipeline calls `scripts/download-cli.ps1` with its artifact staging directory as
`-DestinationPath`. For local development, omitting `-DestinationPath` keeps the existing behavior
of installing the x64 and arm64 binaries under `bin`.

An explicit `-Tag` takes precedence over `WINAPP_CLI_RELEASE_TAG`; when neither is set, the script
downloads the source pinned in `cli-version.json`. This preview pins a successful upstream `main`
CI artifact by run, commit, artifact ID, and archive SHA256. Downloading requires PowerShell 7.4+
and an authenticated GitHub account or token with access to that upstream Actions artifact.

CI artifacts expire (this one on 2027-03-10). Replace this pin with a supported release containing
external-inspector routing before production publication: the release pipeline refuses to publish
while `cli-version.json` pins a CI build, unless `CliReleaseTag` names a release. The weekly
`cli-version-bump` workflow proposes that release once a stable CLI newer than the CI build's
version (`ciBuild.version`) ships. An expired or inaccessible artifact fails explicitly;
the downloader never substitutes a different build. Use `-Tag latest` only for deliberate testing.

Schema sync reports success only after every required XSD is copied. If `winapp restore`
returns nonzero, its diagnostics are logged as warnings; sync can still succeed when all
required schemas are available. Missing packages or XSDs remain fatal.

## Packaged extension E2E tests

Install the VSIX using the downloaded VS Code's `bin\code.cmd`, not its GUI executable.
The CLI reports installation diagnostics and an exit code. Keep `VSCODE_PATH` pointing
to `Code.exe` and use the same isolated extensions directory for installation and E2E tests.

## Release checks

- [ ] Curate the generated entry on the release branch before pushing, then merge the PR opened
      by `update-main-after-vsc-release.ps1`.
- [ ] Run `npm run test:unit` and `npm test`.
- [ ] Confirm `cli-version.json` names the intended CLI build and use a release pin for production.
- [ ] Run `.\scripts\download-cli.ps1` and confirm both `bin/win-x64/winapp.exe` and
      `bin/win-arm64/winapp.exe` are present.
- [ ] On the release branch, run `.\scripts\package-vsc.ps1 -Stable` and confirm the VSIX is
      created in `artifacts`. Stable packaging needs the release's changelog entry.
- [ ] Leave `CliReleaseTag` empty to use `cli-version.json`, or set it only for an intentional
      release-candidate validation override.
- [ ] Use `SkipPublish=true` when validating release artifacts without publishing them.
- [ ] Install the packaged VSIX and confirm its extension details show the reviewed changelog.

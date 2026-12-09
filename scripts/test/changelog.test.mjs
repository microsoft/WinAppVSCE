import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { cpSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, join, resolve } from "node:path";
import test from "node:test";
import { formatGeneratedNotes, generateNotes, prepareChangelog, validateChangelog } from "../changelog.mjs";

const base = "# Changelog\n\nRelease notes.\n\n## [0.4.0] - 2026-11-03\n\n### Fixed\n\n- Previous fix.\n";
const version = "0.4.1";
const sha = "a".repeat(40);
const noNetwork = () => { throw new Error("Unexpected network access"); };
const generated = [
  "<!-- Release notes generated using configuration in .github/release.yml at main -->",
  "",
  "## What's Changed",
  "### Bug Fixes",
  "* Fix a crash by @someone in https://github.com/microsoft/WinAppVSCE/pull/12",
  "### Other Changes",
  "* Add a command by @other in https://github.com/microsoft/WinAppVSCE/pull/13",
  "",
  "## New Contributors",
  "* @other made their first contribution in https://github.com/microsoft/WinAppVSCE/pull/13",
  "",
  "**Full Changelog**: https://github.com/microsoft/WinAppVSCE/compare/vsc-v0.4.0...vsc-v0.4.1",
].join("\n");
const formatted = "### Bug Fixes\n\n- Fix a crash ([#12](https://github.com/microsoft/WinAppVSCE/pull/12))\n\n" +
  "### Other Changes\n\n- Add a command ([#13](https://github.com/microsoft/WinAppVSCE/pull/13))";

test("generated release notes become changelog Markdown without contributor noise", () => {
  assert.equal(formatGeneratedNotes(generated), formatted);
  assert.equal(formatGeneratedNotes("## What's Changed\n\n**Full Changelog**: x"), "");
  assert.equal(formatGeneratedNotes("<!<!---->-- hidden -->- Visible."), "- Visible.");
});

test("release preparation adds a dated entry above history and refuses duplicates", () => {
  const result = prepareChangelog(base.replaceAll("\n", "\r\n"), { version, notes: formatted, date: "2026-12-01" });
  assert.match(result, /Release notes\.\n\n## \[0\.4\.1\] - 2026-12-01\n\n### Bug Fixes/);
  assert.ok(result.includes("## [0.4.0] - 2026-11-03\r\n\r\n### Fixed\r\n\r\n- Previous fix."));
  validateChangelog(result, version);
  assert.throws(() => prepareChangelog(result, { version, notes: formatted }), /already contains/);
  assert.throws(() => prepareChangelog(base, { version, notes: "" }), /No changes/);
  const first = prepareChangelog("# Changelog\n", { version, notes: "- First.", date: "2026-12-01" });
  assert.equal(first, "# Changelog\n\n## [0.4.1] - 2026-12-01\n\n- First.\n");
});

test("note generation uses the published tag, exact target, and existing release configuration", () => {
  const requests = [];
  const notes = generateNotes({ version, previousTag: "vsc-v0.4.0", target: sha }, args => {
    requests.push(args);
    return { body: generated };
  });
  assert.equal(notes, formatted);
  assert.deepEqual(requests, [[
    "--method", "POST", "repos/microsoft/WinAppVSCE/releases/generate-notes",
    "-f", "tag_name=vsc-v0.4.1", "-f", `target_commitish=${sha}`,
    "-f", "previous_tag_name=vsc-v0.4.0", "-f", "configuration_file_path=.github/release.yml",
  ]]);
  for (const previousTag of [undefined, "designer-preview-5", "vsc-v0.4.1", "vsc-v0.5.0"]) {
    assert.throws(() => generateNotes({ version, previousTag, target: sha }, noNetwork),
      error => !/Unexpected/.test(error.message));
  }
});

test("stable validation rejects missing, empty, undated, duplicate, or stale version entries", () => {
  const release = prepareChangelog(base, { version, notes: formatted, date: "2026-12-01" });
  validateChangelog(base);
  for (const content of [
    base,
    "# Changelog\n",
    release.replace(" - 2026-12-01", ""),
    release + release,
    release.replace("## [0.4.1]", "## [0.5.0]") + "\n## [0.4.1] - 2026-12-01\n\n- Old.\n",
  ]) {
    assert.throws(() => validateChangelog(content, version));
  }
});

// A local origin with a previous release branch and no release tag yet.
function createReleaseCheckout(temp) {
  const checkout = join(temp, "checkout");
  const origin = join(temp, "origin.git");
  mkdirSync(join(checkout, "scripts"), { recursive: true });
  for (const script of ["changelog.mjs", "start-vsc-release.ps1", "update-main-after-vsc-release.ps1"]) {
    cpSync(resolve("scripts", script), join(checkout, "scripts", script));
  }
  writeFileSync(join(checkout, "package.json"), JSON.stringify({ name: "probe", version }, null, 2));
  writeFileSync(join(checkout, "package-lock.json"),
    JSON.stringify({ name: "probe", version, lockfileVersion: 3, packages: { "": { name: "probe", version } } }, null, 2));
  writeFileSync(join(checkout, "CHANGELOG.md"), base);
  const git = (args, cwd = checkout) => {
    const result = spawnSync("git", args, { cwd, encoding: "utf8" });
    assert.equal(result.status, 0, result.stderr);
    return result.stdout.trim();
  };
  git(["init", "--bare", "--quiet", "--initial-branch=main", origin], temp);
  git(["init", "--quiet", "--initial-branch=main"]);
  git(["config", "user.name", "Changelog Test"]);
  git(["config", "user.email", "test@example.invalid"]);
  git(["config", "commit.gpgSign", "false"]);
  git(["remote", "add", "origin", origin]);
  git(["add", "."]);
  git(["commit", "--quiet", "--no-verify", "-m", "Release fixture"]);
  git(["push", "--quiet", "origin", "main", "main:vsc-rel/v0.4.0"]);
  // Stub gh offline: generate-notes returns fixed notes and PR creation succeeds.
  const bin = join(temp, "bin");
  mkdirSync(bin);
  const stub = join(bin, "gh.cjs");
  // Like GitHub, reject a target commit that origin does not have.
  writeFileSync(stub, [
    `const { execFileSync } = require("node:child_process");`,
    `const target = process.argv.find(arg => arg.startsWith("target_commitish=")).split("=")[1];`,
    `try { execFileSync("git", ["--git-dir", ${JSON.stringify(origin)}, "cat-file", "-e", target + "^{commit}"], { stdio: "ignore" }); }`,
    `catch { console.error("HTTP 500: unknown target_commitish"); process.exit(1); }`,
    `console.log(JSON.stringify({ body: ${JSON.stringify(generated)} }));`,
  ].join("\n"));
  writeFileSync(join(bin, "gh.cmd"), "@echo off\r\nexit /b 0\r\n");
  writeFileSync(join(bin, "gh"), "#!/bin/sh\nexit 0\n", { mode: 0o755 });
  const env = { ...process.env, PATH: `${bin}${delimiter}${process.env.PATH}`, WINAPP_GH_STUB: stub };
  const run = (script, args = []) => spawnSync("pwsh", ["-NoProfile", "-File", join(checkout, "scripts", script),
    "-SkipConfirmation", ...args,
  ], { cwd: checkout, encoding: "utf8", env });
  return { checkout, git, run };
}

test("release dry run changes nothing locally or on the remote", () => {
  const temp = mkdtempSync(join(tmpdir(), "winapp-release-dry-"));
  try {
    const { git, run } = createReleaseCheckout(temp);
    const result = run("start-vsc-release.ps1", ["-DryRun"]);
    assert.equal(result.status, 0, result.stderr || result.stdout);
    assert.match(result.stdout, /\[DRY RUN\] git tag vsc-v0\.4\.0 FETCH_HEAD/);
    assert.equal(git(["branch", "--show-current"]), "main");
    assert.equal(git(["status", "--porcelain"]), "");
    assert.equal(git(["tag"]), "");
    assert.equal(git(["ls-remote", "--tags", "origin"]), "");
    assert.equal(git(["ls-remote", "--heads", "origin"]).split("\n").length, 2);
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("a -Version release commits generated notes locally; updating main copies the pushed notes into a bump PR", () => {
  const temp = mkdtempSync(join(tmpdir(), "winapp-release-run-"));
  try {
    const { checkout, git, run } = createReleaseCheckout(temp);
    let result = run("start-vsc-release.ps1", ["-Version", "0.5.0"]);
    assert.equal(result.status, 0, result.stderr || result.stdout);
    assert.equal(git(["rev-parse", "refs/tags/vsc-v0.4.0"]), git(["rev-parse", "origin/vsc-rel/v0.4.0"]));
    assert.match(git(["ls-remote", "--tags", "origin"]), /refs\/tags\/vsc-v0\.4\.0$/);
    assert.equal(git(["branch", "--show-current"]), "vsc-rel/v0.5.0");
    assert.equal(git(["ls-remote", "--heads", "origin", "vsc-rel/v0.5.0"]), "");
    assert.match(readFileSync(join(checkout, "package.json"), "utf8"), /"version": "0\.5\.0"/);
    const generatedNotes = readFileSync(join(checkout, "CHANGELOG.md"), "utf8");
    assert.ok(generatedNotes.includes("- Fix a crash ([#12](https://github.com/microsoft/WinAppVSCE/pull/12))"));
    validateChangelog(generatedNotes, "0.5.0");
    assert.equal(git(["status", "--porcelain"]), "");

    // The maintainer curates the notes, commits, and pushes the release branch.
    const curated = prepareChangelog(base, { version: "0.5.0", notes: "### Fixed\n\n- Curated fix." });
    writeFileSync(join(checkout, "CHANGELOG.md"), curated);
    git(["commit", "--quiet", "-am", "Curate notes"]);
    git(["push", "--quiet", "-u", "origin", "vsc-rel/v0.5.0"]);
    git(["checkout", "--quiet", "main"]);

    result = run("update-main-after-vsc-release.ps1", ["-Version", "0.5.0"]);
    assert.equal(result.status, 0, result.stderr || result.stdout);
    assert.equal(git(["show", "origin/bump/vsc-v0.5.1:CHANGELOG.md"]), curated.trimEnd());
    assert.match(git(["show", "origin/bump/vsc-v0.5.1:package.json"]), /"version": "0\.5\.1"/);
    assert.equal(git(["branch", "--show-current"]), "main");
    assert.equal(git(["status", "--porcelain"]), "");
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});
test("stable packaging rejects an unprepared version before installing or building", () => {
  const temp = mkdtempSync(join(tmpdir(), "winapp-changelog-pack-gate-"));
  try {
    mkdirSync(join(temp, "scripts"));
    for (const script of ["changelog.mjs", "package-vsc.ps1"]) {
      cpSync(resolve("scripts", script), join(temp, "scripts", script));
    }
    for (const arch of ["win-x64", "win-arm64"]) {
      mkdirSync(join(temp, "artifacts", "cli", arch), { recursive: true });
      writeFileSync(join(temp, "artifacts", "cli", arch, "winapp.exe"), "");
    }
    writeFileSync(join(temp, "CHANGELOG.md"), base);
    writeFileSync(join(temp, "package.json"), JSON.stringify({ version }));
    const result = spawnSync("pwsh", ["-NoProfile", "-File", join(temp, "scripts", "package-vsc.ps1"),
      "-Stable", "-Version", version,
    ], { cwd: temp, encoding: "utf8" });
    assert.notEqual(result.status, 0);
    assert.match(result.stderr + result.stdout, /Changelog validation failed/);
    assert.doesNotMatch(result.stdout, /Installing dependencies/);
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

test("VSIX validation checks the packaged changelog content and asset", () => {
  const temp = mkdtempSync(join(tmpdir(), "winapp-changelog-vsix-"));
  try {
    const content = join(temp, "content");
    mkdirSync(join(content, "extension"), { recursive: true });
    const source = join(temp, "CHANGELOG.md");
    const manifest = asset => `<PackageManifest xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011"><Assets>${asset}</Assets></PackageManifest>`;
    const asset = '<Asset Type="Microsoft.VisualStudio.Services.Content.Changelog" Path="extension/changelog.md" />';
    const archive = join(temp, "extension.zip");
    const run = () => {
      const pack = spawnSync("pwsh", ["-NoProfile", "-Command",
        "Compress-Archive -Path (Join-Path $env:CHANGELOG_TEST_CONTENT '*') -DestinationPath $env:CHANGELOG_TEST_ARCHIVE -Force",
      ], { encoding: "utf8", env: { ...process.env, CHANGELOG_TEST_CONTENT: content, CHANGELOG_TEST_ARCHIVE: archive } });
      assert.equal(pack.status, 0, pack.stderr);
      return spawnSync("pwsh", ["-NoProfile", "-File", resolve("scripts/validate-vsix-changelog.ps1"),
        "-VsixPath", archive, "-ChangelogPath", source,
      ], { encoding: "utf8" });
    };
    // VSCE turns plain issue references into links; that rewrite still counts as a match.
    writeFileSync(source, base.replace("Previous fix.", "Fix #396."));
    writeFileSync(join(content, "extension", "changelog.md"), base.replace("Previous fix.",
      "Fix [#396](https://github.com/microsoft/WinAppVSCE/issues/396)."));
    writeFileSync(join(content, "extension.vsixmanifest"), manifest(asset));
    let result = run();
    assert.equal(result.status, 0, result.stderr);
    writeFileSync(join(content, "extension.vsixmanifest"), manifest(""));
    result = run();
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /changelog asset/);
    writeFileSync(join(content, "extension.vsixmanifest"), manifest(asset));
    writeFileSync(source, base);
    writeFileSync(join(content, "extension", "changelog.md"), "# Changelog\n");
    result = run();
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /does not match/);
    rmSync(join(content, "extension", "changelog.md"));
    result = run();
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /missing extension\/changelog.md/);
  } finally {
    rmSync(temp, { recursive: true, force: true });
  }
});

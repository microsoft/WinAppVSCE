import { execFileSync } from "node:child_process";
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const repository = "microsoft/WinAppVSCE";
const stableVersion = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;

function requireVersion(version) {
  if (!stableVersion.test(version ?? "")) {
    throw new Error(`Invalid stable release version: ${version}`);
  }
}

function sections(content) {
  return [...content.matchAll(/^## \[([^\]\r\n]+)\]([^\r\n]*)\r?\n([\s\S]*?)(?=^## |(?![\s\S]))/gm)];
}

// Repeat until stable: one pass can leave a new "<!--" behind, e.g. "<!<!---->--".
function stripComments(text) {
  let previous;
  do {
    previous = text;
    text = text.replace(/<!--[\s\S]*?-->/g, "");
  } while (text !== previous);
  return text;
}

function hasNotes(body) {
  return /^\s*[-*] \S.*$/m.test(stripComments(body));
}

export function latestReleaseVersion(content) {
  return sections(content).find(entry => stableVersion.test(entry[1]))?.[1];
}

export function validateChangelog(content, version) {
  const entries = sections(content);
  if (!entries.some(entry => hasNotes(entry[3]))) {
    throw new Error("CHANGELOG.md must contain release notes.");
  }
  if (version === undefined) { return; }
  requireVersion(version);
  const matches = entries.filter(entry => entry[1] === version);
  if (matches.length !== 1) {
    throw new Error(`CHANGELOG.md must contain exactly one entry for ${version}.`);
  }
  const entry = matches[0];
  if (!/^ - \d{4}-\d{2}-\d{2}$/.test(entry[2]) || !hasNotes(entry[3])) {
    throw new Error(`CHANGELOG.md entry for ${version} must have a date and nonempty release notes.`);
  }
  if (latestReleaseVersion(content) !== version) {
    throw new Error(`The latest CHANGELOG.md release entry must be ${version}.`);
  }
}

// Turns GitHub generated release notes into changelog Markdown.
export function formatGeneratedNotes(body) {
  const output = [];
  for (const line of stripComments(body).split(/\r?\n/)) {
    if (/^#+ New Contributors/.test(line) || /^\*\*Full Changelog\*\*/.test(line)) { break; }
    if (/^#+ What's Changed/.test(line)) { continue; }
    const heading = line.match(/^#{2,4} (.+)$/);
    const item = line.match(/^[*-] (.+?) by @\S+ in (https:\/\/github\.com\/\S+\/pull\/(\d+))\s*$/);
    if (heading) {
      output.push("", `### ${heading[1].trim()}`, "");
    } else if (item) {
      output.push(`- ${item[1]} ([#${item[3]}](${item[2]}))`);
    } else {
      output.push(line);
    }
  }
  return output.join("\n").replace(/\n{3,}/g, "\n\n").trim();
}

// Inserts a dated entry above the newest release; the file holds only published releases.
export function prepareChangelog(content, { version, notes, date = new Date().toISOString().slice(0, 10) }) {
  requireVersion(version);
  if (sections(content).some(entry => entry[1] === version)) {
    throw new Error(`CHANGELOG.md already contains ${version}; edit that entry instead of generating it again.`);
  }
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) { throw new Error("Expected an ISO release date."); }
  if (!hasNotes(notes ?? "")) { throw new Error("No changes to include in this release."); }
  const first = sections(content)[0];
  const at = first ? first.index : content.length;
  const head = content.slice(0, at).trimEnd();
  const rest = content.slice(at);
  const result = `${head}\n\n## [${version}] - ${date}\n\n${notes.trim()}\n\n${rest}`.trimEnd() + "\n";
  validateChangelog(result, version);
  return result;
}

function isNewer(version, previous) {
  const a = version.split(".").map(BigInt);
  const b = previous.split(".").map(BigInt);
  const difference = a.map((part, index) => part - b[index]).find(value => value !== 0n);
  return difference !== undefined && difference > 0n;
}

export function generateNotes({ version, previousTag, target }, api) {
  requireVersion(version);
  if (!/^vsc-v\d+\.\d+\.\d+$/.test(previousTag ?? "")) {
    throw new Error("Use an explicit published extension release tag: vsc-vX.Y.Z.");
  }
  if (!isNewer(version, previousTag.slice("vsc-v".length))) {
    throw new Error("The new release version must be newer than the previous tag.");
  }
  const response = api([
    "--method", "POST", `repos/${repository}/releases/generate-notes`,
    "-f", `tag_name=vsc-v${version}`,
    "-f", `target_commitish=${target}`,
    "-f", `previous_tag_name=${previousTag}`,
    "-f", "configuration_file_path=.github/release.yml",
  ]);
  if (typeof response.body !== "string") { throw new Error("GitHub did not return release notes."); }
  return formatGeneratedNotes(response.body);
}

function command(program, args) {
  return execFileSync(program, args, { cwd: root, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
}

const usage = "Usage: node scripts/changelog.mjs <generate|validate|previous-version> " +
  "[--version X.Y.Z] [--previous-tag vsc-vX.Y.Z] [--dry-run]";

function main() {
  const { positionals, values } = parseArgs({
    allowPositionals: true,
    options: {
      version: { type: "string" },
      "previous-tag": { type: "string" },
      "dry-run": { type: "boolean", default: false },
    },
  });
  const [action] = positionals;
  if (positionals.length !== 1 || !["generate", "validate", "previous-version"].includes(action)) {
    throw new Error(usage);
  }
  const path = join(root, "CHANGELOG.md");
  const content = readFileSync(path, "utf8");
  if (action === "previous-version") {
    const previous = latestReleaseVersion(content);
    if (!previous) { throw new Error("CHANGELOG.md has no released version."); }
    console.log(previous);
    return;
  }
  if (action === "validate") {
    validateChangelog(content, values.version);
    console.log("CHANGELOG.md verified.");
    return;
  }
  const version = values.version ?? JSON.parse(readFileSync(join(root, "package.json"), "utf8")).version;
  const head = command("git", ["rev-parse", "HEAD"]);
  const previousTag = values["previous-tag"] ?? `vsc-v${latestReleaseVersion(content)}`;
  // Release branches can carry release-only commits, so require shared history, not ancestry.
  command("git", ["merge-base", `refs/tags/${previousTag}`, head]);
  // Tests point WINAPP_GH_STUB at a Node module that stands in for the GitHub CLI.
  const gh = process.env.WINAPP_GH_STUB;
  const api = args => JSON.parse(gh
    ? command(process.execPath, [gh, "api", ...args])
    : command("gh", ["api", ...args]));
  const notes = generateNotes({ version, previousTag, target: head }, api);
  const result = prepareChangelog(content, { version, notes });
  if (values["dry-run"]) {
    const entry = sections(result).find(candidate => candidate[1] === version);
    console.log(entry[0].trim());
    return;
  }
  writeFileSync(path, result);
  console.log(`Prepared ${version}. Edit CHANGELOG.md into customer-facing notes before releasing.`);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main();
  } catch (error) {
    console.error(error instanceof Error ? error.message : error);
    process.exitCode = 1;
  }
}

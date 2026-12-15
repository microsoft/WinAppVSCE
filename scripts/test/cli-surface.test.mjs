import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { join, resolve } from "node:path";
import test from "node:test";
import { baselinePath, diffSurface, flattenSchema, publish, renderGroup, updateBaseline } from "../cli-surface.mjs";

const option = (description = "") => ({ description, hidden: false, valueType: "System.Boolean" });

function schema(overrides = {}) {
  return {
    version: "0.9.0",
    subcommands: {
      package: {
        aliases: ["pack"],
        arguments: { "input-folder": { description: "Input", order: 0 } },
        options: { "--arch": option(), "--quiet": option(), "--secret": { ...option(), hidden: true } },
      },
      cert: {
        subcommands: {
          generate: { options: { "--publisher": option(), "--output": option() } },
        },
      },
      ui: { subcommands: { click: { options: { "--x": option() } } } },
      ...overrides,
    },
  };
}

const baseline = () => ({
  cliVersion: "v0.8.0",
  commonOptions: ["--quiet"],
  commands: {
    cert: { status: "used", issue: 242 },
    "cert generate": { status: "used", options: { "--publisher": "used" } },
    package: { status: "used", invokedAs: "pack", issue: 322, options: { "<input-folder>": "used", "--arch": "used", "--old": "unused" } },
    ui: { status: "skip" },
  },
});

test("reports new flags under the nearest command that links an issue", () => {
  const { groups, removed } = diffSurface(baseline(), flattenSchema(schema()));
  assert.deepEqual(groups.map((g) => [g.command, g.issue, g.added.map((a) => a.name)]), [["cert", 242, ["--output"]]]);
  assert.deepEqual(removed, ["package --old"]);
});

test("reports a new command once with its subcommand count and ignores skipped subtrees", () => {
  const cli = flattenSchema(schema({
    perf: { description: "Tracing", subcommands: { start: {}, stop: {} } },
    ui: { subcommands: { click: { options: { "--x": option(), "--y": option() } }, drag: {} } },
  }));
  const { groups } = diffSurface(baseline(), cli);
  assert.deepEqual(groups.find((g) => g.command === "perf").added, [
    { kind: "command", path: "perf", name: "perf", description: "Tracing", subcommands: 2 },
  ]);
  assert.equal(groups.some((g) => g.command === "ui"), false);
});

test("flags removed flags, arguments, and aliases the extension uses", () => {
  const cli = flattenSchema(schema({ package: { aliases: [], options: { "--quiet": option() } } }));
  const { groups } = diffSurface(baseline(), cli);
  const pkg = groups.find((g) => g.command === "package");
  assert.deepEqual(pkg.breaking.map((b) => `${b.kind} ${b.name}`), ["alias pack", "argument <input-folder>", "option --arch"]);
  assert.throws(() => updateBaseline(baseline(), cli, "v0.9.0"), /uses items the CLI removed/);
});

test("update marks new flags unused, skips new commands, and drops removed unused flags", () => {
  const cli = flattenSchema(schema({ perf: { subcommands: { start: {} } } }));
  const updated = updateBaseline(baseline(), cli, "v0.9.0");
  assert.equal(updated.cliVersion, "v0.9.0");
  assert.deepEqual(updated.commands["cert generate"].options, { "--output": "unused", "--publisher": "used" });
  assert.deepEqual(updated.commands.package.options, { "--arch": "used", "<input-folder>": "used" });
  assert.equal(updated.commands.perf.status, "skip");
  assert.deepEqual(diffSurface(updated, cli).groups, []);
});


test("issue text flattens CLI descriptions so they cannot inject markup, mentions, or references", () => {
  const body = renderGroup({
    command: "run",
    added: [{ kind: "option", path: "run", name: "--watch", description: "Ping @octocat <img src=x> `code`\n[link](y) see #12 https://x.test" }],
    breaking: [],
  }, "v0.9.0", "v0.8.0");
  assert.match(body, /`winapp run` option `--watch`: Ping @\u200boctocat img src=x code link\(y\) see #\u200b12 https:\/\u200b\/x\.test$/m);
  assert.match(body, /<!-- cli-surface:run -->$/);
});

const added = (path, name) => ({ kind: "option", path, name, description: "" });

function fakeGh(issues, view = { state: "OPEN", comments: [] }) {
  const calls = [];
  const run = (args) => {
    calls.push(args.join(" "));
    if (args[1] === "list") { return JSON.stringify(issues); }
    if (args[1] === "view") { return JSON.stringify(view); }
    return "";
  };
  return { run, calls };
}

test("publish comments once per version on a linked issue, edits its own issue, and opens new ones", () => {
  const groups = [
    { command: "package", issue: 322, added: [added("package", "--if-exists")], breaking: [] },
    { command: "run", issue: null, added: [added("run", "--watch")], breaking: [] },
    { command: "ask", issue: null, added: [{ kind: "command", path: "ask", name: "ask", description: "" }], breaking: [] },
  ];
  const report = { cliVersion: "v0.9.0", baselineVersion: "v0.8.0", groups };
  const gh = fakeGh([{ number: 7, state: "OPEN", body: "old\n<!-- cli-surface:run -->" }]);
  assert.deepEqual(publish(report, gh), ["comment on #322 for package", "update #7 for run", "open issue for ask"]);
  assert.ok(gh.calls.some((c) => c.startsWith("issue list --state all")));

  const commented = fakeGh([], { state: "OPEN", comments: [{ body: "<!-- cli-surface:package:v0.9.0 -->" }] });
  assert.deepEqual(publish({ ...report, groups: [groups[0]] }, commented), []);
});

test("publish leaves a closed issue closed until its items change", () => {
  const group = { command: "run", issue: null, added: [added("run", "--watch")], breaking: [] };
  const closedBody = renderGroup(group, "v0.9.0", "v0.8.0");
  const sameItemsNewerCli = { cliVersion: "v0.9.1", baselineVersion: "v0.8.0", groups: [group] };
  assert.deepEqual(publish(sameItemsNewerCli, fakeGh([{ number: 7, state: "CLOSED", body: closedBody }])), []);

  const more = { ...sameItemsNewerCli, groups: [{ ...group, added: [...group.added, added("run", "--hot")] }] };
  assert.deepEqual(publish(more, fakeGh([{ number: 7, state: "CLOSED", body: closedBody }])), ["reopen #7 for run", "update #7 for run"]);
});

test("publish retitles and labels an issue as a bug when a used item is newly removed", () => {
  const watch = { command: "run", issue: null, added: [added("run", "--watch")], breaking: [] };
  const oldBody = renderGroup(watch, "v0.9.0", "v0.8.0");
  const report = { cliVersion: "v0.10.0", baselineVersion: "v0.8.0", groups: [{ ...watch, breaking: [added("run", "--detach")] }] };
  const gh = fakeGh([{ number: 7, state: "OPEN", body: oldBody }]);
  publish(report, gh);
  const edit = gh.calls.find((c) => c.startsWith("issue edit 7"));
  assert.match(edit, /--title WinApp CLI v0\.10\.0 removes winapp run surface .* --add-label bug --body-file -/);

  const linked = fakeGh([]);
  publish({ ...report, groups: [{ ...report.groups[0], issue: 322 }] }, linked);
  assert.ok(linked.calls.includes("issue edit 322 --add-label bug"));
});

// Uses whatever CLI is in bin/, so a newer CLI passes unless it removes something the extension uses.
const cli = ["win-x64", "win-arm64"].map((arch) => resolve("bin", arch, "winapp.exe")).find(existsSync);
test("the CLI in bin/ still has every command and flag the extension uses", { skip: cli ? false : 'no winapp.exe in bin/; run "npm run download-cli"' }, () => {
  const reviewed = JSON.parse(readFileSync(baselinePath, "utf8"));
  const current = JSON.parse(execFileSync(cli, ["--cli-schema"], { encoding: "utf8", maxBuffer: 16 * 1024 * 1024 }));
  const breaking = diffSurface(reviewed, flattenSchema(current)).groups.flatMap((g) => g.breaking.map((b) => `${b.path} ${b.kind === "command" ? "" : b.name}`.trim()));
  assert.deepEqual(breaking, [], `winapp ${current.version} removed items cli-surface.json marks as used`);
});
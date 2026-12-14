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

test("issue text flattens CLI descriptions so they cannot inject markup or mentions", () => {
  const body = renderGroup({
    command: "run",
    added: [{ kind: "option", path: "run", name: "--watch", description: "Ping @octocat <img src=x> `code`\n[link](y)" }],
    breaking: [],
  }, "v0.9.0", "v0.8.0");
  assert.match(body, /`winapp run` option `--watch`: Ping @\u200boctocat img src=x code link\(y\)$/m);
  assert.match(body, /<!-- cli-surface:run -->$/);
});

test("publish comments once per version on a linked issue, edits its own issue, and opens new ones", () => {
  const groups = [
    { command: "package", issue: 322, added: [{ kind: "option", path: "package", name: "--if-exists", description: "" }], breaking: [] },
    { command: "run", issue: null, added: [{ kind: "option", path: "run", name: "--watch", description: "" }], breaking: [] },
    { command: "ask", issue: null, added: [{ kind: "command", path: "ask", name: "ask", description: "" }], breaking: [] },
  ];
  const report = { cliVersion: "v0.9.0", baselineVersion: "v0.8.0", groups };
  const calls = [];
  const run = (args) => {
    calls.push(args.slice(0, 3).join(" "));
    if (args[1] === "list") { return JSON.stringify([{ number: 7, body: "old\n<!-- cli-surface:run -->" }]); }
    if (args[1] === "view") { return JSON.stringify({ state: "OPEN", comments: [] }); }
    return "";
  };
  assert.deepEqual(publish(report, { run }), ["comment on #322 for package", "update #7 for run", "open issue for ask"]);
  assert.ok(calls.includes("issue comment 322"));

  const alreadyCommented = (args) => args[1] === "view"
    ? JSON.stringify({ state: "OPEN", comments: [{ body: "<!-- cli-surface:package:v0.9.0 -->" }] })
    : run(args);
  assert.deepEqual(publish({ ...report, groups: [groups[0]] }, { run: alreadyCommented }), []);
});

const cli = ["win-x64", "win-arm64"].map((arch) => resolve("bin", arch, "winapp.exe")).find(existsSync);
test("cli-surface.json matches the pinned CLI", { skip: cli ? false : 'no winapp.exe in bin/; run "npm run download-cli"' }, () => {
  const pinned = JSON.parse(readFileSync(resolve("cli-version.json"), "utf8")).releaseTag;
  const reviewed = JSON.parse(readFileSync(baselinePath, "utf8"));
  const current = JSON.parse(execFileSync(cli, ["--cli-schema"], { encoding: "utf8", maxBuffer: 16 * 1024 * 1024 }));
  const { groups } = diffSurface(reviewed, flattenSchema(current));
  assert.equal(reviewed.cliVersion, pinned, "run: npm run cli-surface -- update");
  assert.deepEqual(groups.map((g) => renderGroup(g, pinned, reviewed.cliVersion)), [], "review the new CLI surface, then run: npm run cli-surface -- update");
});

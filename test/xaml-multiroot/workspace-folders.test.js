"use strict";

// Workspace-folder changes refresh the XAML server's trusted roots without a manual restart (#329).

const assert = require("node:assert");
const path = require("node:path");
const vscode = require("vscode");
const h = require("../xaml-integration/helper");

const SCRATCH_DIR = path.resolve(h.FIXTURE_DIR, "..", "multiroot", "C");

async function changeFolders(start, deleteCount, ...folders) {
  const changed = new Promise((resolve) => {
    const subscription = vscode.workspace.onDidChangeWorkspaceFolders(() => {
      subscription.dispose();
      resolve();
    });
  });
  const accepted = vscode.workspace.updateWorkspaceFolders(
    start,
    deleteCount,
    ...folders.map((folder) => ({ uri: vscode.Uri.file(folder) }))
  );
  assert.ok(accepted, "updateWorkspaceFolders rejected the change");
  await changed;
}

function folderIndex(folder) {
  return (vscode.workspace.workspaceFolders || []).findIndex(
    (candidate) => path.normalize(candidate.uri.fsPath).toLowerCase() === path.normalize(folder).toLowerCase()
  );
}

// Go to Definition into code-behind requires MSBuild project evaluation, which only allowed roots get.
async function resolvesCodeBehind() {
  const definitions = await h.definitionsAt(
    `<Page ${h.NS} x:Class="SmokeFixture.SmokePage">\n` +
      `  <Button Click="OnGo_|Click" />\n` +
      `</Page>`
  );
  return definitions.some((definition) =>
    path.basename(definition.fsPath).toLowerCase() === "smokepage.xaml.cs");
}

async function waitForProjectContext(expected, timeoutMs) {
  const started = Date.now();
  let stableSince;
  while (Date.now() - started < timeoutMs) {
    let actual;
    try {
      actual = await resolvesCodeBehind();
    } catch {
      actual = undefined;
    }
    if (actual === expected) {
      stableSince ??= Date.now();
      if (Date.now() - stableSince >= 1500) {
        return;
      }
    } else {
      stableSince = undefined;
    }
    await h.delay(250);
  }
  assert.fail(`project context did not become ${expected ? "available" : "unavailable"} within ${timeoutMs} ms`);
}

// A project-independent hover proves the server is running before checking for absence.
async function assertServerResponds() {
  const markdown = await h.hoverMatchingAt(
    `<Page ${h.NS} x:Cl|ass="SmokeFixture.SmokePage" />`,
    (value) => /CLR class/i.test(value),
    60000
  );
  assert.match(markdown, /CLR class/i);
}

describe("WinUI XAML — multi-root workspace folder changes", function () {
  this.timeout(600000);

  before(async () => {
    assert.deepStrictEqual(
      (vscode.workspace.workspaceFolders || []).map((folder) => folder.name),
      ["A", "C"],
      "expected the A+C multi-root fixture workspace"
    );
    await h.openProbe();
  });

  after(async () => {
    await h.revertProbe();
  });

  it("keeps a project outside every workspace root syntax-only", async () => {
    await assertServerResponds();
    await waitForProjectContext(false, 30000);
  });

  it("enables project features after adding the project's folder as B", async () => {
    await changeFolders(1, 0, h.FIXTURE_DIR);
    assert.ok(folderIndex(h.FIXTURE_DIR) > 0);
    await waitForProjectContext(true, 240000);
  });

  it("keeps the remaining root working across rapid add and remove changes", async () => {
    const scratchIndex = folderIndex(SCRATCH_DIR);
    await changeFolders(scratchIndex, 1);
    await changeFolders(vscode.workspace.workspaceFolders.length, 0, SCRATCH_DIR);
    await changeFolders(folderIndex(SCRATCH_DIR), 1);
    await changeFolders(vscode.workspace.workspaceFolders.length, 0, SCRATCH_DIR);
    await waitForProjectContext(true, 240000);
  });

  it("drops project features after removing B", async () => {
    await changeFolders(folderIndex(h.FIXTURE_DIR), 1);
    assert.strictEqual(folderIndex(h.FIXTURE_DIR), -1);
    await waitForProjectContext(false, 60000);
    // A stopped server also returns no definitions, so require a responding syntax-only server.
    await assertServerResponds();
    await waitForProjectContext(false, 30000);
  });
});

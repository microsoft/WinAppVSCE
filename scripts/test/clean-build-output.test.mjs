import { test } from "node:test";
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { listFiles } from "@vscode/vsce";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..");
const script = path.join(root, "scripts", "clean-build-output.mjs");

function makeTree() {
  const dir = mkdtempSync(path.join(tmpdir(), "clean-build-output-"));
  const files = [
    "server/src/WinUiXaml.LanguageServer/WinUiXaml.LanguageServer.csproj",
    "server/src/WinUiXaml.LanguageServer/Program.cs",
    "server/src/WinUiXaml.LanguageServer/bin/Release/server.exe",
    "server/src/WinUiXaml.LanguageServer/obj/project.assets.json",
    "server/test/WinUiXaml.Xaml.Tests/WinUiXaml.Xaml.Tests.csproj",
    "server/test/WinUiXaml.Xaml.Tests/bin/Debug/tests.dll",
    "server/test/lsp-smoke/bin/keep.txt",
    "out/extension.js",
    "dist/server/win-x64/server.exe",
    "bin/win-x64/winapp.exe",
    "artifacts/winapp-1.0.0.vsix",
  ];
  for (const file of files) {
    mkdirSync(path.dirname(path.join(dir, file)), { recursive: true });
    writeFileSync(path.join(dir, file), "x");
  }
  return dir;
}

test("clean removes server bin/obj, out, and dist but keeps sources, the CLI, and the VSIX", () => {
  const dir = makeTree();
  try {
    execFileSync(process.execPath, [script, "--root", dir], { stdio: "pipe" });
    for (const gone of [
      "server/src/WinUiXaml.LanguageServer/bin",
      "server/src/WinUiXaml.LanguageServer/obj",
      "server/test/WinUiXaml.Xaml.Tests/bin",
      "out",
      "dist",
    ]) {
      assert.equal(existsSync(path.join(dir, gone)), false, `${gone} should be removed`);
    }
    for (const kept of [
      "server/src/WinUiXaml.LanguageServer/Program.cs",
      "server/test/lsp-smoke/bin/keep.txt",
      "bin/win-x64/winapp.exe",
      "artifacts/winapp-1.0.0.vsix",
    ]) {
      assert.equal(existsSync(path.join(dir, kept)), true, `${kept} should be kept`);
    }
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("clean --cli also removes the downloaded CLI", () => {
  const dir = makeTree();
  try {
    execFileSync(process.execPath, [script, "--root", dir, "--cli"], { stdio: "pipe" });
    assert.equal(existsSync(path.join(dir, "bin")), false);
    assert.equal(existsSync(path.join(dir, "artifacts/winapp-1.0.0.vsix")), true);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test("VSIX excludes maintainer docs and build-only files but keeps user docs", async () => {
  const files = await listFiles({ cwd: root, packageManager: "none" });
  for (const excluded of ["docs/RELEASE.md", "docs/XAML-AOT.md", "cli-version.json"]) {
    assert.ok(!files.includes(excluded), `${excluded} should not ship in the VSIX`);
  }
  assert.ok(!files.some((f) => f.startsWith("server/")), "server sources and build output should not ship");
  for (const included of ["README.md", "docs/run-and-debug.md", "docs/xaml-intellisense.md"]) {
    assert.ok(files.includes(included), `${included} should ship in the VSIX`);
  }
});

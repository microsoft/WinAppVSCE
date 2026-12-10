import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import test from "node:test";

import { findRegistrationProblems } from "../check-test-registration.mjs";

function fixture(files) {
  const dir = mkdtempSync(path.join(tmpdir(), "test-registration-"));
  for (const file of files) {
    mkdirSync(path.dirname(path.join(dir, file)), { recursive: true });
    writeFileSync(path.join(dir, file), "");
  }
  return dir;
}

test("source, compiled, and script tests all count as registered", (t) => {
  const dir = fixture(["src/test/a.test.ts", "src/test/b.test.ts", "scripts/test/c.test.mjs"]);
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const script = "mocha out/test/a.test.js && node --test scripts/test/c.test.mjs && tsx --test src/test/b.test.ts";
  assert.deepEqual(findRegistrationProblems(dir, script), { unregistered: [], missing: [] });
});

test("reports test files the script never runs and listed files that do not exist", (t) => {
  const dir = fixture(["src/test/a.test.ts", "src/test/helper.ts", "scripts/test/c.test.mjs"]);
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const script = "tsx --test src/test/gone.test.ts out/test/old.test.js";
  assert.deepEqual(findRegistrationProblems(dir, script), {
    unregistered: ["src/test/a.test.ts", "scripts/test/c.test.mjs"],
    missing: ["src/test/gone.test.ts", "src/test/old.test.ts"],
  });
});

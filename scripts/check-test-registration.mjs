import { existsSync, readdirSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");

// test:unit lists each file by hand, so a new test file is silently skipped unless it is added.
// src/test/*.test.ts may run as source (tsx) or as compiled output (mocha out/test/*.test.js).
export function findRegistrationProblems(repoRoot, script) {
  const referenced = new Set(script.match(/[\w./-]+\.test\.(?:ts|js|mjs)/g) ?? []);
  const unregistered = [];
  for (const name of testFiles(join(repoRoot, "src", "test"), ".test.ts")) {
    const compiled = `out/test/${name.replace(/\.ts$/, ".js")}`;
    if (!referenced.has(`src/test/${name}`) && !referenced.has(compiled)) {
      unregistered.push(`src/test/${name}`);
    }
  }
  for (const name of testFiles(join(repoRoot, "scripts", "test"), ".test.mjs")) {
    if (!referenced.has(`scripts/test/${name}`)) {
      unregistered.push(`scripts/test/${name}`);
    }
  }
  const missing = [...referenced]
    .map((file) => file.replace(/^out\/test\/(.*)\.js$/, "src/test/$1.ts"))
    .filter((file) => !existsSync(join(repoRoot, file)));
  return { unregistered, missing };
}

function testFiles(dir, suffix) {
  return existsSync(dir) ? readdirSync(dir).filter((name) => name.endsWith(suffix)).sort() : [];
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const script = JSON.parse(readFileSync(join(root, "package.json"), "utf8")).scripts["test:unit"];
  const { unregistered, missing } = findRegistrationProblems(root, script);
  for (const file of unregistered) {
    console.error(`${file} is not listed in the test:unit script in package.json, so it never runs.`);
  }
  for (const file of missing) {
    console.error(`test:unit lists ${file}, which does not exist.`);
  }
  if (unregistered.length > 0 || missing.length > 0) {
    process.exit(1);
  }
  console.log("All unit test files are registered in test:unit.");
}

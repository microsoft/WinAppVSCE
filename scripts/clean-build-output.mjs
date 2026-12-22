#!/usr/bin/env node
// Removes local build intermediates: out/, dist/, and bin/ + obj/ of every .NET project under server/.
// Pass --cli to also remove the downloaded WinApp CLI in bin/. Never touches artifacts/ (the VSIX).
import { existsSync, readdirSync, rmSync } from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

function parseArgs(argv) {
  const options = { root: path.resolve(path.dirname(fileURLToPath(import.meta.url)), ".."), cli: false };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === "--cli") options.cli = true;
    else if (argv[i] === "--root") options.root = path.resolve(argv[++i] ?? "");
    else throw new Error(`Unknown argument: ${argv[i]}`);
  }
  return options;
}

function dotnetProjectDirs(dir) {
  if (!existsSync(dir)) return [];
  const entries = readdirSync(dir, { withFileTypes: true });
  const dirs = entries.some((e) => e.isFile() && e.name.endsWith(".csproj")) ? [dir] : [];
  for (const e of entries) {
    if (e.isDirectory() && e.name !== "bin" && e.name !== "obj" && e.name !== "node_modules") {
      dirs.push(...dotnetProjectDirs(path.join(dir, e.name)));
    }
  }
  return dirs;
}

export function cleanBuildOutput({ root, cli = false }) {
  const targets = ["out", "dist", ...(cli ? ["bin"] : [])].map((name) => path.join(root, name));
  for (const projectDir of dotnetProjectDirs(path.join(root, "server"))) {
    targets.push(path.join(projectDir, "bin"), path.join(projectDir, "obj"));
  }
  const removed = [];
  for (const target of targets) {
    if (!existsSync(target)) continue;
    rmSync(target, { recursive: true, force: true });
    removed.push(path.relative(root, target));
  }
  return removed;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const removed = cleanBuildOutput(parseArgs(process.argv.slice(2)));
  for (const item of removed) console.log(`[clean] Removed ${item}`);
}

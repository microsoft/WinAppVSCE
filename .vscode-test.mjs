import { defineConfig } from "@vscode/test-cli";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";
import path from "node:path";

const here = path.dirname(fileURLToPath(import.meta.url));

// Pin the dotnet host so the harness tests one known SDK rather than whatever PATH resolves to.
function resolveDotnetHost() {
  if (process.env.WINUI_XAML_DOTNET_PATH) {
    return process.env.WINUI_XAML_DOTNET_PATH;
  }
  const locator = process.platform === "win32" ? "where" : "which";
  const found = execFileSync(locator, ["dotnet"], { encoding: "utf8" })
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean);
  if (found.length === 0) {
    throw new Error("Could not locate a dotnet host for the XAML integration harness.");
  }
  return found[0];
}

// Use a real project so the server can resolve types, x:Bind targets, and resources.
const fixture = path.resolve(here, "test", "fixtures", "xaml", "fixture");

// CI can test the packaged Native AOT executable instead of the local Debug DLL. The bundled
// server is architecture-specific, so pick the build matching this host.
const bundledServerRid = process.arch === "arm64" ? "win-arm64" : "win-x64";
const debugServerDll = path.resolve(
  here,
  "server",
  "src",
  "WinUiXaml.LanguageServer",
  "bin",
  "Debug",
  "net10.0",
  "WinUiXaml.LanguageServer.dll"
);
const bundledServerExe = path.resolve(
  here,
  "dist",
  "server",
  bundledServerRid,
  "WinUiXaml.LanguageServer.exe"
);

const env = {
  ...(process.env.WINUI_XAML_TEST_BUNDLED === "1"
    ? {
        WINUI_XAML_TEST_SERVER_PATH: bundledServerExe,
        WINUI_XAML_REQUIRE_BUNDLED: "1",
      }
    : { WINUI_XAML_SERVER_PATH: debugServerDll }),
  WINUI_XAML_TEST: "1",
  WINUI_XAML_DOTNET_PATH: resolveDotnetHost(),
  WINUI_XAML_FIXTURE_DIR: fixture,
  WINUI_XAML_LOG: path.resolve(here, "server-test.log"),
};
// Isolate the extension and enable the semantic server in the harness.
const launchArgs = ["--disable-extensions", "--disable-workspace-trust"];
const mocha = {
  ui: "bdd",
  timeout: 180000,
  color: false,
};

const configs = [
  {
    label: "xaml",
    files: process.env.WINUI_XAML_TEST_FILES || "test/xaml-integration/**/*.test.js",
    version: "stable",
    workspaceFolder: fixture,
    launchArgs,
    env,
    mocha,
  },
];

// Starts in an A+C multi-root workspace and adds the fixture project as B at runtime (#329).
if (!process.env.WINUI_XAML_TEST_FILES) {
  configs.push({
    label: "xaml-multiroot",
    files: "test/xaml-multiroot/**/*.test.js",
    version: "stable",
    workspaceFolder: path.resolve(here, "test", "fixtures", "xaml", "multiroot", "multiroot.code-workspace"),
    launchArgs,
    env,
    mocha,
  });
}

export default defineConfig(configs);

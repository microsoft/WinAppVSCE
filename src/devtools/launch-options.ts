import * as fs from 'fs';
import * as path from 'path';
import { parseSolutionProjectPaths } from '../run-target';

/**
 * Pure launch-configuration logic for the DevTools integration, kept out of
 * extension.ts so the `devTools` launch.json property is unit-testable.
 */

/** Mirrors `winapp run --devtools`. */
export const DEVTOOLS_MODES = ['on', 'headless', 'off'] as const;
export type DevToolsMode = typeof DEVTOOLS_MODES[number];

/** The subset of a launch.json entry that the DevTools integration reads. */
export interface DevToolsLaunchConfig {
    /** Explicit DevTools mode; omitted leaves the choice to the CLI's default. */
    devTools?: unknown;

    /** Set by VS Code for "Run Without Debugging" (Ctrl+F5) or written in launch.json. */
    noDebug?: boolean;

    /** Lets a `vscode.DebugConfiguration` be passed straight in. */
    [key: string]: unknown;
}

/** The explicit mode, in any case and spacing, or undefined when the CLI default applies. */
export function devToolsMode(config: DevToolsLaunchConfig | undefined): DevToolsMode | undefined {
    const mode = config?.devTools;
    const normalized = typeof mode === 'string' ? mode.trim().toLowerCase() : mode;
    return (DEVTOOLS_MODES as readonly unknown[]).includes(normalized) ? normalized as DevToolsMode : undefined;
}

/** The launch.json error for a `devTools` value that is set but isn't a mode, or undefined. */
export function devToolsConfigError(config: DevToolsLaunchConfig | undefined): string | undefined {
    if (config?.devTools === undefined || devToolsMode(config)) { return undefined; }
    const modes = DEVTOOLS_MODES.map(mode => `"${mode}"`).join(', ');
    return `"devTools" must be one of ${modes}, but this launch configuration sets it to ${JSON.stringify(config.devTools)}.`;
}

/** Whether the user explicitly asked for DevTools (on or headless). */
export function requestsDevTools(config: DevToolsLaunchConfig | undefined): boolean {
    const mode = devToolsMode(config);
    return mode === 'on' || mode === 'headless';
}

/** Whether DevTools may engage; both the spawn arguments and the panel are gated on it. */
export function shouldUseDevTools(config: DevToolsLaunchConfig | undefined): boolean {
    return devToolsMode(config) !== 'off';
}

/** False only for an explicit `noDebug`, so the default stays "attach". */
export function shouldAttachDebugger(config: DevToolsLaunchConfig | undefined): boolean {
    return config?.noDebug !== true;
}

/** Leave automatic launches to the CLI; an explicit mode is passed through as-is. */
export function devToolsSpawnArgs(config: DevToolsLaunchConfig | undefined): string[] {
    const mode = devToolsMode(config);
    return mode ? ['--devtools', mode] : [];
}

/**
 * Why the CLI refused an explicit DevTools request because the app isn't WinUI 3, or undefined.
 * Catches what the pre-launch check left to the CLI; the CLI names no error code, only this text.
 */
export function unsupportedAppTypeReason(spawnArgs: string[], failure: string): string | undefined {
    const index = spawnArgs.indexOf('--devtools');
    if (index === -1 || spawnArgs[index + 1] === 'off') { return undefined; }
    const match = /^DevTools requires WinUI 3;\s*(.+)$/is.exec(failure.trim());
    if (!match) { return undefined; }
    // The toast text can be cut short, so the "Run with --devtools off" advice may be partly or wholly missing.
    const reason = match[1].split(/\.\s+Run with\b/i)[0].replace(/[.\u2026\s]+$/, '');
    return reason || undefined;
}

/** The same launch with DevTools turned off. */
export function withDevToolsOff(spawnArgs: string[]): string[] {
    const index = spawnArgs.indexOf('--devtools');
    if (index === -1) { return [...spawnArgs, '--devtools', 'off']; }
    const next = [...spawnArgs];
    next[index + 1] = 'off';
    return next;
}
const PROJECT_FILE = /\.(csproj|vcxproj|sln|slnx)$/i;

/**
 * The launched project's folder, where its XAML lives; the workspace may hold another copy of it.
 * A build-output folder has no project, so the workspace stays the root.
 */
export function devToolsSourceRoot(cwd: string, input: string, project?: string): string {
    const target = path.resolve(cwd, input);
    const selected = project ? selectedProject(cwd, target, project) : undefined;
    if (selected) { return path.dirname(selected); }
    if (PROJECT_FILE.test(target)) { return path.dirname(target); }
    try {
        if (fs.readdirSync(target).some(name => PROJECT_FILE.test(name))) { return target; }
    } catch { /* not a folder */ }
    return cwd;
}

/** The project `--project` names, by name or path, among the solution's members or in the input folder. */
function selectedProject(cwd: string, target: string, project: string): string | undefined {
    const isSolution = /\.(sln|slnx)$/i.test(target);
    const base = isSolution ? path.dirname(target) : target;
    let members: string[] = [];
    if (isSolution) {
        try {
            members = parseSolutionProjectPaths(fs.readFileSync(target, 'utf8'), target)
                .map(member => path.resolve(base, member.replace(/[\\/]/g, path.sep)));
        } catch { /* unreadable: fall back to the paths below */ }
    }
    const name = path.basename(project).replace(/\.(csproj|vcxproj)$/i, '').toLowerCase();
    const byPath = [path.resolve(base, project), path.resolve(cwd, project)];
    const member = members.find(m => byPath.some(p => p.toLowerCase() === m.toLowerCase()))
        ?? members.find(m => path.basename(m).replace(/\.(csproj|vcxproj)$/i, '').toLowerCase() === name);
    if (member) { return member; }
    return [...byPath, path.join(base, project, path.basename(project) + '.csproj')]
        .find(candidate => PROJECT_FILE.test(candidate) && fs.existsSync(candidate));
}

import * as fsp from 'fs/promises';
import * as path from 'path';
import { execFile } from 'child_process';
import { createDotnetChildEnvironment, resolveDotnetCommand } from '../xaml/dotnetRuntime';
import { walkDirectoryTree } from '../directory-walk';
import {
    classifyOfferableProjects, readDirectoryProjectPaths, readDirectorySolutionPaths, readSolutionProjectPaths,
} from '../run-target';

/**
 * The CLI's answer to an explicit DevTools request, worked out before launch so a non-WinUI app
 * starts without DevTools instead of failing. `other` only where the CLI refuses; else `unknown`.
 */
export type AppFrameworkCheck =
    | { kind: 'other'; description: string }
    | { kind: 'unknown' };

/** What the CLI reads from MSBuild to decide whether a project is WPF or Windows Forms only. */
export interface ProjectFacts {
    properties: Record<string, string | undefined>;
    items: Record<string, { FrameworkReferenceName?: string }[] | undefined>;
}
export type ProjectEvaluator = (projectFile: string) => Promise<ProjectFacts | undefined>;

const UNKNOWN: AppFrameworkCheck = { kind: 'unknown' };
const isTrue = (value: string | undefined) => value?.trim().toLowerCase() === 'true';
const FRAMEWORK_REFERENCES = new Set([
    'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App',
    'Microsoft.WindowsDesktop.App.WPF', 'Microsoft.WindowsDesktop.App.WindowsForms',
]);

/** The same MSBuild properties and items the CLI evaluates (ProjectRunService.ReadDevToolsUnsupportedFramework). */
export const evaluateWithMsBuild: ProjectEvaluator = projectFile => new Promise(resolve => {
    // The same absolute dotnet the XAML language service uses, never one found relative to the project.
    const dotnet = resolveDotnetCommand();
    if (!dotnet) { resolve(undefined); return; }
    execFile(dotnet, ['msbuild', projectFile, '-nologo',
        '-getProperty:UseWinUI', '-getProperty:UseWPF', '-getProperty:UseWindowsForms',
        '-getProperty:MicrosoftWindowsAppSDKPackageDir',
        '-getItem:PackageReference', '-getItem:ProjectReference', '-getItem:Reference'],
    { windowsHide: true, timeout: 60_000, env: createDotnetChildEnvironment(dotnet) }, (error, stdout) => {
        try {
            const json = JSON.parse(stdout);
            resolve(error ? undefined : { properties: json.Properties ?? {}, items: json.Items ?? {} });
        } catch { resolve(undefined); }
    });
});

/**
 * The CLI refuses a project only when it is WPF or Windows Forms and nothing in it could bring in
 * WinUI: no UseWinUI, no Windows App SDK, and no package, project or non-framework references.
 */
export function unsupportedFramework(facts: ProjectFacts): 'WPF' | 'Windows Forms' | undefined {
    const { properties, items } = facts;
    if (isTrue(properties.UseWinUI) || (properties.MicrosoftWindowsAppSDKPackageDir ?? '').trim()) { return undefined; }
    for (const name of ['PackageReference', 'ProjectReference', 'Reference']) {
        const list = items[name];
        if (!list) { return undefined; }
        const counted = name === 'Reference'
            ? list.filter(item => !FRAMEWORK_REFERENCES.has(item.FrameworkReferenceName ?? ''))
            : list;
        if (counted.length > 0) { return undefined; }
    }
    if (isTrue(properties.UseWPF)) { return 'WPF'; }
    if (isTrue(properties.UseWindowsForms)) { return 'Windows Forms'; }
    return undefined;
}

async function checkProject(projectFile: string, evaluate: ProjectEvaluator): Promise<AppFrameworkCheck> {
    // The CLI never refuses C++ projects or file-based apps.
    if (path.extname(projectFile).toLowerCase() !== '.csproj') { return UNKNOWN; }
    const facts = await evaluate(projectFile);
    const framework = facts && unsupportedFramework(facts);
    return framework
        ? { kind: 'other', description: `'${path.basename(projectFile)}' is a ${framework}-only project` }
        : UNKNOWN;
}

/** Upper bound on folders searched in a build output, so a huge tree defers to the CLI instead of stalling F5. */
const OUTPUT_SEARCH_MAX_FOLDERS = 2000;

/**
 * The CLI's own test for a build output folder (WinUIOutputDetector): a build recipe or resource
 * index at the top, or WinUI binaries or compiled XAML anywhere inside. A search that can't
 * finish leaves the decision to the CLI, which treats an incomplete scan as possibly WinUI.
 */
export async function checkOutputFolder(folder: string): Promise<AppFrameworkCheck> {
    let entries: string[];
    try { entries = await fsp.readdir(folder); } catch { return UNKNOWN; }
    if (entries.some(entry => /\.build\.appxrecipe$/i.test(entry) || /\.pri$/i.test(entry))) { return UNKNOWN; }
    let found = false;
    let folders = 0;
    let unfinished = false;
    await walkDirectoryTree(folder, (_dir, dirents) => {
        if (++folders > OUTPUT_SEARCH_MAX_FOLDERS) { unfinished = true; return 'stop'; }
        found = dirents.some(entry => entry.isFile()
            && (/^microsoft\.(winui|ui\.xaml|windowsappruntime\.bootstrap)\.dll$/i.test(entry.name) || /\.xbf$/i.test(entry.name)));
        return found ? 'stop' : 'descend';
    });
    return found || unfinished
        ? UNKNOWN
        : { kind: 'other', description: `'${path.basename(folder)}' doesn't contain a WinUI 3 app` };
}

/**
 * The .csproj the CLI will build: the chosen one, matched from the solution's folder as the CLI
 * does, or the only runnable app. Anything less certain is the CLI's to resolve.
 */
async function projectToCheck(members: string[], project: string | undefined, baseDir: string): Promise<string | undefined> {
    if (project) {
        const wanted = project.replace(/[\\/]/g, path.sep).toLowerCase();
        const full = path.resolve(baseDir, wanted).toLowerCase();
        return members.find(member => {
            const candidate = member.toLowerCase();
            return candidate === full
                || candidate.endsWith(path.sep + wanted)
                || path.basename(candidate) === wanted
                || path.parse(candidate).name === wanted;
        });
    }
    const apps = (await classifyOfferableProjects(members)).filter(entry => entry.runnability === 'app');
    return apps.length === 1 ? apps[0].path : undefined;
}

async function checkMembers(members: string[], project: string | undefined, baseDir: string,
    evaluate: ProjectEvaluator): Promise<AppFrameworkCheck> {
    const chosen = await projectToCheck(members, project, baseDir);
    return chosen ? checkProject(chosen, evaluate) : UNKNOWN;
}

export async function checkAppFramework(
    input: string, project?: string, evaluate: ProjectEvaluator = evaluateWithMsBuild,
): Promise<AppFrameworkCheck> {
    if (project && path.isAbsolute(project)) { return checkProject(project, evaluate); }
    const extension = path.extname(input).toLowerCase();
    if (['.csproj', '.vcxproj', '.cs'].includes(extension)) { return checkProject(input, evaluate); }
    if (extension === '.sln' || extension === '.slnx') {
        return checkMembers(await readSolutionProjectPaths(input), project, path.dirname(input), evaluate);
    }

    let entries: string[];
    try { entries = await fsp.readdir(input); } catch { return UNKNOWN; }
    const solutions = await readDirectorySolutionPaths(input);
    // Several solutions (such as App.sln beside App.slnx mid-migration) are the CLI's to choose between.
    if (solutions.length > 1) { return UNKNOWN; }
    if (solutions.length === 1) {
        return checkMembers(await readSolutionProjectPaths(solutions[0]), project, input, evaluate);
    }
    const projects = await readDirectoryProjectPaths(input);
    if (projects.length > 0) { return checkMembers(projects, project, input, evaluate); }
    // A C++ project folder is project mode too, which the CLI never refuses.
    if (entries.some(entry => /\.vcxproj$/i.test(entry))) { return UNKNOWN; }
    return checkOutputFolder(input);
}
import * as fsp from 'fs/promises';
import * as path from 'path';
import { execFile } from 'child_process';
import { createDotnetChildEnvironment, resolveDotnetCommand } from '../xaml/dotnetRuntime';
import { walkDirectoryTree } from '../directory-walk';
import {
    classifyOfferableProjects, NATIVE_PROJECT_FILE_EXTENSIONS, PROJECT_FILE_EXTENSIONS, readDirectoryProjectPaths,
    readDirectorySolutionPaths, readSolutionProjectPaths,
} from '../run-target';

/**
 * Whether a run target is a WinUI 3 app, checked before launch so an explicit DevTools
 * request for any other app starts it without DevTools. `unknown` leaves the call to the
 * CLI; it is returned whenever this check can't be as sure as the CLI would be.
 */
export type AppFrameworkCheck =
    | { kind: 'winui' }
    | { kind: 'other'; description: string }
    | { kind: 'unknown' };

export interface UiFrameworkProperties { UseWinUI?: string; UseWPF?: string; UseWindowsForms?: string }
export type PropertyEvaluator = (projectFile: string) => Promise<UiFrameworkProperties | undefined>;

const UNKNOWN: AppFrameworkCheck = { kind: 'unknown' };
const PROJECT_EXTENSIONS = ['.csproj', '.vcxproj', '.cs'];
const isTrueText = (text: string, property: string) =>
    new RegExp(`<${property}(?:\\s[^>]*)?>\\s*true\\s*</${property}>`, 'i').test(text);
const isTrue = (value: string | undefined) => value?.trim().toLowerCase() === 'true';

async function readText(file: string): Promise<string | undefined> {
    try { return await fsp.readFile(file, 'utf8'); } catch { return undefined; }
}

/** The same MSBuild evaluation the CLI uses, so imports and Directory.Build.props count. */
export const evaluateWithMsBuild: PropertyEvaluator = projectFile => new Promise(resolve => {
    // The same absolute dotnet the XAML language service uses, never one found relative to the project.
    const dotnet = resolveDotnetCommand();
    if (!dotnet) { resolve(undefined); return; }
    execFile(dotnet, ['msbuild', projectFile, '-nologo',
        '-getProperty:UseWinUI', '-getProperty:UseWPF', '-getProperty:UseWindowsForms'],
    { windowsHide: true, timeout: 60_000, env: createDotnetChildEnvironment(dotnet) }, (error, stdout) => {
        try { resolve(error ? undefined : JSON.parse(stdout).Properties); } catch { resolve(undefined); }
    });
});

export async function checkProjectFramework(projectFile: string, evaluate: PropertyEvaluator): Promise<AppFrameworkCheck> {
    const name = path.basename(projectFile);
    const extension = path.extname(projectFile).toLowerCase();
    const content = await readText(projectFile);
    if (content === undefined) { return UNKNOWN; }

    if (extension === '.cs') { return checkFileBasedApp(projectFile, name, content); }
    if (extension === '.vcxproj') {
        if (/Include="[^"]+\.xaml"/i.test(content)) { return { kind: 'winui' }; }
        // XAML pages can come from a shared items project; the CLI can tell, so let it decide.
        if (/\.vcxitems"/i.test(content)) { return UNKNOWN; }
        return { kind: 'other', description: `'${name}' has no XAML pages` };
    }
    if (isTrueText(content, 'UseWinUI')) { return { kind: 'winui' }; }

    const properties = await evaluate(projectFile) ?? {
        UseWPF: isTrueText(content, 'UseWPF') ? 'true' : '',
        UseWindowsForms: isTrueText(content, 'UseWindowsForms') ? 'true' : '',
    };
    if (isTrue(properties.UseWinUI)) { return { kind: 'winui' }; }
    if (isTrue(properties.UseWPF)) { return { kind: 'other', description: `'${name}' is a WPF project` }; }
    if (isTrue(properties.UseWindowsForms)) { return { kind: 'other', description: `'${name}' is a Windows Forms project` }; }
    return { kind: 'other', description: `'${name}' isn't a WinUI 3 project` };
}

/**
 * A .cs file-based app is WinUI 3 when it sets UseWinUI, in the file or a Directory.Build.props
 * above it. Reactor's single-file template does this with `#:property UseWinUI=true`.
 */
async function checkFileBasedApp(file: string, name: string, content: string): Promise<AppFrameworkCheck> {
    if (/^#:property\s+UseWinUI\s*=\s*true\s*$/im.test(content)) { return { kind: 'winui' }; }
    for (let dir = path.dirname(file); ; dir = path.dirname(dir)) {
        const props = await readText(path.join(dir, 'Directory.Build.props'));
        if (props !== undefined && isTrueText(props, 'UseWinUI')) { return { kind: 'winui' }; }
        if (path.dirname(dir) === dir) { break; }
    }
    return { kind: 'other', description: `'${name}' is a .NET file-based app that doesn't use WinUI 3` };
}

/** Upper bound on folders searched in a build output, so a huge tree defers to the CLI instead of stalling F5. */
const OUTPUT_SEARCH_MAX_FOLDERS = 2000;

/**
 * The CLI's own test for a build output folder (WinUIOutputDetector): a build recipe or resource
 * index at the top, or WinUI binaries or compiled XAML anywhere inside. Native apps can keep
 * their XAML in resources.pri. A search that can't finish leaves the decision to the CLI.
 */
export async function checkOutputFolder(folder: string): Promise<AppFrameworkCheck> {
    const name = path.basename(folder);
    let entries: string[];
    try { entries = await fsp.readdir(folder); } catch { return UNKNOWN; }
    if (entries.some(entry => /\.build\.appxrecipe$/i.test(entry) || /\.pri$/i.test(entry))) { return { kind: 'winui' }; }
    let found = false;
    let folders = 0;
    let unfinished = false;
    await walkDirectoryTree(folder, (_dir, dirents) => {
        if (++folders > OUTPUT_SEARCH_MAX_FOLDERS) { unfinished = true; return 'stop'; }
        found = dirents.some(entry => entry.isFile()
            && (/^microsoft\.(winui|ui\.xaml|windowsappruntime\.bootstrap)\.dll$/i.test(entry.name) || /\.xbf$/i.test(entry.name)));
        return found ? 'stop' : 'descend';
    });
    if (found) { return { kind: 'winui' }; }
    return unfinished ? UNKNOWN : { kind: 'other', description: `'${name}' doesn't contain a WinUI 3 app` };
}

/**
 * The project `winapp run` will build: the chosen one, or the solution's single app. A chosen
 * project is matched the way the CLI does, from the solution's folder; one that matches no
 * member is the CLI's to resolve, so nothing is checked.
 */
async function projectsToCheck(members: string[], project: string | undefined, baseDir: string): Promise<string[]> {
    if (project) {
        const wanted = project.replace(/[\\/]/g, path.sep).toLowerCase();
        const full = path.resolve(baseDir, wanted).toLowerCase();
        const match = members.find(member => {
            const candidate = member.toLowerCase();
            return candidate === full
                || candidate.endsWith(path.sep + wanted)
                || path.basename(candidate) === wanted
                || path.parse(candidate).name === wanted;
        });
        return match ? [match] : [];
    }
    if (members.length <= 1) { return members; }
    const offerable = await classifyOfferableProjects(members);
    const apps = offerable.filter(entry => entry.runnability === 'app');
    return (apps.length === 1 ? apps : offerable).map(entry => entry.path);
}

async function checkMembers(container: string, baseDir: string, members: string[], project: string | undefined,
    evaluate: PropertyEvaluator): Promise<AppFrameworkCheck> {
    const candidates = await projectsToCheck(members, project, baseDir);
    // Nothing this check can read is the CLI's to judge, not proof the app isn't WinUI 3.
    if (candidates.length === 0) { return UNKNOWN; }
    const checks = await Promise.all(candidates.map(candidate => checkProjectFramework(candidate, evaluate)));
    // With several possible apps, any WinUI 3 one may be the app the CLI runs.
    if (checks.some(check => check.kind !== 'other')) { return checks.find(check => check.kind === 'winui') ?? UNKNOWN; }
    return candidates.length === 1 ? checks[0] : { kind: 'other', description: `'${container}' has no WinUI 3 app` };
}

/** Every app project in a solution, C++ included; the run picker reads only .NET members. */
function solutionMembers(solution: string): Promise<string[]> {
    return readSolutionProjectPaths(solution, [...PROJECT_FILE_EXTENSIONS, ...NATIVE_PROJECT_FILE_EXTENSIONS]);
}

export async function checkAppFramework(
    input: string, project?: string, evaluate: PropertyEvaluator = evaluateWithMsBuild,
): Promise<AppFrameworkCheck> {
    if (project && PROJECT_EXTENSIONS.includes(path.extname(project).toLowerCase()) && path.isAbsolute(project)) {
        return checkProjectFramework(project, evaluate);
    }
    const extension = path.extname(input).toLowerCase();
    if (PROJECT_EXTENSIONS.includes(extension)) { return checkProjectFramework(input, evaluate); }
    if (extension === '.sln' || extension === '.slnx') {
        return checkMembers(path.basename(input), path.dirname(input), await solutionMembers(input), project, evaluate);
    }

    let entries: string[];
    try { entries = await fsp.readdir(input); } catch { return UNKNOWN; }
    const solutions = await readDirectorySolutionPaths(input);
    // Several solutions (such as App.sln beside App.slnx mid-migration) are the CLI's to choose between.
    if (solutions.length > 1) { return UNKNOWN; }
    if (solutions.length === 1) {
        return checkMembers(path.basename(solutions[0]), input, await solutionMembers(solutions[0]), project, evaluate);
    }
    const projects = [
        ...await readDirectoryProjectPaths(input),
        ...entries.filter(entry => /\.vcxproj$/i.test(entry)).map(entry => path.join(input, entry)),
    ];
    if (projects.length > 0) { return checkMembers(path.basename(input), input, projects, project, evaluate); }
    return checkOutputFolder(input);
}

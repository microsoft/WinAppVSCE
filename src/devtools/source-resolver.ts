/**
 * Resolves DevTools source references (packaged `ms-appx:///` URIs or build-machine paths) to
 * workspace files, since neither form is guaranteed to be openable as reported.
 */

import * as path from 'path';

/** Prefer the project that built the running exe, then the project matching the app name, then a single project. */
export function matchSourceRoot(projects: string[], processName?: string, exePath?: string): string | undefined {
    if (exePath) {
        const exe = path.resolve(exePath).toLowerCase();
        const owners = projects
            .map(project => path.dirname(path.resolve(project)))
            .filter(folder => exe.startsWith(folder.toLowerCase() + path.sep));
        if (owners.length > 0) {
            const deepest = Math.max(...owners.map(folder => folder.length));
            const best = [...new Set(owners.filter(folder => folder.length === deepest).map(f => f.toLowerCase()))];
            if (best.length === 1) { return owners.find(folder => folder.toLowerCase() === best[0]); }
        }
    }
    const matching = processName
        ? projects.filter(project => path.basename(project, path.extname(project)).toLowerCase()
            === processName.toLowerCase())
        : [];
    if (matching.length === 1) { return path.dirname(matching[0]); }
    if (projects.length === 1) { return path.dirname(projects[0]); }
    return undefined;
}

export interface SourceRootChoice { label: string; description: string; root: string }

/** A quick read of a project file; MSBuild evaluation is too slow for a picker. */
export function looksLikeWinUI(projectText: string): boolean {
    return /<UseWinUI>\s*true\s*<\/UseWinUI>/i.test(projectText) || /Microsoft\.WindowsAppSDK/i.test(projectText);
}

/** WinUI projects first, then other projects, then workspace folders that aren't already a project's folder. */
export function sourceRootChoices(projects: string[], folders: { name: string; path: string }[],
    readProject: (file: string) => string | undefined): SourceRootChoice[] {
    const entries = projects.map(project => ({
        label: path.basename(project),
        root: path.dirname(project),
        winui: looksLikeWinUI(readProject(project) ?? ''),
    }));
    const ordered = [...entries.filter(e => e.winui), ...entries.filter(e => !e.winui)];
    const taken = new Set(ordered.map(e => e.root.toLowerCase()));
    return [
        ...ordered.map(e => ({ label: e.label, description: e.winui ? e.root : e.root + ' (not a WinUI project)', root: e.root })),
        ...folders.filter(folder => !taken.has(folder.path.toLowerCase()))
            .map(folder => ({ label: folder.name, description: folder.path, root: folder.path })),
    ];
}

/** The folder the engine already reports for an app, from its "already uses the project folder" refusal. */
export function existingSourceRoot(message: string): string | undefined {
    const match = /already uses the project folder (.+?)\.?\s*$/i.exec(message.trim());
    return match?.[1]?.trim() || undefined;
}

/** Strips the packaging scheme from a DevTools source reference. */
export function stripSourceScheme(reference: string): string {
    const trimmed = reference.trim();
    const match = /^ms-appx(?:-web)?:\/\/\/?(.*)$/i.exec(trimmed);
    if (match) {
        return match[1];
    }
    return trimmed;
}

/** True when the reference is already an absolute local path. */
export function isAbsoluteLocalPath(reference: string): boolean {
    return /^[a-zA-Z]:[\\/]/.test(reference) || reference.startsWith('\\\\');
}

/**
 * Candidate workspace-relative paths for a source reference, most specific first. The bare file name
 * is a fallback because XAML in a subfolder is sometimes flattened at package time.
 */
export function sourceCandidates(reference: string): string[] {
    const stripped = stripSourceScheme(reference).replace(/\//g, path.sep);
    if (!stripped) { return []; }

    const candidates: string[] = [stripped];
    const baseName = path.basename(stripped);
    if (baseName && baseName !== stripped) {
        candidates.push(baseName);
    }
    return candidates;
}

/**
 * Converts a 1-based protocol line number to the 0-based position VS Code uses.
 *
 * The engine omits the line when it could not resolve one, and some paths
 * report 0 to mean "file but no position"; both collapse to the file start.
 */
export function toZeroBasedPosition(line: number | undefined, column: number | undefined): { line: number; column: number } {
    const resolvedLine = typeof line === 'number' && line > 0 ? line - 1 : 0;
    const resolvedColumn = typeof column === 'number' && column > 0 ? column - 1 : 0;
    return { line: resolvedLine, column: resolvedColumn };
}

/** WinUI's own template markup, which is not a file the app has; an app's own Themes\Generic.xaml is. */
export function isFrameworkXaml(file: string | undefined): boolean {
    const name = String(file ?? '');
    return /(^|[\\/])Microsoft\.UI\.Xaml[\\/]/i.test(name) || /^(ms-appx:\/\/\/)?(themeresources|generic)\.xaml$/i.test(name);
}

/**
 * Why an element's authored values ({x:Bind}, {ThemeResource}) can't be shown, worded as the native window does
 * (DevToolsWindow.PaneRows.inc AuthoredUnavailableReason); undefined when they can.
 */
export function authoredUnavailableNote(state: string | undefined, sourceFile: string | undefined, appReportsSource: boolean): string | undefined {
    if (!state || state === 'available' || state === 'csharp') { return undefined; }
    if (sourceFile && isFrameworkXaml(sourceFile)) {
        return `${path.basename(sourceFile.replace(/^[a-z-]+:\/\/\/?/i, ''))} is framework XAML, not your app's, so there is no authored `
            + 'source to read for this element. Authored values ({x:Bind}, {ThemeResource}) are shown for elements your app declares.';
    }
    switch (state) {
        case 'noSourceInfo':
            return appReportsSource
                ? 'The runtime reported no XAML source location for this element, so its authored values can\'t be shown. '
                    + 'An element created from a template or in code has no authored line.'
                : 'XAML source info isn\'t available in this app, so authored values ({x:Bind}, {ThemeResource}) can\'t be shown. '
                    + 'Launch it with DevTools from the start (F5); a Release build also needs -p:DisableXbfLineInfo=false.';
        case 'noFile':
            return 'The app\'s XAML source file couldn\'t be opened, so authored values ({x:Bind}, {ThemeResource}) can\'t be shown. '
                + 'A value an {x:Bind} sets appears as Local.';
        case 'stale':
            return 'The XAML on disk changed after the app was built, so its authored values are hidden. Rebuild to see them again.';
        case 'unavailable':
            return 'The source location doesn\'t identify one XAML declaration, so authored values are hidden rather than '
                + 'attributed to a different element.';
        case 'unverifiedBuild':
            return 'The build output, source and deployed XAML couldn\'t be verified together. Check the XAML before editing.';
        case 'likely':
            return 'The likely declaration is shown for review, but its authored values aren\'t treated as verified.';
        default:
            return 'Authored values ({x:Bind}, {ThemeResource}) can\'t be shown for this element.';
    }
}

/**
 * The data template a 1-based XAML position sits in, if any. The app makes one element from it per item,
 * so a live edit there changes one instance, not the template.
 */
export function enclosingDataTemplate(xaml: string, line: number, column = 1): string | undefined {
    const lines = xaml.split(/\r?\n/);
    if (line < 1 || line > lines.length) { return undefined; }
    let offset = column - 1;
    for (let i = 0; i < line - 1; i++) { offset += lines[i].length + 1; }
    // Comments may hold markup; blank them out without moving offsets.
    const text = xaml.replace(/\r\n/g, '\n').slice(0, offset).replace(/<!--[\s\S]*?(-->|$)/g, c => ' '.repeat(c.length));
    const open: string[] = [];
    const tag = /<(\/?)([\w:.]+)(?:\s+[^\s=/>]+\s*=\s*(?:"[^"]*"|'[^']*'))*\s*(\/?)>/g;
    for (let match = tag.exec(text); match; match = tag.exec(text)) {
        if (match[1]) {
            const at = open.lastIndexOf(match[2]);
            if (at !== -1) { open.length = at; }
        } else if (!match[3]) {
            open.push(match[2]);
        }
    }
    return [...open].reverse().find(name => /(^|[:.])(Hierarchical)?DataTemplate$/.test(name));
}

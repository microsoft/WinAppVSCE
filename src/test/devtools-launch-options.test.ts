import { test } from 'node:test';
import * as assert from 'assert';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import {
    devToolsConfigError, devToolsSourceRoot, devToolsSpawnArgs, requestsDevTools, shouldAttachDebugger, shouldUseDevTools, unsupportedAppTypeReason, withDevToolsOff,
} from '../devtools/launch-options';
import { checkAppFramework, unsupportedFramework, type ProjectEvaluator, type ProjectFacts } from '../devtools/app-framework';

test('an omitted devTools leaves the choice to the CLI default', () => {
    for (const config of [undefined, {}, { noDebug: true }]) {
        assert.deepStrictEqual(devToolsSpawnArgs(config), []);
        assert.strictEqual(shouldUseDevTools(config), true);
        assert.strictEqual(requestsDevTools(config), false);
    }
});

test('devTools passes its mode straight to winapp run --devtools', () => {
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'on' }), ['--devtools', 'on']);
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'headless' }), ['--devtools', 'headless']);
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'off' }), ['--devtools', 'off']);
    assert.strictEqual(shouldUseDevTools({ devTools: 'off' }), false);
    assert.strictEqual(requestsDevTools({ devTools: 'headless' }), true);
    assert.strictEqual(requestsDevTools({ devTools: 'off' }), false);
});

test('a mode in another case or with spaces is still that mode', () => {
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'On' }), ['--devtools', 'on']);
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'headless ' }), ['--devtools', 'headless']);
    assert.strictEqual(shouldUseDevTools({ devTools: ' OFF' }), false);
    assert.strictEqual(devToolsConfigError({ devTools: 'On' }), undefined);
    assert.strictEqual(devToolsConfigError({}), undefined);
});

test('any other devTools value is a launch.json error naming the valid modes', () => {
    for (const devTools of [true, 'none', 1, '', null]) {
        assert.match(devToolsConfigError({ devTools }) ?? '', /"devTools" must be one of "on", "headless", "off"/, `devTools: ${JSON.stringify(devTools)}`);
        assert.deepStrictEqual(devToolsSpawnArgs({ devTools }), [], `devTools: ${JSON.stringify(devTools)}`);
    }
});

test('noDebug suppresses only the debugger, and only for a literal true', () => {
    assert.strictEqual(shouldAttachDebugger({}), true);
    assert.strictEqual(shouldAttachDebugger({ noDebug: true }), false);
    for (const value of ['true', 1, false]) {
        assert.strictEqual(shouldAttachDebugger({ noDebug: value as never }), true);
    }
    assert.deepStrictEqual(devToolsSpawnArgs({ noDebug: true, devTools: 'on' }), ['--devtools', 'on']);
});

function tempTree(files: Record<string, string>): string {
    const root = fs.mkdtempSync(path.join(os.tmpdir(), 'winapp-framework-'));
    for (const [name, content] of Object.entries(files)) {
        fs.mkdirSync(path.dirname(path.join(root, name)), { recursive: true });
        fs.writeFileSync(path.join(root, name), content);
    }
    return root;
}

const wpfOnly: ProjectFacts = {
    properties: { UseWPF: 'true' },
    items: { PackageReference: [], ProjectReference: [], Reference: [] },
};

// Stands in for `dotnet msbuild -getProperty/-getItem`, keyed by project file name.
const evaluated = (byName: Record<string, ProjectFacts>): ProjectEvaluator =>
    async file => byName[path.basename(file)];

test('a project is refused only when the CLI would refuse it: WPF or Windows Forms with nothing that could bring in WinUI', () => {
    assert.strictEqual(unsupportedFramework(wpfOnly), 'WPF');
    assert.strictEqual(unsupportedFramework({ ...wpfOnly, properties: { UseWindowsForms: 'true' } }), 'Windows Forms');
    assert.strictEqual(unsupportedFramework({ ...wpfOnly, properties: { UseWPF: 'true', UseWinUI: 'true' } }), undefined);
    assert.strictEqual(unsupportedFramework({ ...wpfOnly, properties: { UseWPF: 'true', MicrosoftWindowsAppSDKPackageDir: 'C:\\pkg\\' } }), undefined);
    for (const name of ['PackageReference', 'ProjectReference', 'Reference']) {
        assert.strictEqual(unsupportedFramework({ ...wpfOnly, items: { ...wpfOnly.items, [name]: [{}] } }), undefined, `a ${name} can host WinUI`);
    }
    assert.strictEqual(unsupportedFramework({ ...wpfOnly, items: { ...wpfOnly.items, Reference: [{ FrameworkReferenceName: 'Microsoft.WindowsDesktop.App.WPF' }] } }),
        'WPF', 'a framework reference is not a WinUI host');
    assert.strictEqual(unsupportedFramework({ ...wpfOnly, items: { PackageReference: [], ProjectReference: [] } }), undefined, 'missing reference data is not proof');
    assert.strictEqual(unsupportedFramework({ properties: {}, items: wpfOnly.items }), undefined, 'a console app is not refused');
});

test('the pre-launch check names a WPF-only app and leaves everything else to the CLI', async t => {
    const root = tempTree({
        'Wpf/Wpf.csproj': '<Project />',
        'Hosting/Hosting.csproj': '<Project />',
        'Broken/Broken.csproj': '<Project />',
        'Native/App.vcxproj': '<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>',
        'Single/App.cs': 'Console.WriteLine();',
    });
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    const evaluate = evaluated({
        'Wpf.csproj': wpfOnly,
        'Hosting.csproj': { ...wpfOnly, items: { ...wpfOnly.items, PackageReference: [{}] } },
    });
    assert.deepStrictEqual(await checkAppFramework(path.join(root, 'Wpf', 'Wpf.csproj'), undefined, evaluate),
        { kind: 'other', description: "'Wpf.csproj' is a WPF-only project" });
    for (const input of ['Hosting/Hosting.csproj', 'Broken/Broken.csproj', 'Native/App.vcxproj', 'Native', 'Single/App.cs']) {
        assert.deepStrictEqual(await checkAppFramework(path.join(root, input), undefined, evaluate), { kind: 'unknown' }, input);
    }
});

test('a build output folder is refused only when it has none of the markers the CLI looks for', async t => {
    const root = tempTree({
        'Pri/App.exe': '', 'Pri/resources.pri': '',
        'Recipe/App.exe': '', 'Recipe/App.build.appxrecipe': '',
        'Nested/App.exe': '', 'Nested/Views/Page.xbf': '',
        'Bootstrap/App.exe': '', 'Bootstrap/Microsoft.WindowsAppRuntime.Bootstrap.dll': '',
        'Wpf/App.exe': '', 'Wpf/App.dll': '', 'Wpf/runtimes/win/native.dll': '',
    });
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    for (const folder of ['Pri', 'Recipe', 'Nested', 'Bootstrap']) {
        assert.deepStrictEqual(await checkAppFramework(path.join(root, folder), undefined, evaluated({})), { kind: 'unknown' }, folder);
    }
    assert.deepStrictEqual(await checkAppFramework(path.join(root, 'Wpf'), undefined, evaluated({})),
        { kind: 'other', description: "'Wpf' doesn't contain a WinUI 3 app" });
});

test('a solution is judged by the one project the CLI will build, chosen or inferred', async t => {
    const entry = (name: string, member: string) =>
        `Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "${name}", "${member}", "{00000000-0000-0000-0000-000000000000}"\nEndProject`;
    const app = '<Project><PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup></Project>';
    const library = '<Project><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Project>';
    const root = tempTree({
        'One/App.sln': [entry('Wpf', 'Wpf\\Wpf.csproj'), entry('Lib', 'Lib\\Lib.csproj')].join('\n'),
        'One/Wpf/Wpf.csproj': app, 'One/Lib/Lib.csproj': library,
        'Two/App.sln': [entry('Wpf', 'Wpf\\Wpf.csproj'), entry('Other', 'Other\\Other.csproj')].join('\n'),
        'Two/Wpf/Wpf.csproj': app, 'Two/Other/Other.csproj': app,
        'Pair/App.sln': entry('Wpf', 'Wpf\\Wpf.csproj'), 'Pair/App.slnx': '<Solution><Project Path="Wpf/Wpf.csproj" /></Solution>',
        'Pair/Wpf/Wpf.csproj': app,
    });
    t.after(() => fs.rmSync(root, { recursive: true, force: true }));
    const evaluate = evaluated({ 'Wpf.csproj': wpfOnly, 'Other.csproj': wpfOnly });
    assert.strictEqual((await checkAppFramework(path.join(root, 'One', 'App.sln'), undefined, evaluate)).kind, 'other');
    assert.strictEqual((await checkAppFramework(path.join(root, 'One'), undefined, evaluate)).kind, 'other');
    assert.strictEqual((await checkAppFramework(path.join(root, 'Two', 'App.sln'), undefined, evaluate)).kind, 'unknown', 'two apps: the CLI chooses');
    assert.strictEqual((await checkAppFramework(path.join(root, 'Two', 'App.sln'), 'Wpf\\Wpf.csproj', evaluate)).kind, 'other');
    assert.strictEqual((await checkAppFramework(path.join(root, 'Two', 'App.sln'), 'Missing.csproj', evaluate)).kind, 'unknown');
    assert.strictEqual((await checkAppFramework(path.join(root, 'Pair'), undefined, evaluate)).kind, 'unknown', 'App.sln beside App.slnx');
    assert.strictEqual((await checkAppFramework(path.join(os.tmpdir(), 'winapp-missing-input'), undefined, evaluate)).kind, 'unknown');
});

test('a CLI refusal for the app type turns DevTools off for one relaunch, and nothing else does', () => {
    const args = ['run', 'App.csproj', '--devtools', 'on'];
    assert.strictEqual(unsupportedAppTypeReason(args,
        "DevTools requires WinUI 3; 'App.csproj' is a WPF-only project. Run with --devtools off to start the app without DevTools."),
    "'App.csproj' is a WPF-only project");
    assert.strictEqual(unsupportedAppTypeReason(args, "DevTools requires WinUI 3; 'C:\\out' does not contain a WinUI 3 app. Run with --dev\u2026"),
        "'C:\\out' does not contain a WinUI 3 app", 'a message cut short still names the reason');
    assert.strictEqual(unsupportedAppTypeReason(args, 'Build failed.'), undefined);
    assert.strictEqual(unsupportedAppTypeReason(['run', 'App.csproj', '--devtools', 'off'], 'DevTools requires WinUI 3; x.'), undefined);
    assert.deepStrictEqual(withDevToolsOff(args), ['run', 'App.csproj', '--devtools', 'off']);
});

test('the source root is the launched project folder, not the workspace', t => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'devtools-root-'));
    t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
    const app = path.join(dir, 'My App \u00dcn\u00efcode');
    const output = path.join(app, 'bin', 'Debug');
    fs.mkdirSync(output, { recursive: true });
    fs.writeFileSync(path.join(app, 'App.csproj'), '<Project />');
    assert.equal(devToolsSourceRoot(dir, path.join(app, 'App.csproj')), app);
    assert.equal(devToolsSourceRoot(dir, app), app);
    assert.equal(devToolsSourceRoot(dir, 'Solution.sln', path.join(app, 'App.csproj')), app);
    assert.equal(devToolsSourceRoot(dir, output), dir, 'a build-output folder keeps the workspace');
});

test('a project named by the launch config is found among the solution\'s members', t => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'devtools-root-'));
    t.after(() => fs.rmSync(dir, { recursive: true, force: true }));
    const app = path.join(dir, 'src', 'MyApp');
    fs.mkdirSync(app, { recursive: true });
    fs.writeFileSync(path.join(app, 'MyApp.csproj'), '<Project />');
    fs.writeFileSync(path.join(dir, 'src', 'App.sln'),
        'Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "MyApp", "MyApp\\MyApp.csproj", "{00000000-0000-0000-0000-000000000001}"\nEndProject\n');
    const sln = path.join('src', 'App.sln');
    assert.equal(devToolsSourceRoot(dir, sln, 'MyApp'), app, 'a bare project name');
    assert.equal(devToolsSourceRoot(dir, sln, path.join('MyApp', 'MyApp.csproj')), app, 'a path relative to the solution');
    assert.equal(devToolsSourceRoot(dir, sln, 'Missing'), path.join(dir, 'src'), 'an unknown name keeps the solution folder');
});

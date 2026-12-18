import { test } from 'node:test';
import * as assert from 'assert';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import {
    devToolsConfigError, devToolsSourceRoot, devToolsSpawnArgs, shouldAttachDebugger, shouldUseDevTools, unsupportedAppTypeReason, withDevToolsOff,
} from '../devtools/launch-options';

test('an omitted devTools leaves the choice to the CLI default', () => {
    for (const config of [undefined, {}, { noDebug: true }]) {
        assert.deepStrictEqual(devToolsSpawnArgs(config), []);
        assert.strictEqual(shouldUseDevTools(config), true);
    }
});

test('devTools passes its mode straight to winapp run --devtools', () => {
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'on' }), ['--devtools', 'on']);
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'headless' }), ['--devtools', 'headless']);
    assert.deepStrictEqual(devToolsSpawnArgs({ devTools: 'off' }), ['--devtools', 'off']);
    assert.strictEqual(shouldUseDevTools({ devTools: 'off' }), false);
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

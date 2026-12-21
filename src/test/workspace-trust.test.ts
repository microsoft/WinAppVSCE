import assert from 'node:assert/strict';
import { EventEmitter } from 'node:events';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import * as path from 'node:path';
import { test } from 'node:test';
import { runInNewContext } from 'node:vm';
import { ModuleKind, transpileModule } from 'typescript';

const sourceRoot = path.resolve(__dirname, '..');
const nodeRequire = createRequire(__filename);
type Callback = (...args: unknown[]) => unknown;

interface HostOverrides {
	window?: object; workspace?: object; debug?: object; vscode?: object;
	imports?: Record<string, unknown>;
	/** Relative modules loaded from source instead of stubbed. */
	real?: string[];
}

function createHost(trusted = false, overrides: HostOverrides = {}) {
	const commands = new Map<string, Callback>();
	const providers: Record<string, Callback>[] = [];
	const factories: Record<string, Callback>[] = [];
	const trustListeners: (() => void)[] = [];
	const warnings: string[] = [];
	const calls: string[] = [];
	const disposable = { dispose() {} };
	const vscode = {
		DebugConfigurationProviderTriggerKind: { Dynamic: 2 },
		workspace: {
			isTrusted: trusted,
			onDidGrantWorkspaceTrust: (callback: () => void) => {
				trustListeners.push(callback);
				return disposable;
			}
		},
		window: {
			onDidChangeActiveTextEditor: () => disposable,
			registerWebviewPanelSerializer: () => disposable,
			showWarningMessage: (message: string) => {
				warnings.push(message);
				return Promise.resolve(undefined);
			},
			showOpenDialog: async () => {
				calls.push('filePicker');
				return undefined;
			},
			showErrorMessage: () => undefined
		},
		commands: {
			registerCommand: (id: string, callback: Callback) => {
				commands.set(id, callback);
				return disposable;
			}
		},
		debug: {
			registerDebugConfigurationProvider: (_type: string, provider: Record<string, Callback>) => {
				providers.push(provider);
				return disposable;
			},
			registerDebugAdapterDescriptorFactory: (_type: string, factory: Record<string, Callback>) => {
				factories.push(factory);
				return disposable;
			}
		}
	};
	const context = { extensionPath: 'C:\\extension', subscriptions: [] };
	Object.assign(vscode.window, overrides.window);
	Object.assign(vscode.workspace, overrides.workspace);
	Object.assign(vscode.debug, overrides.debug);
	Object.assign(vscode, overrides.vscode);
	const imports: Record<string, unknown> = {
		vscode,
		'./winapp-cli-utils': { resolveWindowsPowerShellPath: () => 'powershell.exe' },
		'./launch-config': {
			WINAPP_DEBUG_TYPE: 'winapp',
			createDefaultLaunchConfiguration: () => ({ type: 'winapp' })
		},
		'./launch-assets': { offerLaunchConfiguration: async () => { calls.push('launchOffer'); } },
		'./manifest-editor/manifest-editor-provider': {
			ManifestEditorProvider: { register: () => { calls.push('manifestEditor'); return disposable; } }
		},
		'./manifest-intellisense/manifest-intellisense': {
			registerManifestIntelliSense: () => calls.push('manifestIntelliSense')
		},
		'./xaml/xamlLanguageService': { activateXaml: () => calls.push('xaml') },
		'./devtools/debug-pause': { trackDebuggerPauses: () => disposable },
		...overrides.imports
	};
	const cache = new Map<string, Record<string, Callback>>();
	function loadSource(name: string): Record<string, Callback> {
		const cached = cache.get(name);
		if (cached) { return cached; }
		const module = { exports: {} };
		const source = readFileSync(path.join(sourceRoot, `${name}.ts`), 'utf8');
		const compiled = transpileModule(source, { compilerOptions: { module: ModuleKind.CommonJS } });
		runInNewContext(compiled.outputText, {
			module,
			exports: module.exports,
			process,
			console,
			AbortController,
			setTimeout,
			clearTimeout,
			require: (request: string) => {
				if (request in imports) { return imports[request]; }
				if (overrides.real?.includes(request)) { return loadSource(request.replace(/^\.\.?\//, '')); }
				if (request === './workspace-trust' || request === '../workspace-trust' || request === './new-command') {
					return loadSource(request.replace(/^\.\.?\//, ''));
				}
				if (request === './devtools/commands') { return loadSource('devtools/commands'); }
				if (!request.startsWith('.')) { return nodeRequire(request); }
				return new Proxy({}, {
					get: (_target, key) => {
						if (key === '__esModule') { return false; }
						return () => { throw new Error(`Unexpected dependency call: ${request}.${String(key)}`); };
					}
				});
			}
		});
		const exports = module.exports as Record<string, Callback>;
		cache.set(name, exports);
		return exports;
	}
	loadSource('extension').activate(context);
	return { vscode, commands, providers, factories, trustListeners, warnings, calls, load: loadSource };
}

test('declares limited Restricted Mode support', () => {
	const manifest = JSON.parse(readFileSync(path.join(sourceRoot, '..', 'package.json'), 'utf8'));
	assert.equal(manifest.capabilities.untrustedWorkspaces.supported, 'limited');
	assert.match(manifest.capabilities.untrustedWorkspaces.description, /trust/i);
});

test('every trust-gated command is hidden from the Command Palette until trusted', () => {
	const manifest = JSON.parse(readFileSync(path.join(sourceRoot, '..', 'package.json'), 'utf8'));
	const host = createHost();
	const palette = new Map<string, string | undefined>(manifest.contributes.menus.commandPalette
		.map((entry: { command: string; when?: string }) => [entry.command, entry.when]));
	const gated = manifest.contributes.commands
		.map((entry: { command: string }) => entry.command as string)
		.filter((command: string) => !command.startsWith('winapp.xaml.') && command !== 'winapp.openManifestEditor');
	assert.ok(host.commands.size > 0);
	for (const command of gated) {
		assert.match(palette.get(command) ?? '', /^isWorkspaceTrusted(?: && .+)?$/, `${command} is hidden in Restricted Mode`);
	}
	assert.equal(palette.get('winapp.openManifestEditor'), undefined, 'manifest editing stays available');
});

test('untrusted activation keeps safe editors but blocks every CLI command before side effects', async () => {
	const host = createHost();
	assert.deepEqual(host.calls, ['manifestEditor', 'manifestIntelliSense', 'xaml']);
	assert.ok(host.commands.has('winapp.openManifestEditor'));
	const manifest = JSON.parse(readFileSync(path.join(sourceRoot, '..', 'package.json'), 'utf8'));
	const cliCommands = manifest.contributes.commands
		.map((entry: { command: string }) => entry.command as string)
		.filter((command: string) => !command.startsWith('winapp.xaml.') && command !== 'winapp.openManifestEditor');
	assert.ok(cliCommands.includes('winapp.new'));
	assert.ok(cliCommands.includes('winapp.certInfo'));
	for (const command of cliCommands) {
		assert.ok(host.commands.has(command), `${command} is registered in Restricted Mode`);
		assert.equal(await host.commands.get(command)!(), undefined, `${command} is blocked`);
	}
	assert.equal(host.warnings.length, 0, 'VS Code owns the trust prompt; blocked commands add no toast');
	assert.deepEqual(host.calls, ['manifestEditor', 'manifestIntelliSense', 'xaml']);
});

test('all debugger entry points reject untrusted workspaces', async () => {
	const host = createHost();
	const provider = host.providers[0];
	assert.equal(await provider.resolveDebugConfiguration(undefined, {}), undefined);
	assert.equal(await provider.resolveDebugConfigurationWithSubstitutedVariables(undefined, {}), undefined);
	assert.equal((host.providers[1].provideDebugConfigurations() as unknown[]).length, 0);
	await assert.rejects(async () => host.factories[0].createDebugAdapterDescriptor({}), /trusted workspace/);
	assert.equal(host.warnings.length, 0);
	assert.deepEqual(host.calls, ['manifestEditor', 'manifestIntelliSense', 'xaml']);
});

type DapMessage = { type: string; request_seq?: number; success?: boolean; command?: string; message?: string };
interface DebugAdapterStub { handleMessage(message: object): void; onDidSendMessage(listener: (message: DapMessage) => void): void }

/** A trusted host whose WinApp debug adapter launches a fake `winapp run` the test controls. */
function createLaunchHost(debuggerType = 'coreclr', attach: () => Promise<boolean> = async () => true) {
	const events: string[] = [];
	const terminateListeners = new Set<(session: object) => void>();
	const children: { config: Record<string, unknown>; options: Record<string, unknown> }[] = [];
	const runs: { args: string[]; signal: AbortSignal; resolve(value: object): void; reject(error: unknown): void }[] = [];
	const host = createHost(true, {
		window: { showErrorMessage: (message: string) => { events.push(`error: ${message}`); return Promise.resolve(undefined); } },
		debug: {
			onDidTerminateDebugSession: (listener: (session: object) => void) => {
				terminateListeners.add(listener);
				return { dispose: () => terminateListeners.delete(listener) };
			},
			startDebugging: async (_folder: unknown, config: Record<string, unknown>, options: Record<string, unknown>) => {
				children.push({ config, options });
				return attach();
			},
			stopDebugging: async (session: { id: string }) => { events.push(`stopDebugging ${session.id}`); }
		},
		vscode: { DebugAdapterInlineImplementation: class { constructor(readonly implementation: unknown) { } } },
		imports: {
			'./winapp-cli-utils': {
				resolveWindowsPowerShellPath: () => 'powershell.exe', getWinappCliPath: () => 'winapp.exe', resolveWorkingDirectory: (root: string) => root
			},
			'./debugger-resolver': {
				// Stands in for the Native AOT rule: only cppvsdbg can attach to an AOT app.
				resolveDebuggerTypeForRun: (_type: unknown, aot: unknown) => aot === true ? { debuggerType, error: 'Native AOT debugging requires cppvsdbg.' } : { debuggerType },
				getDebuggerExtensionRequirement: () => undefined,
				DEBUGGER_CHOICE_LABELS: {}, getDebuggerTypeFromChoice: () => undefined
			},
			'./winapp-host': { getWinappOutputChannel: () => ({ appendLine() { }, show() { } }), disposeWinappOutputChannel() { } },
			'./devtools/devtools-panel': { DevToolsPanel: { closeFor() { }, lastEditFor: () => undefined } },
			'./process-tree': { endRun: (_run: unknown, pid: number, stopApp: boolean) => events.push(`endRun ${pid} stopApp=${stopApp}`) },
			'./xaml/xamlLanguageService': { activateXaml() { }, deactivateXaml: async () => { } },
			'./run-launch': {
				launchRunProcess: ({ args, signal }: { args: string[]; signal: AbortSignal }) => new Promise((resolve, reject) => {
					runs.push({ args, signal, resolve, reject });
					signal.addEventListener('abort', () => reject(new (host.load('run-exit').DebugLaunchCancelled as unknown as typeof Error)()));
				})
			}
		},
		real: ['./run-exit', './noop-debug-adapter', './run-options', './devtools/launch-options']
	});
	const session = {
		id: 'parent', workspaceFolder: { uri: { fsPath: 'C:\\ws' } },
		configuration: { type: 'winapp', name: 'Default', request: 'launch', input: 'App.csproj', devTools: 'off' }
	};
	const start = async (configuration: object = {}) => {
		Object.assign(session.configuration, configuration);
		const descriptor = await host.factories[0].createDebugAdapterDescriptor(session) as { implementation: DebugAdapterStub };
		const adapter = descriptor.implementation;
		const messages: DapMessage[] = [];
		adapter.onDidSendMessage(message => messages.push(message));
		const send = (seq: number, command: string, args: object = {}) => adapter.handleMessage({ seq, type: 'request', command, arguments: args });
		send(1, 'launch');
		const launchResponse = async () => {
			while (!messages.some(m => m.request_seq === 1)) { await new Promise(resolve => setTimeout(resolve, 5)); }
			return messages.find(m => m.request_seq === 1)!;
		};
		return { send, launchResponse };
	};
	const app = () => {
		const runProcess = new EventEmitter();
		runs.at(-1)!.resolve({ processId: 4242, runProcess, devToolsAttached: false });
		return runProcess;
	};
	const end = (ended: object) => { for (const listener of [...terminateListeners]) { listener(ended); } };
	return { host, session, events, children, runs, start, app, end };
}

test('Stop during the build cancels it, so no app or debugger starts and F5 works again', async () => {
	const { events, children, runs, start } = createLaunchHost();
	const { send, launchResponse } = await start();
	assert.equal(runs.length, 1, 'the build runs on the launch request, where Stop can reach it');
	send(2, 'disconnect', { terminateDebuggee: true });
	const response = await launchResponse();
	assert.ok(runs[0].signal.aborted, 'the build was cancelled');
	assert.equal(response.success, false);
	assert.deepEqual([response.command, response.message], ['canceled', 'canceled'],
		'the one shape VS Code treats as a cancel, so a Restart shows no "Canceled" toast');
	assert.equal(children.length, 0);
	assert.deepEqual(events, []);
});

test('Stop or Restart with the debugger closes the app without a crash toast or stopping the parent again', async () => {
	for (const args of [{ terminateDebuggee: true }, { restart: true, terminateDebuggee: true }]) {
		const { session, events, children, start, app, end } = createLaunchHost();
		const { send, launchResponse } = await start();
		const runProcess = app();
		assert.equal((await launchResponse()).success, true);
		assert.equal(children.length, 1);
		const { parentSession, lifecycleManagedByParent } = children[0].options;
		assert.equal(parentSession, session);
		assert.equal(lifecycleManagedByParent, true, 'Stop and Restart go to the WinApp parent');
		assert.notEqual(children[0].config.name, 'Default', 'Restart must not find the child by the launch.json name');
		send(2, 'disconnect', args);
		runProcess.emit('close', -1);
		end({ id: 'child', parentSession: session, configuration: { processId: 4242 } });
		end({ id: 'parent', configuration: {} });
		assert.deepEqual(events, ['endRun 4242 stopApp=true'], JSON.stringify(args));
	}
});

test('a debugger that fails to attach stops the app too, so it is not left running unregistered', async () => {
	for (const attach of [async () => false, async () => { throw new Error('attach threw'); }]) {
		const { events, start, app } = createLaunchHost('coreclr', attach);
		const { launchResponse } = await start();
		app();
		await launchResponse();
		assert.equal(events[0], 'endRun 4242 stopApp=true', JSON.stringify(events));
	}
});

test('an app that exits by itself still reports the crash and ends the session', async () => {
	const { events, start, app } = createLaunchHost();
	const { launchResponse } = await start({ noDebug: true });
	const runProcess = app();
	await launchResponse();
	runProcess.emit('close', -1073741189);
	assert.deepEqual(events, [
		'endRun 4242 stopApp=false', 'stopDebugging parent', 'error: The app exited unexpectedly (exit code 0xC000027B).'
	]);
});

test('closing the window stops the apps it launched', async () => {
	const { host, events, start, app } = createLaunchHost();
	const { launchResponse } = await start({ noDebug: true });
	app();
	await launchResponse();
	await host.load('extension').deactivate();
	assert.deepEqual(events, ['endRun 4242 stopApp=true']);
});

test('Run Without Debugging starts a Node app without the inspector; debugging still turns it on', async () => {
	for (const [noDebug, inspect] of [[true, false], [false, true]] as const) {
		const { runs, start, app } = createLaunchHost('node');
		const { launchResponse } = await start({ noDebug, args: '--flag' });
		const args = Array.from(runs[0].args).join(' ');
		assert.equal(args.includes('--inspect'), inspect, `noDebug: ${noDebug} -> ${args}`);
		assert.ok(args.includes('--flag'), 'the app\u2019s own arguments still pass through');
		app();
		await launchResponse();
	}
});

test('Run Without Debugging starts a Native AOT app even with a debugger type that couldn\u2019t attach to it', async () => {
	const { runs, start, app } = createLaunchHost();
	const { launchResponse } = await start({ noDebug: true, aot: true, debuggerType: 'coreclr' });
	assert.equal(runs.length, 1, 'the app is launched instead of failing on the AOT debugger rule');
	app();
	assert.equal((await launchResponse()).success, true);
});

test('DevTools requested for a non-WinUI app: the CLI decides, and the app relaunches without DevTools', async () => {
	const { host, runs, start, app } = createLaunchHost();
	const { launchResponse } = await start({ noDebug: true, devTools: 'on' });
	assert.equal(runs.length, 1, 'no check of its own before the CLI runs');
	assert.deepEqual(Array.from(runs[0].args.slice(-2)), ['--devtools', 'on']);
	const failure = host.load('run-exit').WinAppRunFailure as unknown as new (message: string) => Error;
	runs[0].reject(new failure("DevTools requires WinUI 3; 'App.csproj' is a WPF-only project. Run with --devtools off to start the app without DevTools."));
	while (runs.length < 2) { await new Promise(resolve => setTimeout(resolve, 5)); }
	assert.deepEqual(Array.from(runs[1].args.slice(-2)), ['--devtools', 'off']);
	app();
	assert.equal((await launchResponse()).success, true);
	assert.match(host.warnings.join('\n'), /only works with WinUI 3 apps, and 'App\.csproj' is a WPF-only project/);
});

test('granting trust enables existing command handlers and launch setup without reactivation', async () => {
	const host = createHost();
	await host.commands.get('winapp.certInfo')!();
	assert.ok(!host.calls.includes('filePicker'));
	host.vscode.workspace.isTrusted = true;
	for (const listener of host.trustListeners) { listener(); }
	await host.commands.get('winapp.certInfo')!();
	assert.ok(host.calls.includes('launchOffer'));
	assert.ok(host.calls.includes('filePicker'));
	assert.equal((host.providers[1].provideDebugConfigurations() as unknown[]).length, 1);
});

test('trusted activation preserves launch setup and executable commands', async () => {
	const host = createHost(true);
	assert.ok(host.calls.includes('launchOffer'));
	await host.commands.get('winapp.certInfo')!();
	assert.ok(host.calls.includes('filePicker'));
	assert.deepEqual(host.warnings, []);
});

test('dismissing a command\'s prompt cancels it with nothing run', async () => {
	const ran: string[] = [];
	const host = createHost(true, {
		workspace: { workspaceFolders: [{ uri: { fsPath: 'C:\\ws' } }] },
		window: {
			showQuickPick: async () => undefined,
			showInputBox: async () => undefined,
			showOpenDialog: async () => [{ fsPath: 'C:\\ws\\app.pfx' }],
			createTerminal: () => { ran.push('terminal'); return { show() {}, sendText() {} }; },
			createOutputChannel: () => { ran.push('outputChannel'); return { show() {}, append() {}, appendLine() {} }; }
		},
		imports: {
			'./project-resolver': { resolveProjectDirectory: async (dir: string) => dir },
			'./winapp-cli-utils': { resolveWindowsPowerShellPath: () => 'powershell.exe', getWinappCliPath: () => 'winapp.exe', escapePowerShellArg: (arg: string) => arg }
		}
	});
	for (const command of ['winapp.init', 'winapp.update', 'winapp.manifestGenerate', 'winapp.getWinappPath', 'winapp.certInfo']) {
		await host.commands.get(command)!();
		assert.deepEqual(ran, [], `${command} ran after Escape`);
	}
	host.vscode.window.showOpenDialog = async () => { host.calls.push('filePicker'); return undefined; };
	await host.commands.get('winapp.createDebugIdentity')!();
	assert.deepEqual(ran, [], 'winapp.createDebugIdentity ran after Cancel');
});

test('manifest asset regeneration checks trust before file selection or CLI execution', () => {
	const source = readFileSync(path.join(sourceRoot, 'manifest-editor', 'manifest-editor-provider.ts'), 'utf8');
	const handler = source.slice(source.indexOf("case 'updateAssets':"));
	assert.ok(handler.indexOf('requireTrustedWorkspace()') > 0);
	assert.ok(handler.indexOf('requireTrustedWorkspace()') < handler.indexOf('showOpenDialog'));
	assert.ok(handler.indexOf('requireTrustedWorkspace()') < handler.indexOf('execFile('));
});

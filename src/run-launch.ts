import * as vscode from 'vscode';
import { spawn } from 'child_process';
import { parseBuildError } from './run-exit';
import { createProgressLineReader, parseProcessIdFromJson, parseRunErrorFromJson, parseDevToolsAttachedFromJson, parseDevToolsHeadlessFromJson, parseDevToolsUnavailableFromJson } from './run-options';
import { classifyRunExit } from './run-exit';
import { killProcessTree } from './process-tree';
import { WINAPP_CLI_CALLER_VALUE } from './winapp-cli-utils';

export interface LaunchedRunProcess {
	processId: number;
	runProcess: ReturnType<typeof spawn>;
	/** A non-fatal failure the CLI reported alongside the PID (e.g. DevTools injection). */
	warning?: string;
	devToolsAttached: boolean;
	/** The CLI's reason DevTools did not start, when it says. */
	devToolsUnavailable?: string;
	devToolsHeadless?: boolean;
}

export interface LaunchRunProcessOptions {
	cliPath: string;
	args: readonly string[];
	cwd: string;
	outputChannel: vscode.OutputChannel;
	/** Aborted when the user stops the debug session, which cancels the run like the notification's Cancel. */
	signal?: AbortSignal;
}

/**
 * Runs `winapp run` and resolves once it reports the process ID to attach to.
 *
 * In project mode this restores and builds before it launches, which can take
 * minutes, so everything streams to the output channel and the notification
 * stays cancellable — the wait is neither silent nor inescapable. The caller
 * owns the returned process and must kill it when the debug session ends.
 */
export async function launchRunProcess(
	{ cliPath, args, cwd, outputChannel, signal }: LaunchRunProcessOptions
): Promise<LaunchedRunProcess> {
	outputChannel.appendLine(`> winapp ${args.join(' ')}`);

	return vscode.window.withProgress({
		location: vscode.ProgressLocation.Notification,
		title: 'Launching package...',
		cancellable: true
	}, async (progress, token) => {
		progress.report({ message: 'Starting winapp run...' });

		return new Promise<LaunchedRunProcess>((resolve, reject) => {
			const child = spawn(cliPath, [...args], {
				cwd,
				env: { ...process.env, WINAPP_CLI_CALLER: WINAPP_CLI_CALLER_VALUE },
				shell: false
			});

			let stdout = '';
			let resolved = false;
			let cancelled = false;

			const cancel = () => {
				cancelled = true;
				// Project mode spawns restore and MSBuild beneath the CLI, so
				// the whole tree has to go — not just the direct child.
				killProcessTree(child);
			};
			const cancellation = token.onCancellationRequested(cancel);
			signal?.addEventListener('abort', cancel);

			const settle = (fn: () => void) => {
				resolved = true;
				cancellation.dispose();
				signal?.removeEventListener('abort', cancel);
				fn();
			};
			if (signal?.aborted) { cancel(); }

			// Under `--json` the CLI sends its human-readable output to stderr, so
			// restore and build progress shows up here; surfacing it turns a
			// multi-minute blank wait into a live view.
			const nextProgressMessage = createProgressLineReader();
			// MSBuild repeats its errors in the summary; the first one is the one to name.
			let buildError: string | undefined;
			let partialLine = '';
			const findBuildError = (text: string) => {
				const lines = (partialLine + text).split(/\r?\n/);
				partialLine = lines.pop() ?? '';
				for (const line of lines) {
					buildError ??= parseBuildError(line);
				}
			};

			child.stdout!.on('data', (data: Buffer) => {
				const text = data.toString();
				outputChannel.append(text);
				if (resolved) { return; }

				// Only accumulate while still looking for the PID. The app can
				// run for hours after that, and every byte it writes would
				// otherwise be retained for the life of the debug session.
				stdout += text;
				const pid = parseProcessIdFromJson(stdout);
				if (pid) {
					const warning = parseRunErrorFromJson(stdout);
					const devToolsAttached = parseDevToolsAttachedFromJson(stdout);
					const devToolsUnavailable = parseDevToolsUnavailableFromJson(stdout);
					const devToolsHeadless = parseDevToolsHeadlessFromJson(stdout);
					settle(() => resolve({ processId: pid, runProcess: child, warning, devToolsAttached, devToolsUnavailable, devToolsHeadless }));
				}
			});

			child.stderr!.on('data', (data: Buffer) => {
				const text = data.toString();
				outputChannel.append(text);
				if (resolved) { return; }

				if (!buildError) { findBuildError(text); }
				const message = nextProgressMessage(text);
				if (message) {
					progress.report({ message });
				}
			});

			child.on('error', (err) => {
				if (!resolved) {
					settle(() => reject(new Error(`Failed to start winapp run: ${err.message}`)));
				}
			});

			child.on('close', (code) => {
				if (resolved) { return; }
				if (!buildError && partialLine) { buildError = parseBuildError(partialLine); }
				settle(() => reject(classifyRunExit({ code, cancelled, detail: parseRunErrorFromJson(stdout), buildError })));
			});
		});
	});
}

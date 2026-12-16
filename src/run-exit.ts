/**
 * How a `winapp run` launch ended, and the error each outcome produces.
 *
 * Deliberately free of `vscode` imports. Deciding whether a user sees a red
 * error toast or nothing at all is the part most worth testing, and keeping it
 * pure means it can be unit-tested without a VS Code host.
 */

/** Preserves failed run output so callers can offer the output channel. */
export class WinAppRunFailure extends Error { }

/**
 * A launch the user cancelled.
 *
 * Dismissing a prompt or pressing Cancel is a decision, not a failure, so this
 * is thrown instead of a plain `Error` to mark the difference. `extension.ts`
 * lets it end the debug session quietly rather than blaming the user with a
 * "Failed to launch and attach" toast.
 */
export class DebugLaunchCancelled extends Error {
	constructor() {
		// VS Code recognizes cancellation across the extension-host boundary
		// only when both fields use its canonical spelling.
		super('Canceled');
		this.name = 'Canceled';
	}
}

export interface RunExit {
	/** Process exit code, or `null` when it was terminated by a signal. */
	code: number | null;
	/** The user cancelled the progress notification. */
	cancelled: boolean;
	/** The CLI's own one-line reason (its JSON `Error`), when it reported one. */
	detail?: string;
	/** The build's first compiler error, from its output, so the toast says why. */
	buildError?: string;
}

/** A toast holds a sentence, not a stack trace or build log. */
const MAX_DETAIL_LENGTH = 300;

/**
 * Turns a finished `winapp run` into the error to reject with. Only called when the run ended without
 * reporting a process ID (a run that reported one has resolved), so every outcome here is a failure.
 */
export function classifyRunExit({ code, cancelled, detail, buildError }: RunExit): Error {
	if (cancelled) {
		return new DebugLaunchCancelled();
	}
	const reason = summarizeDetail(detail && buildError ? `${detail} ${buildError}` : detail ?? buildError);
	if (code !== 0) {
		// The full output is already in the channel; only the CLI's own reason belongs in a toast.
		return new WinAppRunFailure(reason ?? `winapp run failed with exit code ${code}.`);
	}
	return new WinAppRunFailure(reason ?? 'winapp run exited before reporting a process ID to attach to.');
}

const ERROR_CODE = /\berror\s+([A-Za-z]{2,}\d+)\s*:\s*/;
const LOCATION = /\((\d+(?:,\d+)*)\):/;
const PROJECT_SUFFIX = /\s+\[[^\]]*\]$/;

/**
 * Reads one MSBuild error line ("C:\\src\\Page.xaml.cs(37,35): error CS1525: ... [App.csproj]") as
 * "Page.xaml.cs(37,35): error CS1525: ...". Warnings and summary lines ("3 Error(s)") are not errors.
 */
export function parseBuildError(line: string): string | undefined {
	const text = line.trim();
	const code = ERROR_CODE.exec(text);
	if (!code) { return undefined; }
	const message = text.slice(code.index + code[0].length).replace(PROJECT_SUFFIX, '').trim();
	if (!message) { return undefined; }
	const prefix = text.slice(0, code.index);
	const location = LOCATION.exec(prefix);
	const file = location ? prefix.slice(0, location.index).trim().split(/[\\/]/).pop() : '';
	const where = file && location ? `${file}(${location[1]}): ` : '';
	return `${where}error ${code[1]}: ${message}`;
}

function summarizeDetail(detail: string | undefined): string | undefined {
	const text = detail?.replace(/\s+/g, ' ').trim();
	if (!text) { return undefined; }
	return text.length > MAX_DETAIL_LENGTH ? `${text.slice(0, MAX_DETAIL_LENGTH - 1)}\u2026` : text;
}

const currentRuns = new WeakMap<object, object>();

/** Restart reuses the parent debug session for a new run; only the newest run may stop it. */
export function claimRunSession(session: object): { owns(): boolean } {
	const token = {};
	currentRuns.set(session, token);
	return { owns: () => currentRuns.get(session) === token };
}

interface EndedSession { id: string; parentSession?: object; configuration: { [key: string]: unknown } }

/** This run's session ended: its parent, or the attach child for its own process (not an older run's). */
export function endsRun(ended: EndedSession, parent: { id: string }, processId: number): boolean {
	if (ended.id === parent.id) { return true; }
	if (ended.parentSession !== parent) { return false; }
	const attached = ended.configuration.processId;
	return attached === undefined || Number(attached) === processId;
}

/**
 * What to tell the user when the app ended by itself with a failure code (a crash), or nothing for a clean exit.
 * `winapp run` exits with the app's own code; a recent DevTools edit is named because it may be the cause.
 */
export function unexpectedExitMessage(code: number | null, lastEdit?: { name: string; secondsAgo: number; pausedInDebugger?: boolean }): string | undefined {
	if (!code) { return undefined; }
	const hex = '0x' + (code >>> 0).toString(16).toUpperCase().padStart(8, '0');
	const shown = code < 0 || code > 0xFFFF ? hex : String(code);
	const paused = lastEdit?.pausedInDebugger ? ', not counting time paused in the debugger' : '';
	const after = lastEdit && lastEdit.secondsAgo <= 30
		? `, ${lastEdit.secondsAgo} s after a DevTools edit to ${lastEdit.name}${paused}` : '';
	return `The app exited unexpectedly (exit code ${shown})${after}.`;
}

import { describe, it, test } from 'node:test';
import * as assert from 'node:assert';
import { classifyRunExit, claimRunSession, DebugLaunchCancelled, endsRun, parseBuildError, unexpectedExitMessage, WinAppRunFailure } from '../run-exit';

/**
 * These three outcomes decide whether a user sees a red "Failed to launch and
 * attach" toast. Getting the cancellation case wrong blames the user for
 * pressing Cancel, which is the exact UX this branch set out to remove.
 */
describe('classifyRunExit', () => {
	it('treats cancellation as a cancellation, not a failure', () => {
		const error = classifyRunExit({ code: 1, cancelled: true });
		assert.ok(error instanceof DebugLaunchCancelled);
		assert.ok(!(error instanceof WinAppRunFailure));
		assert.equal(error.name, 'Canceled');
		assert.equal(error.message, 'Canceled');
	});

	// Killing the process tree makes the exit code arbitrary — on Windows a
	// taskkill'd child usually reports 1, but it may also be null. Neither may
	// turn a cancellation into a failure.
	it('still reports cancellation when the kill produced a clean or signal exit', () => {
		assert.ok(classifyRunExit({ code: 0, cancelled: true }) instanceof DebugLaunchCancelled);
		assert.ok(classifyRunExit({ code: null, cancelled: true }) instanceof DebugLaunchCancelled);
	});

	it('reports a non-zero exit as a run failure naming the code', () => {
		const error = classifyRunExit({ code: 3, cancelled: false });
		assert.ok(error instanceof WinAppRunFailure);
		assert.match(error.message, /exit code 3/);
	});

	it('reports a signal exit as a run failure', () => {
		assert.ok(classifyRunExit({ code: null, cancelled: false }) instanceof WinAppRunFailure);
	});

	// A clean exit still reaches here only when no process ID was reported,
	// so there is nothing for the debugger to attach to.
	it('reports a clean exit with no process ID as a run failure', () => {
		const error = classifyRunExit({ code: 0, cancelled: false });
		assert.ok(error instanceof WinAppRunFailure);
		assert.match(error.message, /before reporting a process ID/);
	});

	it('shows the CLI reason instead of the exit code when one was reported', () => {
		const error = classifyRunExit({
			code: 1, cancelled: false,
			detail: "DevTools requires WinUI 3; 'BBWpf.csproj' is a WPF-only project.\n Run with --devtools off.",
		});
		assert.ok(error instanceof WinAppRunFailure);
		assert.strictEqual(error.message,
			"DevTools requires WinUI 3; 'BBWpf.csproj' is a WPF-only project. Run with --devtools off.");
	});

	it('truncates a long CLI reason to fit a toast', () => {
		const error = classifyRunExit({ code: 1, cancelled: false, detail: 'x'.repeat(1000) });
		assert.ok(error.message.length <= 300);
		assert.ok(error.message.endsWith('\u2026'));
	});
});

describe('restart (one parent session, two runs)', () => {
	it('only the newest run may stop the reused parent session', () => {
		const parent = { id: 'p' };
		const first = claimRunSession(parent);
		const second = claimRunSession(parent);
		assert.strictEqual(first.owns(), false);
		assert.strictEqual(second.owns(), true);
	});

	it("an older run's attach child ending does not end the new run", () => {
		const parent = { id: 'p' };
		const oldChild = { id: 'c1', parentSession: parent, configuration: { processId: 100 } };
		assert.strictEqual(endsRun(oldChild, parent, 200), false);
		assert.strictEqual(endsRun({ ...oldChild, configuration: { processId: '200' } }, parent, 200), true);
		assert.strictEqual(endsRun({ id: 'p', configuration: {} }, parent, 200), true);
		assert.strictEqual(endsRun({ id: 'x', parentSession: {}, configuration: { processId: 200 } }, parent, 200), false);
	});
});

// Real lines from a failed `winapp run --json` build of the test fixture.
describe('build failure message', () => {
	it('names the first compiler error by file, position, code and message', () => {
		assert.strictEqual(parseBuildError(
			"C:\\Temp\\app\\DevToolsDetailsPage.xaml.cs(37,35): error CS1525: Invalid expression term ';' [C:\\Temp\\app\\SmokeFixture.csproj]"),
			"DevToolsDetailsPage.xaml.cs(37,35): error CS1525: Invalid expression term ';'");
		assert.strictEqual(parseBuildError(
			"C:\\Temp\\app\\DevToolsDetailsPage.xaml(9,10): XamlCompiler error WMC0001: Unknown type 'UpperCaseConverter' [C:\\Temp\\app\\SmokeFixture.csproj]"),
			"DevToolsDetailsPage.xaml(9,10): error WMC0001: Unknown type 'UpperCaseConverter'");
		assert.strictEqual(parseBuildError('MSBUILD : error MSB1009: Project file does not exist.'),
			'error MSB1009: Project file does not exist.');
	});

	it('ignores warnings, progress and the error summary', () => {
		for (const line of ['    3 Error(s)', "C:\\a\\b.cs(1,1): warning CS0168: unused [x.csproj]", 'Build FAILED.', '']) {
			assert.strictEqual(parseBuildError(line), undefined, line);
		}
	});

	it('the toast gives the CLI reason and the first error', () => {
		const error = classifyRunExit({ code: 1, cancelled: false, detail: 'Build failed (exit code 1).',
			buildError: "Page.xaml.cs(37,35): error CS1525: Invalid expression term ';'" });
		assert.ok(error instanceof WinAppRunFailure);
		assert.strictEqual(error.message, "Build failed (exit code 1). Page.xaml.cs(37,35): error CS1525: Invalid expression term ';'");
	});
});

test('a crash is reported with its exit code, naming a DevTools edit made just before it', () => {
	assert.strictEqual(unexpectedExitMessage(0), undefined);
	assert.strictEqual(unexpectedExitMessage(null), undefined);
	assert.strictEqual(unexpectedExitMessage(-1073741189), 'The app exited unexpectedly (exit code 0xC000027B).');
	assert.strictEqual(unexpectedExitMessage(3), 'The app exited unexpectedly (exit code 3).');
	assert.strictEqual(unexpectedExitMessage(-1073741189, { name: 'MinWidth', secondsAgo: 4 }),
		'The app exited unexpectedly (exit code 0xC000027B), 4 s after a DevTools edit to MinWidth.');
	assert.strictEqual(unexpectedExitMessage(-1073741189, { name: 'MinWidth', secondsAgo: 8, pausedInDebugger: true }),
		'The app exited unexpectedly (exit code 0xC000027B), 8 s after a DevTools edit to MinWidth, not counting time paused in the debugger.');
	assert.strictEqual(unexpectedExitMessage(1, { name: 'MinWidth', secondsAgo: 300 }), 'The app exited unexpectedly (exit code 1).');
});

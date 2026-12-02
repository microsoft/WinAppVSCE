import { describe, it } from 'node:test';
import * as assert from 'node:assert';
import { classifyRunExit, claimRunSession, DebugLaunchCancelled, endsRun, WinAppRunFailure } from '../run-exit';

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

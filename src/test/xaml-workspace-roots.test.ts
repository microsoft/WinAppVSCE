import assert from "node:assert/strict";
import test from "node:test";
import {
  CoalescedTrigger,
  sameWorkspaceRoots,
  shouldRefreshWorkspaceRoots,
  type TriggerTimers,
} from "../xaml/workspaceRoots";

function manualTimers(): TriggerTimers & { pending: Map<number, () => void>; flush(): void } {
  let next = 0;
  const pending = new Map<number, () => void>();
  return {
    pending,
    set: (callback) => {
      pending.set(++next, callback);
      return next;
    },
    clear: (handle) => {
      pending.delete(handle as number);
    },
    flush: () => {
      const callbacks = [...pending.values()];
      pending.clear();
      callbacks.forEach((callback) => callback());
    },
  };
}

test("a running server refreshes when a workspace folder is added or removed", () => {
  const a = "C:\\work\\A";
  const b = "C:\\work\\B";
  const c = "C:\\work\\C";
  assert.equal(shouldRefreshWorkspaceRoots([a, c], [a, c, b], "win32"), true);
  assert.equal(shouldRefreshWorkspaceRoots([a, b, c], [a, c], "win32"), true);
  assert.equal(shouldRefreshWorkspaceRoots([a, c], [], "win32"), true);
});

test("no server means no refresh, so disabled or untrusted services stay stopped", () => {
  assert.equal(shouldRefreshWorkspaceRoots(undefined, ["C:\\work\\B"], "win32"), false);
});

test("reordering or respelling the same roots does not restart the server", () => {
  assert.equal(
    sameWorkspaceRoots(["C:\\work\\A", "C:\\work\\C"], ["c:\\WORK\\c\\", "C:/work/A"], "win32"),
    true
  );
  assert.equal(shouldRefreshWorkspaceRoots(["/w/A", "/w/C"], ["/w/C", "/w/A/"], "linux"), false);
  assert.equal(sameWorkspaceRoots(["/w/A"], ["/w/a"], "linux"), false);
});

test("rapid folder changes coalesce into one refresh", () => {
  const timers = manualTimers();
  let runs = 0;
  const trigger = new CoalescedTrigger(250, () => runs++, timers);

  trigger.schedule();
  trigger.schedule();
  trigger.schedule();
  assert.equal(timers.pending.size, 1);
  timers.flush();
  assert.equal(runs, 1);

  trigger.schedule();
  timers.flush();
  assert.equal(runs, 2);
});

test("disposal cancels a pending refresh and ignores later changes", () => {
  const timers = manualTimers();
  let runs = 0;
  const trigger = new CoalescedTrigger(250, () => runs++, timers);

  trigger.schedule();
  trigger.dispose();
  trigger.schedule();
  timers.flush();
  assert.equal(runs, 0);
  assert.equal(timers.pending.size, 0);
});

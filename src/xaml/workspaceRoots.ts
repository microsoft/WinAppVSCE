import * as path from "path";

/** Delay that folds a burst of workspace-folder changes into one server restart. */
export const WORKSPACE_ROOTS_REFRESH_DELAY_MS = 250;

function rootKeys(roots: readonly string[], platform: NodeJS.Platform): Set<string> {
  const pathApi = platform === "win32" ? path.win32 : path.posix;
  return new Set(
    roots.map((root) => {
      const normalized = pathApi.normalize(root).replace(/[\\/]+$/, "");
      return platform === "win32" ? normalized.toLowerCase() : normalized;
    })
  );
}

/** Compares root sets, ignoring order, duplicates, trailing separators, and Windows case. */
export function sameWorkspaceRoots(
  a: readonly string[],
  b: readonly string[],
  platform: NodeJS.Platform = process.platform
): boolean {
  const left = rootKeys(a, platform);
  const right = rootKeys(b, platform);
  return left.size === right.size && [...left].every((key) => right.has(key));
}

/**
 * A running server holds a trusted-root snapshot from initialize, so it needs a restart
 * when that snapshot no longer matches the workspace. No server means nothing to refresh.
 */
export function shouldRefreshWorkspaceRoots(
  serverRoots: readonly string[] | undefined,
  currentRoots: readonly string[],
  platform: NodeJS.Platform = process.platform
): boolean {
  return serverRoots !== undefined && !sameWorkspaceRoots(serverRoots, currentRoots, platform);
}

export interface TriggerTimers {
  set(callback: () => void, delayMs: number): unknown;
  clear(handle: unknown): void;
}

const defaultTimers: TriggerTimers = {
  set: (callback, delayMs) => setTimeout(callback, delayMs),
  clear: (handle) => clearTimeout(handle as NodeJS.Timeout),
};

/** Runs an action once after the last of several rapid schedule calls. */
export class CoalescedTrigger {
  private handle: unknown;
  private disposed = false;

  constructor(
    private readonly delayMs: number,
    private readonly action: () => void,
    private readonly timers: TriggerTimers = defaultTimers
  ) {}

  schedule(): void {
    if (this.disposed) {
      return;
    }
    this.cancel();
    this.handle = this.timers.set(() => {
      this.handle = undefined;
      if (!this.disposed) {
        this.action();
      }
    }, this.delayMs);
  }

  dispose(): void {
    this.disposed = true;
    this.cancel();
  }

  private cancel(): void {
    if (this.handle !== undefined) {
      this.timers.clear(this.handle);
      this.handle = undefined;
    }
  }
}

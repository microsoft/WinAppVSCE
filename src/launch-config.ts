/**
 * The `launch.json` entry the extension generates, so a first F5 works
 * without hand-authoring a configuration.
 *
 * There is deliberately ONE configuration shape. The notification, VS Code's
 * "create a launch.json file" flow, and the Run and Debug dropdown must all
 * produce identical content — a user should never be able to tell which path
 * wrote their launch.json. It matches
 * `contributes.debuggers[0].initialConfigurations` in package.json, which is
 * what VS Code would write on its own if we contributed no provider at all;
 * package-contributions.test.ts asserts the two stay in step.
 *
 * Deliberately free of `vscode` imports: VS Code owns writing these objects
 * out, and keeping the shape pure makes it unit-testable.
 */

export const WINAPP_DEBUG_TYPE = 'winapp';

/** Also the label of the static snippet in package.json; keep them in sync. */
export const WINAPP_LAUNCH_CONFIG_NAME = 'WinApp: Launch and Attach';

export interface WinAppLaunchConfiguration {
	type: typeof WINAPP_DEBUG_TYPE;
	request: 'launch';
	name: string;
}

/**
 * The configuration every generation path writes.
 *
 * It names no run target on purpose. The debug adapter already discovers one
 * at F5 time — silently when the workspace holds a single app — so baking a
 * path in here would only go stale, and would differ from what VS Code's own
 * "create a launch.json file" flow produces.
 */
export function createDefaultLaunchConfiguration(): WinAppLaunchConfiguration {
	return {
		type: WINAPP_DEBUG_TYPE,
		request: 'launch',
		name: WINAPP_LAUNCH_CONFIG_NAME
	};
}

/** True when `launch.json` already has a WinApp entry worth preserving. */
export function hasWinAppConfiguration(configurations: unknown): boolean {
	return Array.isArray(configurations)
		&& configurations.some(entry =>
			typeof entry === 'object'
			&& entry !== null
			&& (entry as { type?: unknown }).type === WINAPP_DEBUG_TYPE);
}

/** Everything the proactive "add a launch configuration?" offer decides on. */
export interface LaunchOfferContext {
	/** The user previously chose "Don't Ask Again". */
	dismissed: boolean;
	/** Epoch ms until which "Not Now" snoozed the offer in this workspace. */
	snoozedUntil?: number;
	/** Current epoch ms, injectable for tests. Defaults to `Date.now()`. */
	now?: number;
	/** Configurations visible in each open workspace folder. */
	folderConfigurations: readonly unknown[];
	/**
	 * Whether the workspace holds a package manifest.
	 *
	 * A thunk because answering it means scanning the workspace — the one
	 * expensive input. The cheap conditions are checked first, so a dismissed
	 * or already-configured workspace never pays for the scan.
	 */
	hasManifest: () => Promise<boolean>;
}

/** How long "Not Now" keeps the offer quiet in a workspace. */
export const LAUNCH_OFFER_SNOOZE_MS = 7 * 24 * 60 * 60 * 1000;

/** The `snoozedUntil` value to persist when the user picks "Not Now". */
export function launchOfferSnoozeUntil(now: number = Date.now()): number {
	return now + LAUNCH_OFFER_SNOOZE_MS;
}

/** True while a "Not Now" snooze is still in effect. */
export function isLaunchOfferSnoozed(snoozedUntil: unknown, now: number = Date.now()): boolean {
	return typeof snoozedUntil === 'number' && Number.isFinite(snoozedUntil) && now < snoozedUntil;
}

/**
 * Whether to show the offer. Pure so the decision — the part that decides
 * whether a user is interrupted — is unit-testable without a VS Code host.
 */
export async function shouldOfferLaunchConfiguration(context: LaunchOfferContext): Promise<boolean> {
	if (context.dismissed) {
		return false;
	}
	if (isLaunchOfferSnoozed(context.snoozedUntil, context.now)) {
		return false;
	}
	if (context.folderConfigurations.length === 0) {
		return false;
	}
	// Never nag a workspace that is already set up.
	if (context.folderConfigurations.some(hasWinAppConfiguration)) {
		return false;
	}
	return await context.hasManifest();
}

import * as vscode from 'vscode';
import {
	createDefaultLaunchConfiguration,
	launchOfferSnoozeUntil,
	shouldOfferLaunchConfiguration,
	WINAPP_LAUNCH_CONFIG_NAME,
	type WinAppLaunchConfiguration
} from './launch-config';

/**
 * Generates `launch.json` for the user, so pressing F5 works without
 * hand-authoring a configuration.
 *
 * VS Code resolves a bare F5 from the *active editor's language*, so an
 * extension can never be offered for every file type a user might have open.
 * The durable fix is the one the C# extension uses: make sure a `launch.json`
 * exists, after which the active editor stops mattering entirely.
 */

/**
 * Dismissal flag for the proactive offer. Deliberately `globalState` rather
 * than a contributed setting, matching the manifest-editor notification: this
 * is a one-off "stop asking", not something a user would ever configure.
 */
const DISMISSED_KEY = 'winapp.launchConfigNotificationDismissed';

/** Per-workspace "Not Now" snooze, stored as an epoch-ms expiry in `workspaceState`. */
const SNOOZED_UNTIL_KEY = 'winapp.launchConfigNotificationSnoozedUntil';

/** Files that mark a workspace as a WinApp project worth offering F5 for. */
const MANIFEST_GLOB = '**/{*.appxmanifest,[Aa]ppx[Mm]anifest.xml}';

const MANIFEST_EXCLUDE_GLOB = '**/{node_modules,bin,obj,.git}/**';

function launchConfigurationSection(folder: vscode.WorkspaceFolder): vscode.WorkspaceConfiguration {
	return vscode.workspace.getConfiguration('launch', folder.uri);
}

/** Read the folder-scoped configurations, which is all this file may rewrite. */
function readFolderConfigurations(folder: vscode.WorkspaceFolder): unknown[] {
	// `.get()` returns the *effective* value, merging the workspace file's
	// configurations into every folder. Writing that back at folder scope
	// would copy another folder's entries into this one's launch.json, so
	// only the folder's own value may be rewritten.
	return launchConfigurationSection(folder).inspect<unknown[]>('configurations')?.workspaceFolderValue ?? [];
}

/** Read the configurations visible for a folder, for "is one already here?". */
function readEffectiveConfigurations(folder: vscode.WorkspaceFolder): unknown[] {
	return launchConfigurationSection(folder).get<unknown[]>('configurations') ?? [];
}

/**
 * Append a configuration and persist it. Targets the folder rather than the
 * workspace so multi-root setups get a `launch.json` beside the folder it
 * belongs to.
 */
async function appendConfiguration(
	folder: vscode.WorkspaceFolder,
	config: WinAppLaunchConfiguration
): Promise<void> {
	const existing = readFolderConfigurations(folder);
	await launchConfigurationSection(folder).update(
		'configurations',
		[...existing, config],
		vscode.ConfigurationTarget.WorkspaceFolder
	);
}

/**
 * Choose the folder to generate into. Prompts only when a multi-root
 * workspace makes the answer genuinely ambiguous.
 */
async function resolveTargetFolder(): Promise<vscode.WorkspaceFolder | undefined> {
	const folders = vscode.workspace.workspaceFolders ?? [];
	if (folders.length === 0) {
		vscode.window.showErrorMessage('Open a folder or workspace before generating a launch configuration.');
		return undefined;
	}
	if (folders.length === 1) {
		return folders[0];
	}
	return vscode.window.showWorkspaceFolderPick({
		placeHolder: 'Which folder should the WinApp launch configuration be added to?'
	});
}

/**
 * Add a WinApp configuration and open `launch.json`, so the result is visible
 * and editable rather than silently applied.
 */
async function generateLaunchConfiguration(): Promise<void> {
	const folder = await resolveTargetFolder();
	if (!folder) {
		return;
	}

	try {
		await appendConfiguration(folder, createDefaultLaunchConfiguration());
		// Inside the guard: opening the editor is part of the same operation,
		// and an unhandled rejection here would escape to the fire-and-forget
		// activation call site.
		await vscode.commands.executeCommand('workbench.action.debug.configure', folder.uri);
	} catch (error) {
		const message = error instanceof Error ? error.message : String(error);
		vscode.window.showErrorMessage(`Failed to write launch.json: ${message}`);
		return;
	}

	vscode.window.showInformationMessage(
		`Added "${WINAPP_LAUNCH_CONFIG_NAME}" to launch.json. Press F5 to run and debug.`
	);
}

/** True when the workspace holds a package manifest, our strongest WinApp signal. */
async function looksLikeWinAppWorkspace(): Promise<boolean> {
	const found = await vscode.workspace.findFiles(MANIFEST_GLOB, MANIFEST_EXCLUDE_GLOB, 1);
	return found.length > 0;
}

/**
 * Offer to generate `launch.json` on activation when a WinApp workspace has
 * none. Silent unless all of: the workspace looks like a WinApp project, no
 * WinApp configuration exists yet, and the user hasn't dismissed the offer.
 */
export async function offerLaunchConfiguration(context: vscode.ExtensionContext): Promise<void> {
	const folders = vscode.workspace.workspaceFolders ?? [];

	const shouldOffer = await shouldOfferLaunchConfiguration({
		dismissed: context.globalState.get<boolean>(DISMISSED_KEY) === true,
		snoozedUntil: context.workspaceState.get<number>(SNOOZED_UNTIL_KEY),
		folderConfigurations: folders.map(readEffectiveConfigurations),
		// A thunk, so the workspace scan only runs once the cheap conditions
		// have already passed.
		hasManifest: looksLikeWinAppWorkspace
	});
	if (!shouldOffer) {
		return;
	}

	const yes = 'Yes';
	const notNow = 'Not Now';
	const never = "Don't Ask Again";

	const choice = await vscode.window.showInformationMessage(
		'This looks like a WinApp project, but there is no launch configuration to build and debug it. Add one?',
		yes,
		notNow,
		never
	);

	if (choice === never) {
		await context.globalState.update(DISMISSED_KEY, true);
		return;
	}

	if (choice === notNow) {
		await context.workspaceState.update(SNOOZED_UNTIL_KEY, launchOfferSnoozeUntil());
		return;
	}

	if (choice === yes) {
		await generateLaunchConfiguration();
	}
}

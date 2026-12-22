/**
 * E2E regression for #320: "Not Now" on the add-launch-configuration offer
 * must persist across a reload of the same workspace.
 */

import { test, expect, _electron as electron, type ElectronApplication, type Page } from '@playwright/test';
import * as path from 'path';
import * as fs from 'fs';
import * as os from 'os';
import { dismissStartupDialogs, extensionLaunchArgs, runCommand } from './helpers';

const VSCODE_EXE =
    process.env.VSCODE_PATH ??
    path.join(os.homedir(), 'AppData', 'Local', 'Programs', 'Microsoft VS Code', 'Code.exe');

const EXTENSION_ARGS = extensionLaunchArgs([
    'ms-dotnettools.csdevkit',
    'ms-dotnettools.csharp',
    'ms-dotnettools.vscode-dotnet-runtime',
]);

const OFFER_TEXT = /looks like a WinApp project, but there is no launch configuration/;

let tempRoot: string;
let workspacePath: string;
let userDataPath: string;

test.beforeAll(() => {
    tempRoot = fs.mkdtempSync(path.join(os.tmpdir(), 'launch-offer-e2e-'));
    workspacePath = path.join(tempRoot, 'workspace');
    userDataPath = path.join(tempRoot, 'profile');
    fs.mkdirSync(workspacePath, { recursive: true });
    fs.copyFileSync(
        path.resolve(__dirname, '..', 'fixtures', 'winui-gallery.appxmanifest'),
        path.join(workspacePath, 'Package.appxmanifest'),
    );

    const userSettingsDir = path.join(userDataPath, 'User');
    fs.mkdirSync(userSettingsDir, { recursive: true });
    fs.writeFileSync(
        path.join(userSettingsDir, 'settings.json'),
        JSON.stringify({
            'workbench.startupEditor': 'none',
            'workbench.tips.enabled': false,
            'security.workspace.trust.enabled': false,
            'update.mode': 'none',
            'telemetry.telemetryLevel': 'off',
        }, null, 2),
    );
});

test.afterAll(() => {
    fs.rmSync(tempRoot, { recursive: true, force: true });
});

/** Launch on the shared profile, so the second launch is a reload of the first. */
async function launch(): Promise<{ app: ElectronApplication; page: Page }> {
    const app = await electron.launch({
        executablePath: VSCODE_EXE,
        args: [
            workspacePath,
            '--new-window',
            `--user-data-dir=${userDataPath}`,
            ...EXTENSION_ARGS,
            '--disable-telemetry',
            '--skip-release-notes',
            '--disable-workspace-trust',
        ],
        timeout: 30_000,
    });
    const page = await app.firstWindow();
    await page.waitForLoadState('domcontentloaded');
    await page.waitForTimeout(3_000);
    await dismissStartupDialogs(page);
    return { app, page };
}

test('"Not Now" keeps the launch configuration offer hidden after a reload', async () => {
    test.setTimeout(180_000);

    const first = await launch();
    try {
        const toast = first.page.locator('.notification-toast').filter({ hasText: OFFER_TEXT });
        await expect(toast).toBeVisible({ timeout: 30_000 });
        // The first-run onboarding overlay can appear late and intercept the click.
        await expect(async () => {
            await dismissStartupDialogs(first.page);
            await toast.getByRole('button', { name: 'Not Now' }).click({ timeout: 3_000 });
        }).toPass({ timeout: 45_000 });
        await expect(toast).toBeHidden();
    } finally {
        await first.app.close();
    }

    const second = await launch();
    try {
        // Same budget the first launch needed to show it, so absence is meaningful.
        await second.page.waitForTimeout(30_000);
        // A repeat offer can skip the toast and land only in the Notification Center.
        await dismissStartupDialogs(second.page);
        await runCommand(second.page, 'Notifications: Show Notifications');
        const center = second.page.locator('.notifications-center');
        await expect(center).toBeVisible();
        await expect(center).not.toContainText(OFFER_TEXT);
    } finally {
        await second.app.close();
    }
});

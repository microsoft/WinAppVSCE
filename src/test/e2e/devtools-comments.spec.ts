/**
 * E2E: WinApp: Open DevTools Comments, with no app running, finds the comments file where the CLI keeps it
 * (the git repo root) when VS Code has a project folder inside the repo open.
 */

import { test, expect } from '@playwright/test';
import * as fs from 'fs';
import * as os from 'os';
import * as path from 'path';
import { launchVSCode, runCommand, teardown, getWebviewFrameWaitingFor, type VSCodeTestContext } from './helpers';

let ctx: VSCodeTestContext | undefined;
let repo: string | undefined;

test.afterAll(async () => {
    if (ctx) { await teardown(ctx); }
    if (repo) { fs.rmSync(repo, { recursive: true, force: true }); }
});

test('Open DevTools Comments opens the repo-root comments file from a project folder', async () => {
    test.setTimeout(180_000);
    repo = fs.mkdtempSync(path.join(os.tmpdir(), 'devtools-comments-'));
    const app = path.join(repo, 'src', 'App');
    fs.mkdirSync(app, { recursive: true });
    fs.mkdirSync(path.join(repo, '.git'));
    fs.mkdirSync(path.join(repo, '.winapp'));
    fs.writeFileSync(path.join(repo, '.winapp', 'ui-comments.json'), JSON.stringify({ version: 1, comments: [] }));
    fs.writeFileSync(path.join(app, 'App.csproj'), '<Project Sdk="Microsoft.NET.Sdk"></Project>');

    ctx = await launchVSCode(app, { openManifest: false });
    await runCommand(ctx.page, 'WinApp: Open DevTools Comments');

    const frame = await getWebviewFrameWaitingFor(ctx.page, '#comments-host', 60_000);
    await expect(frame.locator('#tab-comments')).toHaveAttribute('aria-selected', 'true', { timeout: 30_000 });
    await expect(frame.locator('.comment-store-error')).toHaveCount(0);
    await expect(ctx.page.locator('.notification-toast', { hasText: 'No saved DevTools comments' })).toHaveCount(0);
});

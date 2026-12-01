/**
 * Custom Text Editor Provider for appxmanifest.xml files.
 * Opens a webview-based form editor when an appxmanifest.xml is opened.
 */

import * as vscode from 'vscode';
import * as path from 'path';
import * as fs from 'fs';
import * as crypto from 'crypto';
import { execFile } from 'child_process';
import { requireTrustedWorkspace } from '../workspace-trust';
import { parseManifest, hideXmlNoise, applyFieldChange, addCapability, removeCapability, addPackageDependency, removePackageDependency, addTargetDeviceFamily, removeTargetDeviceFamily, moveTargetDeviceFamily, movePackageDependency, addMainPackageDependency, removeMainPackageDependency, moveMainPackageDependency, addDriverConstraint, removeDriverConstraint, moveDriverConstraint, addOSPackageDependency, removeOSPackageDependency, moveOSPackageDependency, addHostRuntimeDependency, removeHostRuntimeDependency, moveHostRuntimeDependency, addExternalDependency, removeExternalDependency, moveExternalDependency, addApplication, removeApplication, addExtension, removeExtension, updateExtensionField, addResource, removeResource, moveResource, setShowNameOnTiles, addPhoneIdentity, removePhoneIdentity, removeVisualAsset } from './manifest-parser';
import { validateManifest } from './manifest-validator';
import { getWebviewContent } from './webview-content';
import { WebviewToExtensionMessage } from './manifest-types';
import { getWinappCliPath, WINAPP_CLI_CALLER_VALUE } from '../winapp-cli-utils';
import { SchemaModel } from '../manifest-schema/schema-model';
import { AssetCopyTokenStore } from './asset-copy-token-store';
import { detectProjectAppKind } from './project-app-kind';
import type { ProjectAppKind } from '../manifest-schema/semantic-validation';
import { MrtResolution, checkAspectRatio, getImageDimensions, relativeImagePathOrCopy, resolveManifestImagePath } from './image-utils';
import { applyFlushedChanges, documentParses } from './flush-changes';

/** Debounce window for external document changes (e.g. typing in the XML text editor). */
const EXTERNAL_CHANGE_DEBOUNCE_MS = 250;

export class ManifestEditorProvider implements vscode.CustomTextEditorProvider {
    public static readonly viewType = 'winapp.manifestEditor';

    constructor(
        private readonly context: vscode.ExtensionContext,
        private readonly getSchema: () => SchemaModel,
    ) {}

    public static register(context: vscode.ExtensionContext, getSchema: () => SchemaModel): vscode.Disposable {
        const provider = new ManifestEditorProvider(context, getSchema);
        return vscode.window.registerCustomEditorProvider(
            ManifestEditorProvider.viewType,
            provider,
            {
                webviewOptions: { retainContextWhenHidden: true },
                supportsMultipleEditorsPerDocument: false,
            },
        );
    }

    public async resolveCustomTextEditor(
        document: vscode.TextDocument,
        webviewPanel: vscode.WebviewPanel,
        _token: vscode.CancellationToken,
    ): Promise<void> {
        // When opened from Source Control diff or other non-file contexts,
        // fall back to the default text editor so the user sees a proper diff.
        if (document.uri.scheme !== 'file') {
            webviewPanel.webview.html = '';
            await vscode.commands.executeCommand('vscode.openWith', document.uri, 'default');
            return;
        }

        const manifestDir = vscode.Uri.file(path.dirname(document.uri.fsPath));
        const resourceRoots: vscode.Uri[] = [this.context.extensionUri, manifestDir];
        // Include workspace folder roots so relative paths with ".." can resolve
        if (vscode.workspace.workspaceFolders) {
            for (const wf of vscode.workspace.workspaceFolders) {
                resourceRoots.push(wf.uri);
            }
        }
        webviewPanel.webview.options = {
            enableScripts: true,
            localResourceRoots: resourceRoots,
        };

        const freshNonce = () => crypto.randomBytes(16).toString('hex');
        const manifestDirUri = webviewPanel.webview.asWebviewUri(manifestDir).toString();

        // Track whether we're currently applying an edit to avoid feedback loops
        let isApplyingEdit = false;
        let externalChangeTimer: NodeJS.Timeout | undefined;
        // Text produced by a save-flush edit. VS Code applies save-participant edits outside
        // applyEdit, so isApplyingEdit cannot cover them; match on the result instead.
        let pendingFlushText: string | null = null;
        const assetCopyTokens = new AssetCopyTokenStore();
        // The project file decides UWP vs desktop for template manifests; read it once per panel.
        let projectKind: ProjectAppKind | undefined;
        const projectKindReady = detectProjectAppKind(path.dirname(document.uri.fsPath))
            .then(kind => { projectKind = kind; });

        /** Load the editor document. Reassigning `webview.html` destroys all webview UI state,
            so this runs once per panel: parse failures surface as an overlay instead. */
        const showEditorView = () => {
            webviewPanel.webview.html = getWebviewContent(webviewPanel.webview, freshNonce(), manifestDirUri);
            // The editor will send 'ready' once loaded, which triggers updateWebview
        };

        // Table-driven dispatch for simple XML operations
        const simpleDispatch: Record<string, (text: string, msg: any) => string> = {
            addCapability: (t, m) => addCapability(t, m.capability),
            removeCapability: (t, m) => removeCapability(t, m.capability),
            addPhoneIdentity: (t) => addPhoneIdentity(t),
            removePhoneIdentity: (t) => removePhoneIdentity(t),
            addResource: (t, m) => addResource(t, m.resource),
            removeResource: (t, m) => removeResource(t, m.index),
            moveResource: (t, m) => moveResource(t, m.index, m.direction),
            addPackageDependency: (t, m) => addPackageDependency(t, m.dependency),
            removePackageDependency: (t, m) => removePackageDependency(t, m.index),
            movePackageDependency: (t, m) => movePackageDependency(t, m.index, m.direction),
            addTargetDeviceFamily: (t, m) => addTargetDeviceFamily(t, m.family),
            removeTargetDeviceFamily: (t, m) => removeTargetDeviceFamily(t, m.index),
            moveTargetDeviceFamily: (t, m) => moveTargetDeviceFamily(t, m.index, m.direction),
            addMainPackageDependency: (t, m) => addMainPackageDependency(t, m.dependency),
            removeMainPackageDependency: (t, m) => removeMainPackageDependency(t, m.index),
            moveMainPackageDependency: (t, m) => moveMainPackageDependency(t, m.index, m.direction),
            addDriverConstraint: (t, m) => addDriverConstraint(t, m.constraint),
            removeDriverConstraint: (t, m) => removeDriverConstraint(t, m.index),
            moveDriverConstraint: (t, m) => moveDriverConstraint(t, m.index, m.direction),
            addOSPackageDependency: (t, m) => addOSPackageDependency(t, m.dependency),
            removeOSPackageDependency: (t, m) => removeOSPackageDependency(t, m.index),
            moveOSPackageDependency: (t, m) => moveOSPackageDependency(t, m.index, m.direction),
            addHostRuntimeDependency: (t, m) => addHostRuntimeDependency(t, m.dependency),
            removeHostRuntimeDependency: (t, m) => removeHostRuntimeDependency(t, m.index),
            moveHostRuntimeDependency: (t, m) => moveHostRuntimeDependency(t, m.index, m.direction),
            addExternalDependency: (t, m) => addExternalDependency(t, m.dependency),
            removeExternalDependency: (t, m) => removeExternalDependency(t, m.index),
            moveExternalDependency: (t, m) => moveExternalDependency(t, m.index, m.direction),
            addApplication: (t) => addApplication(t),
            removeApplication: (t, m) => removeApplication(t, m.index),
            addExtension: (t, m) => addExtension(t, m.index, m.xml),
            removeExtension: (t, m) => removeExtension(t, m.appIndex, m.extIndex),
            updateExtensionField: (t, m) => updateExtensionField(t, m.appIndex, m.extIndex, m.fieldPath, m.value, m.isTextContent, m.elementPath),
            setShowNameOnTiles: (t, m) => setShowNameOnTiles(t, m.appIndex, m.tiles),
        };

        /** Copy a file into the manifest's Assets folder without overwriting; returns the manifest-relative path. */
        function copyIntoAssets(sourcePath: string): string {
            const assetsDir = path.join(path.dirname(document.uri.fsPath), 'Assets');
            fs.mkdirSync(assetsDir, { recursive: true });
            const fileName = path.basename(sourcePath);
            const ext = path.extname(fileName);
            const base = path.basename(fileName, ext);
            let destName = fileName;
            for (let counter = 1; fs.existsSync(path.join(assetsDir, destName)); counter++) {
                destName = `${base}_${counter}${ext}`;
            }
            fs.copyFileSync(sourcePath, path.join(assetsDir, destName));
            return `Assets\\${destName}`;
        }

        /** Show a native file picker starting in the manifest directory; returns the picked path. */
        async function pickFile(title: string, filters: Record<string, string[]>): Promise<string | undefined> {
            const filePath = await vscode.window.showOpenDialog({
                canSelectFiles: true, canSelectFolders: false, canSelectMany: false,
                title, filters,
                defaultUri: vscode.Uri.file(path.dirname(document.uri.fsPath)),
            });
            return filePath && filePath.length > 0 ? filePath[0].fsPath : undefined;
        }

        /** Browse for a file and return its path relative to the manifest directory. */
        async function browseAndApplyField(title: string, filters: Record<string, string[]>): Promise<string | undefined> {
            const picked = await pickFile(title, filters);
            return picked ? path.relative(path.dirname(document.uri.fsPath), picked) : undefined;
        }

        /** Send the current document state to the webview. */
        const updateWebview = (forceAll = false) => {
            const text = document.getText();
            let data;
            try {
                data = parseManifest(text, { projectKind });
            } catch (e) {
                // Surface the failure as an overlay rather than rebuilding the document, which
                // would wipe tab/scroll/expanded-field state every time the XML is transiently bad.
                const errMsg = e instanceof Error ? e.message : String(e);
                webviewPanel.webview.postMessage({ type: 'parseError', message: errMsg });
                return;
            }
            const errors = validateManifest(data, this.getSchema());
            webviewPanel.webview.postMessage({ type: 'update', data, errors, forceAll });
        };

        /** Refresh only the error list, leaving the form untouched. After our own save-flush edit
            the form already matches the document, and re-rendering would rebuild the inputs from
            the document value, discarding anything typed since the flush. */
        const refreshValidationOnly = () => {
            let data;
            try {
                data = parseManifest(document.getText(), { projectKind });
            } catch {
                // A flush only edits text that parses, so this is unexpected: fall back to the
                // full path, which raises the overlay.
                updateWebview(true);
                return;
            }
            webviewPanel.webview.postMessage({
                type: 'validationErrors',
                errors: validateManifest(data, this.getSchema()),
            });
        };

        // The editor document loads even when the XML is currently unparseable: it posts 'ready',
        // and the resulting updateWebview raises the overlay over the empty form.
        showEditorView();

        // Listen for document changes (e.g., from the text editor, undo, or external edits).
        // Debounced: re-rendering mid-word is wasted work and half-typed XML doesn't parse.
        const changeDocSub = vscode.workspace.onDidChangeTextDocument(e => {
            if (e.document.uri.toString() !== document.uri.toString() || isApplyingEdit) { return; }
            // A save with no content change still raises this event; there is nothing to re-render.
            if (e.contentChanges.length === 0) { return; }
            // A save-flush edit echoing back is our own write, not an external one. Treating it as
            // external would discard input typed since the flush and overwrite the focused field,
            // which loses keystrokes outright when autosave is on.
            const isFlushEcho = pendingFlushText !== null && e.document.getText() === pendingFlushText;
            if (isFlushEcho) {
                pendingFlushText = null;
            } else {
                // Drop input still in the webview's 300ms debounce before the re-render: it was
                // typed against the pre-edit document, so replaying it would overwrite the change.
                webviewPanel.webview.postMessage({ type: 'externalChange' });
            }
            if (externalChangeTimer) { clearTimeout(externalChangeTimer); }
            externalChangeTimer = setTimeout(() => {
                externalChangeTimer = undefined;
                // A genuine external change (undo, redo, text editor) force-updates all fields.
                // Our own echo only refreshes validation: re-rendering would rebuild the
                // Applications inputs and drop characters typed since the save.
                if (isFlushEcho) { refreshValidationOnly(); } else { updateWebview(true); }
            }, EXTERNAL_CHANGE_DEBOUNCE_MS);
        });

        // Flush pending webview input changes before save so Ctrl+S captures edits
        // that are still in the 300ms debounce window.
        let pendingSaveResolve: ((edits: vscode.TextEdit[]) => void) | null = null;
        let pendingSaveNonce: string | null = null;
        const willSaveSub = vscode.workspace.onWillSaveTextDocument(e => {
            if (e.document.uri.toString() === document.uri.toString()) {
                e.waitUntil(new Promise<vscode.TextEdit[]>((resolve) => {
                    const nonce = crypto.randomUUID();
                    pendingSaveResolve = resolve;
                    pendingSaveNonce = nonce;
                    webviewPanel.webview.postMessage({ type: 'flushChanges', nonce });
                    // Timeout fallback — don't block save forever
                    setTimeout(() => {
                        if (pendingSaveNonce === nonce) {
                            pendingSaveResolve = null;
                            pendingSaveNonce = null;
                            resolve([]);
                        }
                    }, 500);
                }));
            }
        });

        // Asset regeneration runs the CLI, so the editor hides it until the workspace is trusted.
        const postWorkspaceTrust = () => webviewPanel.webview.postMessage(
            { type: 'workspaceTrust', trusted: vscode.workspace.isTrusted });
        const trustSub = vscode.workspace.onDidGrantWorkspaceTrust(postWorkspaceTrust);

        webviewPanel.onDidDispose(() => {
            if (externalChangeTimer) { clearTimeout(externalChangeTimer); }
            changeDocSub.dispose();
            willSaveSub.dispose();
            trustSub.dispose();
        });

        // Handle messages from the webview
        webviewPanel.webview.onDidReceiveMessage(async (message: WebviewToExtensionMessage) => {
            const originalText = document.getText();
            // Edits locate elements by text search, so CDATA and comments are hidden while they run.
            // Unparseable text is never edited, and skipping it keeps the scan linear.
            const parses = documentParses(originalText);
            const noise = parses ? hideXmlNoise(originalText) : { xml: originalText, restore: (s: string) => s };
            const text = noise.xml;
            let newText: string | undefined;

            try {
                // Table-driven dispatch for simple XML operations
                if (simpleDispatch[message.type]) {
                    newText = simpleDispatch[message.type](text, message);
                } else {
                    switch (message.type) {
                        case 'ready':
                            postWorkspaceTrust();
                            await projectKindReady;
                            updateWebview();
                            return;

                        case 'changesFlushed': {
                            // Apply all pending field changes and resolve the save promise
                            // Match nonce to prevent stale resolution from rapid double-saves
                            if (pendingSaveResolve && message.nonce === pendingSaveNonce) {
                                const resolve = pendingSaveResolve;
                                pendingSaveResolve = null;
                                pendingSaveNonce = null;
                                // The nonce is already cleared, so the 500ms fallback can no longer
                                // resolve this save. Guarantee it completes even if a change throws.
                                let edits: vscode.TextEdit[] = [];
                                try {
                                    const { text: result, failed } = applyFlushedChanges(originalText, message.changes);
                                    if (result !== originalText) {
                                        edits = [vscode.TextEdit.replace(new vscode.Range(0, 0, document.lineCount, 0), result)];
                                        // Suppress the echo of this edit so it is not mistaken for
                                        // an external change (see onDidChangeTextDocument).
                                        pendingFlushText = result;
                                    }
                                    if (failed.length > 0) {
                                        // The webview already emptied its queue, so these edits are
                                        // gone. Say which ones rather than failing silently.
                                        vscode.window.showWarningMessage(
                                            `Manifest edit failed for ${failed.join(', ')}. Re-apply the change and save again.`,
                                        );
                                        updateWebview(true);
                                    }
                                } catch (err) {
                                    console.warn('[ManifestEditor] Flushing pending changes failed:', err);
                                    edits = [];
                                } finally {
                                    resolve(edits);
                                }
                            }
                            return;
                        }

                        case 'openAsText':
                            // The parse-error overlay opens beside itself so the visual editor
                            // stays open, as its message says. Other entry points replace the tab.
                            await vscode.commands.executeCommand(
                                'vscode.openWith',
                                document.uri,
                                'default',
                                message.beside ? vscode.ViewColumn.Beside : undefined,
                            );
                            return;

                        case 'checkImagePath': {
                            const imgPath = message.imagePath;
                            const manifestDirPath = path.dirname(document.uri.fsPath);

                            // An MSIX manifest references the unqualified asset name; MRT resolves it
                            // at runtime against qualifier-suffixed files (Logo.scale-200.png).
                            const postFound = (resolution: MrtResolution): void => {
                                const dims = getImageDimensions(resolution.resolvedPath);
                                const aspectWarning = dims
                                    ? checkAspectRatio(message.field, dims.width, dims.height, resolution.qualifiers)
                                    : null;
                                // The webview builds preview URIs relative to the manifest folder, so
                                // anything outside it has to be sent as an absolute webview URI.
                                const previewRelative = path.relative(manifestDirPath, resolution.resolvedPath);
                                const insideManifestDir = previewRelative !== ''
                                    && !previewRelative.startsWith('..')
                                    && !path.isAbsolute(previewRelative);
                                const previewPath = insideManifestDir
                                    ? previewRelative.replace(/\\/g, '/')
                                    : webviewPanel.webview.asWebviewUri(vscode.Uri.file(resolution.resolvedPath)).toString();
                                webviewPanel.webview.postMessage({
                                    type: 'imagePathStatus',
                                    field: message.field,
                                    index: message.index,
                                    status: 'found',
                                    aspectWarning: aspectWarning || undefined,
                                    previewPath: resolution.isExact ? undefined : previewPath,
                                });
                            };

                            const workspaceRoots = (vscode.workspace.workspaceFolders ?? []).map(wf => wf.uri.fsPath);
                            const outcome = resolveManifestImagePath(manifestDirPath, imgPath, workspaceRoots);

                            if (outcome.status === 'found') {
                                postFound(outcome.resolution);
                            } else if (outcome.status === 'external') {
                                const copyToken = assetCopyTokens.issue(outcome.sourcePath);
                                webviewPanel.webview.postMessage({ type: 'imagePathStatus', field: message.field, index: message.index, status: 'external', copyToken });
                            } else if (outcome.status === 'outsideRoots') {
                                webviewPanel.webview.postMessage({ type: 'imagePathStatus', field: message.field, index: message.index, status: 'outsideRoots' });
                            } else {
                                webviewPanel.webview.postMessage({ type: 'imagePathStatus', field: message.field, index: message.index, status: 'notFound' });
                            }
                            return;
                        }

                        case 'copyToAssets': {
                            const sourcePath = assetCopyTokens.consume(message.copyToken);
                            if (!sourcePath) {
                                updateWebview(true);
                                return;
                            }
                            newText = applyFieldChange(text, message.section, message.field, copyIntoAssets(sourcePath), message.index);
                            break;
                        }

                        case 'fieldChanged':
                            newText = applyFieldChange(text, message.section, message.field, message.value, message.index, message.subIndex);
                            break;

                        case 'removeVisualAsset': {
                            const veField = message.field.replace('visualElements.', '');
                            newText = removeVisualAsset(text, message.index, veField);
                            break;
                        }

                        case 'packageTypeChanged': {
                            // Set/clear the three mutually exclusive package type properties
                            let result = text;
                            result = applyFieldChange(result, 'properties', 'framework', message.value === 'framework' ? 'true' : '');
                            result = applyFieldChange(result, 'properties', 'resourcePackage', message.value === 'resource' ? 'true' : '');
                            result = applyFieldChange(result, 'properties', 'modificationPackage', message.value === 'modification' ? 'true' : '');
                            newText = result;
                            break;
                        }

                        case 'browseFile': {
                            const relPath = await browseAndApplyField('Select JSON file', { 'JSON': ['json'] });
                            if (!relPath) { return; }
                            newText = updateExtensionField(text, message.appIndex, message.extIndex, message.fieldPath, relPath, true, message.elementPath);
                            break;
                        }

                        case 'browseImage': {
                            const picked = await pickFile('Select image', { 'Images': ['png', 'jpg', 'jpeg', 'svg', 'ico'] });
                            if (!picked) { return; }
                            // A package can't reference files outside it, so copy those in rather than
                            // writing a "..\" path that only leads to a second copy step.
                            const workspaceRoots = (vscode.workspace.workspaceFolders ?? []).map(wf => wf.uri.fsPath);
                            const value = relativeImagePathOrCopy(path.dirname(document.uri.fsPath), workspaceRoots, picked)
                                ?? copyIntoAssets(picked);
                            newText = applyFieldChange(text, message.section, message.field, value, message.index);
                            break;
                        }

                        case 'browseExe': {
                            const relPath = await browseAndApplyField('Select executable', { 'Executables': ['exe'] });
                            if (!relPath) { return; }
                            newText = applyFieldChange(text, message.section, message.field, relPath, message.index);
                            break;
                        }

                        case 'updateAssets': {
                            if (!requireTrustedWorkspace()) { return; }
                            const imagePath = await vscode.window.showOpenDialog({
                                canSelectFiles: true,
                                canSelectFolders: false,
                                canSelectMany: false,
                                title: 'Select source image for assets',
                                filters: { 'Images': ['png', 'jpg', 'jpeg', 'svg'] },
                            });
                            if (!imagePath || imagePath.length === 0) { return; }

                            const cliPath = getWinappCliPath(this.context.extensionPath);
                            const cwd = path.dirname(document.uri.fsPath);

                            await vscode.window.withProgress(
                                { location: vscode.ProgressLocation.Notification, title: 'Regenerating assets…', cancellable: false },
                                () => new Promise<void>((resolve, reject) => {
                                    execFile(cliPath, ['manifest', 'update-assets', imagePath[0].fsPath], { cwd, env: { ...process.env, WINAPP_CLI_CALLER: WINAPP_CLI_CALLER_VALUE } }, (error) => {
                                        if (error) {
                                            vscode.window.showErrorMessage(`Asset regeneration failed: ${error.message}`);
                                            reject(error);
                                        } else {
                                            resolve();
                                        }
                                    });
                                }),
                            );

                            webviewPanel.webview.postMessage({ type: 'refreshImages' });
                            return;
                        }
                    }
                }
            } catch (err) {
                const errMsg = err instanceof Error ? err.message : String(err);
                console.warn('[ManifestEditor] XML manipulation failed:', err);
                vscode.window.showErrorMessage(`Manifest edit failed: ${errMsg}`);
                return;
            }

            if (newText !== undefined && newText !== text) {
                // A debounced edit can arrive after the document stopped parsing. Rewriting it from
                // XML we could not parse would clobber what the user is typing in the text editor.
                if (!parses) {
                    return;
                }
                newText = noise.restore(newText);
                isApplyingEdit = true;
                try {
                    const edit = new vscode.WorkspaceEdit();
                    edit.replace(
                        document.uri,
                        new vscode.Range(0, 0, document.lineCount, 0),
                        newText,
                    );
                    await vscode.workspace.applyEdit(edit);
                } finally {
                    isApplyingEdit = false;
                }

                // Update webview with the new state (including validation)
                updateWebview();
            }
        });
    }
}

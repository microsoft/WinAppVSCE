/**
 * The panel's UI comments: reading the list, adding, editing, resolving and deleting.
 * Comments live in the app's repo, so the CLI fills in what the engine's list lacks.
 */

import { DevToolsClient } from './devtools-client';
import { DevToolsCli } from './devtools-cli';
import { CommentPayload, ExtensionToWebviewMessage, WebviewToExtensionMessage } from './devtools-types';

/** How often the list is re-read while the Comments tab is showing; the protocol has no comment event. */
const COMMENT_POLL_MS = 1500;
/** How often the tab badge is refreshed while the tree tab is showing. */
const COMMENT_BACKGROUND_POLL_MS = 6000;

/** The fields of the engine's `Comment.list` rows the panel uses. */
interface CommentListResult {
    comments?: {
        id: string;
        text: string;
        status?: string;
        element?: string;
        handle?: string;
        file?: string;
        uri?: string;
        line?: number;
        anchor?: string;
        placed?: boolean;
    }[];
}

/** What the comments need from the panel that owns them. */
export interface CommentsHost {
    readonly cli: DevToolsCli;
    readonly sourceRoot: string;
    readonly processId: number | undefined;
    client(): DevToolsClient | undefined;
    connected(): boolean;
    disposed(): boolean;
    panelVisible(): boolean;
    post(message: ExtensionToWebviewMessage): void;
    log(message: string): void;
    reportError(error: unknown): void;
}

type CommentMessage = Extract<WebviewToExtensionMessage,
    { type: 'loadComments' | 'commentsHidden' | 'addComment' | 'resolveComment' | 'deleteComment' }>;

export class PanelComments {
    /** Whether the Comments tab is showing. */
    visible = false;
    private poll: NodeJS.Timeout | undefined;
    private ticks = 0;
    private refreshing = false;
    private lastJson = '';
    private lastLiveJson = '';
    /** The CLI's view of each comment (current line, placement note), keyed by id. */
    private details = new Map<string, CommentPayload>();
    private detailsStale = true;

    constructor(private readonly host: CommentsHost) {}

    static handles(message: WebviewToExtensionMessage): message is CommentMessage {
        return ['loadComments', 'commentsHidden', 'addComment', 'resolveComment', 'deleteComment'].includes(message.type);
    }

    /** Editing XAML moves declarations, so lines are re-resolved on the next read. */
    sourceSaved(): void {
        this.detailsStale = true;
        if (this.visible) { this.refreshQuietly(); }
    }

    refreshQuietly(): void {
        void this.refresh().catch(error => this.host.reportError(error));
    }

    /** Polled fast while the tab shows and slowly otherwise, so the badge stays current. */
    startPoll(): void {
        if (this.poll) { return; }
        const slowEvery = Math.max(1, Math.round(COMMENT_BACKGROUND_POLL_MS / COMMENT_POLL_MS));
        this.poll = setInterval(() => {
            // Offline, the list comes from a CLI process, so it is re-read only on demand.
            if (this.host.disposed() || !this.host.panelVisible() || !this.host.connected()) { return; }
            if (!this.visible && ++this.ticks % slowEvery !== 0) { return; }
            void this.refresh(false).catch(error => this.host.reportError(error));
        }, COMMENT_POLL_MS);
    }

    stopPoll(): void {
        if (!this.poll) { return; }
        clearInterval(this.poll);
        this.poll = undefined;
    }

    /** Reads the list from the engine while connected, else from the CLI; posts only changes unless forced. */
    async refresh(force = true): Promise<void> {
        const client = this.host.client();
        if (this.host.disposed() || this.refreshing) { return; }
        this.refreshing = true;
        try {
            let comments: CommentPayload[];
            let storeError: string | undefined;
            if (client && this.host.connected()) {
                comments = (await client.send<CommentListResult>('Comment.list', {})).comments?.map(row => ({
                    id: row.id,
                    text: row.text,
                    status: row.status,
                    element: row.element,
                    // An off-screen comment's handle is "0", which selects nothing.
                    handle: row.placed && row.handle && row.handle !== '0' ? row.handle : undefined,
                    anchored: !!row.anchor,
                    file: row.file || row.uri,
                    line: row.line,
                })) ?? [];
                if (!this.host.connected()) { return; }
                const changed = JSON.stringify(comments) !== this.lastLiveJson;
                this.lastLiveJson = JSON.stringify(comments);
                if (force || changed || this.detailsStale) { await this.loadDetails(); }
                // The engine reports where a comment was made; the CLI knows where that element is now.
                comments = comments.map(comment => {
                    const detail = this.details.get(comment.id);
                    return detail ? {
                        ...comment,
                        file: detail.file ?? comment.file,
                        line: detail.line ?? comment.line,
                        requiresConfirmation: detail.requiresConfirmation,
                        diagnostic: !comment.handle || detail.requiresConfirmation ? detail.diagnostic : undefined,
                    } : comment;
                });
            } else {
                try {
                    comments = await this.host.cli.comments(this.host.sourceRoot);
                } catch (error) {
                    comments = [];
                    storeError = error instanceof Error ? error.message : String(error);
                }
            }
            // A live reply that raced a disconnect must not bring back process-local handles.
            if (client && !this.host.connected()) { return; }
            const json = JSON.stringify([comments, storeError]);
            if (!force && json === this.lastJson) { return; }
            this.lastJson = json;
            this.host.post({ type: 'comments', comments, storeError });
        } finally {
            this.refreshing = false;
        }
    }

    /** The engine's list stays authoritative, so a failed CLI read only keeps the old details. */
    private async loadDetails(): Promise<void> {
        this.detailsStale = false;
        try {
            const details = await this.host.cli.comments(this.host.sourceRoot);
            this.details = new Map(details.map(detail => [detail.id, detail]));
        } catch (error) {
            this.host.log(`Reading saved comment details failed: ${error instanceof Error ? error.message : String(error)}`);
        }
    }

    async handleMessage(message: CommentMessage): Promise<void> {
        const client = this.host.client();
        switch (message.type) {
            case 'loadComments':
                this.visible = true;
                this.startPoll();
                await this.refresh(true);
                return;

            case 'commentsHidden':
                this.visible = false;
                return;

            case 'addComment': {
                if (!client) {
                    this.host.post({ type: 'commentError', requestId: message.requestId, message: 'Not connected to the app, so the comment cannot be anchored.' });
                    return;
                }
                const failure = message.id
                    ? await this.edit(message.handle, message.id, message.text)
                    : await this.add(client, message.handle, message.text);
                if (failure) {
                    this.host.log(`Comment.add failed: ${failure}`);
                    this.host.post({ type: 'commentError', requestId: message.requestId, message: failure });
                } else {
                    this.host.post({ type: 'commentAdded', requestId: message.requestId });
                }
                await this.refresh(true);
                return;
            }

            case 'resolveComment':
            case 'deleteComment': {
                const resolve = message.type === 'resolveComment';
                try {
                    if (client && this.host.connected()) {
                        await client.send(resolve ? 'Comment.resolve' : 'Comment.delete', { id: message.id });
                    } else {
                        await this.host.cli.changeComment(this.host.sourceRoot, message.id, resolve ? 'resolve' : 'delete');
                    }
                    if (resolve) { this.host.post({ type: 'commentResolved', id: message.id }); }
                } catch (err) {
                    const text = err instanceof Error ? err.message : String(err);
                    this.host.log(`Comment.${resolve ? 'resolve' : 'delete'} failed: ${text}`);
                    this.host.post({ type: 'commentError', message: text });
                }
                await this.refresh(true);
                return;
            }
        }
    }

    /** A stale handle must not silently retarget a draft to a reused name. */
    private async add(client: DevToolsClient, handle: string, text: string): Promise<string | undefined> {
        if (!client.supports('Comment.add')) {
            return 'This app\u2019s DevTools engine does not support UI comments.';
        }
        try {
            await client.send('Comment.add', { handle, text });
            return undefined;
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            // The engine's failure is generic; the store itself says why (read-only, corrupt).
            const problem = await this.host.cli.commentStoreProblem(this.host.sourceRoot).catch(() => undefined);
            return problem ? `${problem} The comment was not saved.` : message;
        }
    }

    /** The protocol cannot replace a comment, so Edit uses the CLI writer, as the window does. */
    private async edit(handle: string, id: string, text: string): Promise<string | undefined> {
        if (this.host.processId === undefined) { return 'Not connected to the app, so the comment cannot be anchored.'; }
        try {
            // With --app the CLI writes to the app's own store, where Comment.add put it.
            await this.host.cli.run(['devtools', 'comments', 'add', '--from-element', handle, '--app',
                String(this.host.processId), '-t', text, '--id', id], this.host.sourceRoot);
            return undefined;
        } catch (err) {
            return err instanceof Error ? err.message : String(err);
        }
    }
}

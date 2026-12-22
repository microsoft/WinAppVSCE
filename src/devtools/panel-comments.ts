/**
 * The panel's UI comments: reading the list, adding, editing, resolving and deleting.
 * Comments live in the app's repo, so the CLI fills in what the engine's list lacks.
 */

import { DevToolsClient } from './devtools-client';
import { DevToolsCli } from './devtools-cli';
import { CommentPayload, ExtensionToWebviewMessage, WebviewToExtensionMessage } from './devtools-types';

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
    /** Changes when a comments-only panel becomes a running app's panel. */
    sourceRoot(): string;
    /** Changes when a comments-only panel becomes a running app's panel. */
    processId(): number | undefined;
    client(): DevToolsClient | undefined;
    connected(): boolean;
    disposed(): boolean;
    post(message: ExtensionToWebviewMessage): void;
    log(message: string): void;
    reportError(error: unknown): void;
    /** Asks before something that can't be undone; true to go ahead. */
    confirm(message: string, action: string): Promise<boolean>;
}

type CommentMessage = Extract<WebviewToExtensionMessage,
    { type: 'loadComments' | 'commentsHidden' | 'addComment' | 'resolveComment' | 'deleteComment' }>;

export class PanelComments {
    /** Whether the Comments tab is showing. */
    visible = false;
    private refreshing = false;
    /** A refresh asked for mid-read runs once it ends; true if any asker wanted it forced. */
    private rerun: boolean | undefined;
    private lastJson = '';
    private lastLiveJson = '';
    /** The comments the engine lists; it refuses to change any other, such as a resolved one. */
    private liveIds = new Set<string>();
    /** The CLI's view of each comment (current line, placement note), keyed by id. */
    private details = new Map<string, CommentPayload>();
    private detailsStale = true;
    /** Why the saved store could not be read (corrupt, unreadable); cleared by the next good read. */
    private detailsError: string | undefined;

    constructor(private readonly host: CommentsHost) {}

    static handles(message: WebviewToExtensionMessage): message is CommentMessage {
        return ['loadComments', 'commentsHidden', 'addComment', 'resolveComment', 'deleteComment'].includes(message.type);
    }

    /** Editing XAML moves declarations, so lines are re-resolved on the next read. */
    sourceSaved(): void {
        this.detailsStale = true;
        if (this.visible) { this.refreshQuietly(); }
    }

    /** Also how `Comment.changed` lands: the engine says something changed, and the list says what. */
    refreshQuietly(force = true): void {
        void this.refresh(force).catch(error => this.host.reportError(error));
    }

    /** One read at a time; a change reported mid-read gets one more read, so none is lost. */
    async refresh(force = true): Promise<void> {
        if (this.host.disposed()) { return; }
        if (this.refreshing) { this.rerun = this.rerun || force; return; }
        this.refreshing = true;
        try {
            await this.read(force);
        } finally {
            this.refreshing = false;
            const again = this.rerun;
            this.rerun = undefined;
            if (again !== undefined) { await this.refresh(again); }
        }
    }

    /** Reads the list from the engine while connected, else from the CLI; posts only changes unless forced. */
    private async read(force: boolean): Promise<void> {
        const client = this.host.client();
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
            this.liveIds = new Set(comments.map(comment => comment.id));
            const changed = JSON.stringify(comments) !== this.lastLiveJson;
            this.lastLiveJson = JSON.stringify(comments);
            // While the store is broken, every read re-checks it, so fixing the file clears the error.
            if (force || changed || this.detailsStale || this.detailsError) { await this.loadDetails(); }
            storeError = this.detailsError;
            if (storeError) { comments = []; }
            // The engine reports where a comment was made; the CLI knows where that element is now.
            comments = comments.map(comment => {
                const detail = this.details.get(comment.id);
                if (!detail) { return comment; }
                // The engine found the element on screen, so the CLI's offline doubt about its anchor does not apply.
                if (comment.handle) {
                    return { ...comment, file: detail.file ?? comment.file, line: detail.requiresConfirmation ? comment.line : detail.line ?? comment.line };
                }
                return {
                    ...comment,
                    file: detail.file ?? comment.file,
                    line: detail.requiresConfirmation ? undefined : detail.line ?? comment.line,
                    requiresConfirmation: detail.requiresConfirmation,
                    diagnostic: detail.diagnostic,
                };
            });
            // The engine lists only open comments; the CLI's read has the resolved ones the tab lists after them.
            const resolved = storeError ? [] : [...this.details.values()].filter(detail => detail.status === 'resolved' && !this.liveIds.has(detail.id));
            comments = comments.concat(resolved);
        } else {
            try {
                comments = await this.host.cli.comments(this.host.sourceRoot());
            } catch (error) {
                comments = [];
                storeError = error instanceof Error ? error.message : String(error);
            }
        }
        // A live reply that raced a disconnect must not bring back process-local handles.
        if (client && !this.host.connected()) { return; }
        // A newer read is queued, so this one may predate the change; let that one post.
        if (this.rerun !== undefined) { return; }
        const json = JSON.stringify([comments, storeError]);
        if (!force && json === this.lastJson) { return; }
        this.lastJson = json;
        this.host.post({ type: 'comments', comments, storeError });
    }

    /** The engine caches its list, so only the CLI's read of the file can say the store is broken. */
    private async loadDetails(): Promise<void> {
        this.detailsStale = false;
        try {
            const details = await this.host.cli.comments(this.host.sourceRoot());
            this.details = new Map(details.map(detail => [detail.id, detail]));
            this.detailsError = undefined;
        } catch (error) {
            const message = error instanceof Error ? error.message : String(error);
            this.host.log(`Reading saved comment details failed: ${message}`);
            // Only a store the CLI read and rejected is the user's to fix; a failed CLI call is not.
            this.detailsError = await this.host.cli.commentStoreProblem(this.host.sourceRoot()).catch(() => undefined);
        }
    }

    async handleMessage(message: CommentMessage): Promise<void> {
        const client = this.host.client();
        switch (message.type) {
            case 'loadComments':
                this.visible = true;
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
                const saved = message.id
                    ? { failure: await this.edit(message.handle, message.id, message.text), id: message.id }
                    : await this.add(client, message.handle, message.text);
                if (saved.failure) {
                    this.host.log(`Comment.add failed: ${saved.failure}`);
                    this.host.post({ type: 'commentError', requestId: message.requestId, message: saved.failure });
                } else {
                    this.host.post({ type: 'commentAdded', requestId: message.requestId, id: saved.id });
                }
                await this.refresh(true);
                return;
            }

            case 'resolveComment':
            case 'deleteComment': {
                const resolve = message.type === 'resolveComment';
                if (!resolve && !await this.host.confirm(
                    'Delete this comment? It is removed from the saved comments. To keep it as done, use Resolve.', 'Delete')) {
                    return;
                }
                try {
                    if (client && this.host.connected() && this.liveIds.has(message.id)) {
                        await client.send(resolve ? 'Comment.resolve' : 'Comment.delete', { id: message.id });
                    } else {
                        await this.host.cli.changeComment(this.host.sourceRoot(), message.id, resolve ? 'resolve' : 'delete');
                    }
                        } catch (err) {
                    const text = err instanceof Error ? err.message : String(err);
                    this.host.log(`Comment.${resolve ? 'resolve' : 'delete'} failed: ${text}`);
                    // The failure itself is generic; the store says why (read-only, corrupt).
                    const problem = await this.host.cli.commentStoreProblem(this.host.sourceRoot()).catch(() => undefined);
                    this.host.post({ type: 'commentError', message: problem ? `${problem} Nothing was changed.` : text });
                }
                await this.refresh(true);
                return;
            }
        }
    }

    /** A stale handle must not silently retarget a draft to a reused name. */
    private async add(client: DevToolsClient, handle: string, text: string): Promise<{ failure?: string; id?: string }> {
        if (!client.supports('Comment.add')) {
            return { failure: 'This app\u2019s DevTools engine does not support UI comments.' };
        }
        try {
            const result = await client.send<{ id?: string } | undefined>('Comment.add', { handle, text });
            return { id: result?.id };
        } catch (err) {
            const message = err instanceof Error ? err.message : String(err);
            // The engine's failure is generic; the store itself says why (read-only, corrupt).
            const problem = await this.host.cli.commentStoreProblem(this.host.sourceRoot()).catch(() => undefined);
            return { failure: problem ? `${problem} The comment was not saved.` : message };
        }
    }

    /** The protocol cannot replace a comment, so Edit uses the CLI writer, as the window does. */
    private async edit(handle: string, id: string, text: string): Promise<string | undefined> {
        if (this.host.processId() === undefined) { return 'Not connected to the app, so the comment cannot be anchored.'; }
        try {
            // With --app the CLI writes to the app's own store, where Comment.add put it.
            await this.host.cli.run(['devtools', 'comments', 'add', '--from-element', handle, '--app',
                String(this.host.processId()), '-t', text, '--id', id], this.host.sourceRoot());
            return undefined;
        } catch (err) {
            return err instanceof Error ? err.message : String(err);
        }
    }
}

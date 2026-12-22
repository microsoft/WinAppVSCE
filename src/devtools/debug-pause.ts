/**
 * Tells a DevTools panel the moment a debugger attached to its app stops or resumes it. VS Code hears this from
 * the debug adapter at once; without it the panel only learns from an engine request that times out.
 */

import * as vscode from 'vscode';
import { DevToolsPanel } from './devtools-panel';

/** Requests that let a stopped app run again; an adapter need not send `continued` for them. */
const RESUMING_REQUESTS = new Set(['continue', 'next', 'stepIn', 'stepOut', 'stepBack', 'reverseContinue', 'goto']);

interface DapMessage { type?: string; event?: string; command?: string }

/** Watches every debug session attached to a process (`processId` in its configuration), whatever the debugger. */
export function trackDebuggerPauses(): vscode.Disposable {
    return vscode.debug.registerDebugAdapterTrackerFactory('*', {
        createDebugAdapterTracker(session: vscode.DebugSession): vscode.DebugAdapterTracker | undefined {
            const processId = Number(session.configuration.processId);
            if (!Number.isInteger(processId) || processId <= 0) { return undefined; }
            const paused = (on: boolean) => DevToolsPanel.debuggerPaused(processId, session.id, on);
            return {
                onDidSendMessage(message: DapMessage) {
                    if (message.type !== 'event') { return; }
                    if (message.event === 'stopped') { paused(true); }
                    else if (message.event === 'continued' || message.event === 'terminated' || message.event === 'exited') { paused(false); }
                },
                onWillReceiveMessage(message: DapMessage) {
                    if (message.type === 'request' && RESUMING_REQUESTS.has(message.command ?? '')) { paused(false); }
                },
                onWillStopSession: () => paused(false),
                onExit: () => paused(false),
            };
        },
    });
}

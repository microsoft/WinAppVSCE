/**
 * Lifecycle tests for ManifestDiagnosticsProvider (#131): open, debounced change, settings
 * refresh, and close, driven through a minimal mocked `vscode` module.
 *
 * Run: npx tsx --test src/test/manifest-diagnostics-lifecycle.test.ts
 */

import { describe, it, before, beforeEach, afterEach, mock } from 'node:test';
import assert from 'node:assert/strict';
import * as fs from 'node:fs';
import Module from 'node:module';
import * as path from 'node:path';
import { loadSchemaModel } from '../manifest-schema/xsd-parser';
import { MANIFEST_NAMESPACES } from '../manifest-schema/schema-model';

const SCHEMAS_DIR = path.join(__dirname, '..', '..', 'schemas');
const hasSchemas = fs.existsSync(SCHEMAS_DIR) && fs.readdirSync(SCHEMAS_DIR).some(f => f.endsWith('.xsd'));

type Listener<T> = (event: T) => void;
function createEmitter<T>() {
    let listeners: Listener<T>[] = [];
    return {
        event: (listener: Listener<T>) => {
            listeners.push(listener);
            return { dispose: () => { listeners = listeners.filter(l => l !== listener); } };
        },
        fire: (event: T) => listeners.forEach(listener => listener(event)),
        clear: () => { listeners = []; },
    };
}

interface MockDocument {
    uri: { scheme: string; fsPath: string; toString(): string };
    text: string;
    getText(): string;
}

function createDocument(fsPath: string, text: string, scheme = 'file'): MockDocument {
    const doc: MockDocument = {
        uri: { scheme, fsPath, toString: () => `${scheme}:${fsPath}` },
        text,
        getText: () => doc.text,
    };
    return doc;
}

const settings = new Map<string, unknown>();
const published = new Map<string, Array<{ message: string; severity: number }>>();
const events = {
    open: createEmitter<MockDocument>(),
    change: createEmitter<{ document: MockDocument }>(),
    save: createEmitter<MockDocument>(),
    config: createEmitter<{ affectsConfiguration(section: string): boolean }>(),
    close: createEmitter<MockDocument>(),
};
const openDocuments: MockDocument[] = [];

const DiagnosticSeverity = { Error: 0, Warning: 1, Information: 2, Hint: 3 };
const mockVscode = {
    languages: {
        createDiagnosticCollection: () => ({
            set: (uri: MockDocument['uri'], diagnostics: Array<{ message: string; severity: number }>) => published.set(uri.toString(), diagnostics),
            delete: (uri: MockDocument['uri']) => published.delete(uri.toString()),
            clear: () => published.clear(),
            dispose: () => published.clear(),
        }),
    },
    workspace: {
        onDidOpenTextDocument: events.open.event,
        onDidChangeTextDocument: events.change.event,
        onDidSaveTextDocument: events.save.event,
        onDidChangeConfiguration: events.config.event,
        onDidCloseTextDocument: events.close.event,
        get textDocuments() { return openDocuments; },
        getConfiguration: (section: string) => ({
            get: <T>(key: string, fallback: T): T =>
                settings.has(`${section}.${key}`) ? settings.get(`${section}.${key}`) as T : fallback,
        }),
    },
    Range: class { constructor(public startLine: number, public startCol: number, public endLine: number, public endCol: number) {} },
    Location: class { constructor(public uri: unknown, public range: unknown) {} },
    Diagnostic: class {
        source?: string;
        relatedInformation?: unknown[];
        constructor(public range: unknown, public message: string, public severity: number) {}
    },
    DiagnosticRelatedInformation: class { constructor(public location: unknown, public message: string) {} },
    DiagnosticSeverity,
};

const FOUNDATION_NS = MANIFEST_NAMESPACES[''];
/** Valid apart from one error (missing Version) and one warning (undeclared attribute). */
const MANIFEST_WITH_ISSUES = `<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="${FOUNDATION_NS}">
  <Identity Name="Test" Publisher="CN=Test" Bogus="1" />
  <Properties>
    <DisplayName>Test</DisplayName>
    <PublisherDisplayName>Test</PublisherDisplayName>
    <Logo>logo.png</Logo>
  </Properties>
  <Resources><Resource Language="en-us" /></Resources>
  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.17763.0" MaxVersionTested="10.0.22621.0" />
  </Dependencies>
</Package>`;
const VALID_MANIFEST = MANIFEST_WITH_ISSUES.replace(' Bogus="1"', ' Version="1.0.0.0"');

describe('manifest diagnostics lifecycle (#131)', { skip: hasSchemas ? false : 'schemas/ directory is empty' }, () => {
    let ProviderClass: typeof import('../manifest-intellisense/diagnostics-provider').ManifestDiagnosticsProvider;
    const schema = hasSchemas ? loadSchemaModel(SCHEMAS_DIR) : undefined;
    const manifest = () => createDocument(path.join('C:', 'app', 'Package.appxmanifest'), MANIFEST_WITH_ISSUES);
    const messagesFor = (doc: MockDocument) => published.get(doc.uri.toString())?.map(d => d.message);
    const severitiesFor = (doc: MockDocument) => published.get(doc.uri.toString())?.map(d => d.severity);

    before(async () => {
        const moduleWithLoad = Module as unknown as { _load: (...args: unknown[]) => unknown };
        const originalLoad = moduleWithLoad._load;
        moduleWithLoad._load = function (request: unknown, ...rest: unknown[]) {
            return request === 'vscode' ? mockVscode : originalLoad.call(this, request, ...rest);
        };
        try {
            ({ ManifestDiagnosticsProvider: ProviderClass } = await import('../manifest-intellisense/diagnostics-provider.js'));
        } finally {
            moduleWithLoad._load = originalLoad;
        }
    });

    beforeEach(() => {
        mock.timers.enable({ apis: ['setTimeout'] });
        settings.clear();
        published.clear();
        openDocuments.length = 0;
        Object.values(events).forEach(emitter => emitter.clear());
    });

    afterEach(() => mock.timers.reset());

    function activate(): void {
        const provider = new ProviderClass(() => schema!);
        provider.activate({ subscriptions: [] } as unknown as import('vscode').ExtensionContext);
    }

    it('validates manifests that are already open and ignores other documents', () => {
        const doc = manifest();
        const other = createDocument(path.join('C:', 'app', 'App.xaml'), '<Page />');
        const untitled = createDocument('Package.appxmanifest', MANIFEST_WITH_ISSUES, 'untitled');
        openDocuments.push(doc, other, untitled);
        activate();

        assert.equal(published.size, 1);
        assert.ok(messagesFor(doc)?.some(m => m.includes("Missing required attribute 'Version'")));
        assert.ok(messagesFor(doc)?.some(m => m.includes("Attribute 'Bogus' is not declared")));
    });

    it('debounces edits so rapid changes validate once after 500 ms', () => {
        activate();
        const doc = manifest();
        events.open.fire(doc);
        assert.equal(messagesFor(doc)?.length, 2);

        doc.text = VALID_MANIFEST;
        events.change.fire({ document: doc });
        mock.timers.tick(300);
        events.change.fire({ document: doc });
        mock.timers.tick(499);
        assert.equal(messagesFor(doc)?.length, 2, 'still showing the pre-edit diagnostics');

        mock.timers.tick(1);
        assert.deepEqual(messagesFor(doc), []);
    });

    it('applies diagnostics.level and intelliSense.enable when settings change', () => {
        const doc = manifest();
        openDocuments.push(doc);
        activate();
        const refresh = (section = 'winapp.manifest') =>
            events.config.fire({ affectsConfiguration: (s: string) => s === section });

        settings.set('winapp.manifest.diagnostics.level', 'error');
        refresh();
        assert.deepEqual(severitiesFor(doc), [DiagnosticSeverity.Error]);

        settings.set('winapp.manifest.diagnostics.level', 'off');
        refresh();
        assert.equal(published.size, 0);

        settings.set('winapp.manifest.diagnostics.level', 'warning');
        refresh('winapp.xaml');
        assert.equal(published.size, 0, 'unrelated settings do not trigger a refresh');
        refresh();
        assert.equal(messagesFor(doc)?.length, 2);

        settings.set('winapp.manifest.intelliSense.enable', false);
        refresh();
        assert.equal(published.size, 0);
    });

    it('clears diagnostics and cancels a pending validation when the document closes', () => {
        activate();
        const doc = manifest();
        events.open.fire(doc);
        events.change.fire({ document: doc });
        events.close.fire(doc);
        assert.equal(published.has(doc.uri.toString()), false);

        mock.timers.tick(1000);
        assert.equal(published.has(doc.uri.toString()), false, 'pending validation must not republish');
    });
});

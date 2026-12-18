import { test } from 'node:test';
import * as assert from 'node:assert';
import * as fs from 'fs';
import * as path from 'path';
import { applyFlushedChanges, documentParses } from '../manifest-editor/flush-changes';
import { parseManifest } from '../manifest-editor/manifest-parser';
import { FlushedChange } from '../manifest-editor/manifest-types';

const FIXTURE = path.resolve(__dirname, 'fixtures', 'winui-gallery.appxmanifest');
const manifestXml = fs.readFileSync(FIXTURE, 'utf-8');

test('documentParses accepts valid XML and rejects broken XML', () => {
    assert.strictEqual(documentParses(manifestXml), true);
    assert.strictEqual(documentParses(manifestXml.replace('</Package>', '<Unclosed>')), false);
});

test('a flushed field change is applied to the manifest', () => {
    const changes: FlushedChange[] = [
        { kind: 'field', section: 'identity', field: 'name', value: 'Flushed.Name', index: 0 },
    ];
    const { text, failed } = applyFlushedChanges(manifestXml, changes);
    assert.deepStrictEqual(failed, []);
    assert.ok(text.includes('Flushed.Name'), 'the flushed value should reach the document');
});

test('unparseable text is returned untouched instead of being rewritten', () => {
    // A save made while the XML is broken must persist what the user typed. Rewriting from a
    // document we could not parse would serialise valid XML over their in-progress edit.
    const broken = manifestXml.replace('</Package>', '<Unclosed>');
    const changes: FlushedChange[] = [
        { kind: 'field', section: 'identity', field: 'name', value: 'Should.Not.Apply', index: 0 },
    ];
    const { text, failed } = applyFlushedChanges(broken, changes);
    assert.strictEqual(text, broken, 'broken XML must come back byte-identical');
    assert.ok(!text.includes('Should.Not.Apply'));
    assert.deepStrictEqual(failed, []);
});

test('one failing change does not discard the rest of the queue', () => {
    // A malformed change (no fieldPath) makes updateExtensionField throw. The healthy change
    // queued behind it must still reach the document.
    const changes: FlushedChange[] = [
        { kind: 'extField', appIndex: 0, extIndex: 0, fieldPath: undefined as never, value: 'nope' },
        { kind: 'field', section: 'identity', field: 'name', value: 'Survives.Failure', index: 0 },
    ];
    const { text, failed } = applyFlushedChanges(manifestXml, changes);
    assert.ok(text.includes('Survives.Failure'), 'the healthy change must still be applied');
    assert.strictEqual(failed.length, 1, 'only the malformed change should be reported');
    assert.ok(failed[0].startsWith('extension field'), 'the failure should name the change that threw');
});

test('an empty queue leaves the document unchanged', () => {
    const { text, failed } = applyFlushedChanges(manifestXml, []);
    assert.strictEqual(text, manifestXml);
    assert.deepStrictEqual(failed, []);
});

test('mixed field and extension-field changes are all applied', () => {
    const changes: FlushedChange[] = [
        { kind: 'field', section: 'identity', field: 'name', value: 'Mixed.Name', index: 0 },
        { kind: 'field', section: 'properties', field: 'displayName', value: 'Mixed Display', index: 0 },
    ];
    const { text, failed } = applyFlushedChanges(manifestXml, changes);
    assert.deepStrictEqual(failed, []);
    assert.ok(text.includes('Mixed.Name'));
    assert.ok(text.includes('Mixed Display'));
});

test('sibling elements sharing a field path are each written to their own element', () => {
    // The fixture's AppUriHandler has two <uap3:Host> children that both render as Host.Name.
    // The element path from the parser picks the right one (#128, #151, #289).
    const hostFields = parseManifest(manifestXml).applications[0].extensions[0].fields
        .filter(f => f.label === 'Host.Name');
    assert.strictEqual(hostFields.length, 2);
    assert.deepStrictEqual(hostFields.map(f => f.displayLabel), ['Host[1].Name', 'Host[2].Name']);

    const changes: FlushedChange[] = hostFields.map((f, i) => ({
        kind: 'extField', appIndex: 0, extIndex: 0, fieldPath: 'Host.Name',
        value: i === 0 ? 'first.example.com' : 'second.example.com', elementPath: f.elementPath,
    }));
    const { text, failed } = applyFlushedChanges(manifestXml, changes);
    assert.deepStrictEqual(failed, []);

    const hosts = [...text.matchAll(/<uap3:Host Name="([^"]*)"/g)].map(m => m[1]);
    assert.deepStrictEqual(hosts, ['first.example.com', 'second.example.com']);
});

test('editor-written CDATA text and comments cannot capture a later field change', () => {
    // Save path reproduction: a CDATA Description that mentions <Logo>, then a Logo change.
    const xml = `<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
  <Properties>
    <DisplayName>App</DisplayName>
    <Description><![CDATA[Old]]></Description>
    <!-- <Logo>Assets\\Commented.png</Logo> -->
    <Logo>Assets\\Old.png</Logo>
  </Properties>
</Package>`;
    const first = applyFlushedChanges(xml, [
        { kind: 'field', section: 'properties', field: 'description', value: 'Use <Logo> to set the icon.', index: 0 },
    ]);
    const second = applyFlushedChanges(first.text, [
        { kind: 'field', section: 'properties', field: 'logo', value: 'Assets\\New.png', index: 0 },
    ]);
    assert.deepStrictEqual([...first.failed, ...second.failed], []);
    const parsed = parseManifest(second.text);
    assert.strictEqual(parsed.properties.description, 'Use <Logo> to set the icon.');
    assert.strictEqual(parsed.properties.logo, 'Assets\\New.png');
    assert.ok(second.text.includes('<!-- <Logo>Assets\\Commented.png</Logo> -->'));
});

test('one save that writes CDATA and then edits another field keeps the manifest valid', () => {
    const xml = `<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10">
  <Properties>
    <DisplayName>App</DisplayName>
    <Description><![CDATA[Old]]></Description>
    <Logo>Assets\\Old.png</Logo>
  </Properties>
</Package>`;
    const { text, failed } = applyFlushedChanges(xml, [
        { kind: 'field', section: 'properties', field: 'description', value: 'Use <Logo> or <1:Logo> to set the icon.', index: 0 },
        { kind: 'field', section: 'properties', field: 'logo', value: 'Assets\\New.png', index: 0 },
    ]);
    assert.deepStrictEqual(failed, []);
    const parsed = parseManifest(text);
    assert.strictEqual(parsed.properties.description, 'Use <Logo> or <1:Logo> to set the icon.');
    assert.strictEqual(parsed.properties.logo, 'Assets\\New.png');
});

import { describe, it, before } from 'node:test';
import assert from 'node:assert';
import { validateManifest } from '../manifest-editor/manifest-validator';
import { loadSchemaModel } from '../manifest-schema/xsd-parser';
import { SchemaModel } from '../manifest-schema/schema-model';
import * as path from 'path';
import { hideXmlNoise } from '../manifest-editor/xml-utils';
import { documentParses } from '../manifest-editor/flush-changes';

let schema: SchemaModel;
before(() => {
    schema = loadSchemaModel(path.join(__dirname, '..', '..', 'schemas'));
});

describe('ReDoS prevention', () => {
    it('pathological publisher DN completes in under 1 second', () => {
        // CodeQL flagged: strings starting with 'L=!,L="' and containing many repetitions of '",C="'
        const malicious = 'L=!,L="' + '",C="'.repeat(25);
        const data = {
            identity: { name: 'Test', publisher: malicious, version: '1.0.0.0', processorArchitecture: 'x64' },
            phoneIdentity: null,
            properties: { displayName: 'T', publisherDisplayName: 'T', logo: 'a.png' },
            dependencies: { targetDeviceFamilies: [], packageDependencies: [], mainPackageDependencies: [], driverConstraints: [], osPackageDependencies: [], hostRuntimeDependencies: [], externalDependencies: [] },
            applications: [],
            resources: [],
            capabilities: { list: [] },
        };
        const start = Date.now();
        const errors = validateManifest(data as any, schema);
        const elapsed = Date.now() - start;
        assert.ok(elapsed < 1000, `Took ${elapsed}ms — possible ReDoS`);
        // Should produce a validation error (invalid DN)
        assert.ok(errors.some(e => e.field === 'identity.publisher'), 'Should flag invalid publisher');
    });
});

describe('hideXmlNoise stays linear', () => {
    // A DOCTYPE entity value can hold unclosed openers and still parse, so the scan itself must be linear.
    it('handles many unclosed openers in a parseable manifest quickly', () => {
        for (const opener of ['<!--', '<?', '<![CDATA[']) {
            const xml = '<!DOCTYPE Package [<!ENTITY a "' + opener.repeat(64000) + '">]>'
                + '<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"><Properties><DisplayName>A</DisplayName></Properties></Package>';
            if (opener === '<!--') { assert.ok(documentParses(xml), 'fixture must parse to reach the scan'); }
            const start = Date.now();
            const noise = hideXmlNoise(xml);
            const elapsed = Date.now() - start;
            assert.ok(elapsed < 1000, `${opener}: took ${elapsed}ms, possible ReDoS`);
            assert.strictEqual(noise.restore(noise.xml), xml);
        }
    });
});

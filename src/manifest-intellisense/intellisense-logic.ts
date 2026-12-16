import { MANIFEST_NAMESPACES, SchemaAttribute, SchemaElement, SchemaModel, URI_TO_PREFIX } from '../manifest-schema/schema-model';
import { getXmlContext, splitPrefixedName } from '../manifest-schema/xml-context';
import { ensureIgnorableNamespace, ensureNamespace, findPackageStartTag } from '../manifest-editor/xml-utils';

export type ManifestCompletionKind = 'element' | 'attribute' | 'enumValue' | 'closingTag';

/** Text to insert at a document offset alongside the completion. */
export interface ManifestTextInsertion {
    offset: number;
    text: string;
}

export interface ManifestCompletionSuggestion {
    kind: ManifestCompletionKind;
    label: string;
    insertText: string;
    detail?: string;
    documentation?: string;
    sortText?: string;
    filterText?: string;
    /** Edits applied with the completion, such as declaring a missing xmlns prefix. */
    additionalEdits?: ManifestTextInsertion[];
    /** Start of the typed name this item replaces, including any "prefix:" (VS Code splits words at ":"). */
    replaceOffset?: number;
}

interface InsertablePrefix {
    /** Prefix to use, or '' for the document's default namespace. */
    prefix: string;
    /** Edits that declare the prefix (and mark it ignorable) when it is not yet declared. */
    declarations?: ManifestTextInsertion[];
}

/** Caches namespace resolution for a single completion request. */
type PrefixResolver = (namespace: string) => InsertablePrefix | undefined;

function createPrefixResolver(docText: string, docPrefixes: Map<string, string>): PrefixResolver {
    const cache = new Map<string, InsertablePrefix | undefined>();
    return (namespace: string) => {
        if (!cache.has(namespace)) {
            cache.set(namespace, resolveInsertablePrefix(namespace, docText, docPrefixes));
        }
        return cache.get(namespace);
    };
}

function resolveInsertablePrefix(
    namespace: string,
    docText: string,
    docPrefixes: Map<string, string>
): InsertablePrefix | undefined {
    if (namespace === (docPrefixes.get('') || '')) {
        return { prefix: '' };
    }

    const declaredPrefix = getDeclaredPrefixForNamespace(namespace, docPrefixes);
    if (declaredPrefix) {
        return { prefix: declaredPrefix };
    }

    // Only declare the canonical prefix when it is free, so we never rebind an existing one.
    const canonicalPrefix = URI_TO_PREFIX.get(namespace);
    if (!canonicalPrefix || docPrefixes.has(canonicalPrefix)) {
        return undefined;
    }

    const declaration = getNamespaceDeclarationInsertion(docText, canonicalPrefix, namespace);
    if (!declaration) { return undefined; }
    // Mark the namespace ignorable too, so older Windows versions skip markup they don't know.
    const ignorable = diffInsertion(docText, ensureIgnorableNamespace(docText, canonicalPrefix));
    return { prefix: canonicalPrefix, declarations: mergeInsertions(ignorable ? [declaration, ignorable] : [declaration]) };
}

/** The single contiguous insertion that turns `before` into `after`, if any. */
function diffInsertion(before: string, after: string): ManifestTextInsertion | undefined {
    const length = after.length - before.length;
    if (length <= 0) { return undefined; }
    let offset = 0;
    while (offset < before.length && before[offset] === after[offset]) { offset++; }
    return { offset, text: after.slice(offset, offset + length) };
}

/** Sort insertions and combine any at the same offset, so the edits never overlap. */
function mergeInsertions(edits: ManifestTextInsertion[]): ManifestTextInsertion[] {
    const merged: ManifestTextInsertion[] = [];
    for (const edit of [...edits].sort((a, b) => a.offset - b.offset)) {
        const last = merged[merged.length - 1];
        if (last && last.offset === edit.offset) {
            last.text += edit.text;
        } else {
            merged.push({ ...edit });
        }
    }
    return merged;
}

function getNamespaceDeclarationInsertion(
    docText: string,
    prefix: string,
    namespace: string
): ManifestTextInsertion | undefined {
    const root = findPackageStartTag(docText);
    if (!root) {
        return undefined;
    }

    // Prefer ensureNamespace's formatting, but only if its edit lands inside the real root tag.
    const updated = ensureNamespace(docText, prefix, namespace);
    const insertedLength = updated.length - docText.length;
    let offset = 0;
    while (offset < docText.length && docText[offset] === updated[offset]) {
        offset++;
    }
    if (insertedLength > 0 && offset > root.nameEnd && offset <= root.end) {
        return { offset, text: updated.slice(offset, offset + insertedLength) };
    }
    return { offset: root.nameEnd, text: ` xmlns:${prefix}="${namespace}"` };
}

function withDeclaration(
    item: ManifestCompletionSuggestion,
    namespace: string,
    insertable: InsertablePrefix
): ManifestCompletionSuggestion {
    if (!insertable.declarations) {
        return item;
    }

    return {
        ...item,
        detail: `${item.detail ? `${item.detail} ` : ''}adds xmlns:${insertable.prefix}`,
        documentation: `${item.documentation ? `${item.documentation}\n\n` : ''}Adds \`xmlns:${insertable.prefix}="${namespace}"\` to \`<Package>\` and lists \`${insertable.prefix}\` in \`IgnorableNamespaces\`.`,
        sortText: `3_${item.label}`,
        additionalEdits: insertable.declarations,
    };
}

export interface ManifestHoverInfo {
    kind: 'element' | 'attribute';
    name: string;
    namespace?: string;
    elementName?: string;
    documentation?: string;
    required?: boolean;
    typeName?: string;
    enumerations?: string[];
    requiredAttributes?: string[];
    optionalAttributes?: string[];
    childElements?: Array<{ displayName: string; required: boolean }>;
}

export function getManifestCompletions(
    schema: SchemaModel,
    text: string,
    offset: number
): ManifestCompletionSuggestion[] {
    const items = getManifestCompletionItems(schema, text, offset);
    // Replace the whole typed qualified name, so "<uap:Vis" + "uap:VisualElements" isn't doubled.
    const typedName = /[^\s<>"'=/]*$/.exec(text.substring(0, offset))![0];
    if (!typedName.includes(':')) { return items; }
    const start = offset - typedName.length;
    // "<prefix:" alone parses as text, whose items carry their own "<": replace from the "<".
    const afterBracket = text[start - 1] === '<';
    return items.map(item => {
        if (item.kind === 'enumValue') { return item; }
        if (item.insertText.startsWith(item.label)) { return { ...item, replaceOffset: start }; }
        if (afterBracket && item.insertText.startsWith(`<${item.label}`)) { return { ...item, replaceOffset: start - 1 }; }
        return item;
    });
}

function getManifestCompletionItems(
    schema: SchemaModel,
    text: string,
    offset: number
): ManifestCompletionSuggestion[] {
    const ctx = getXmlContext(text, offset);
    const docPrefixes = extractDocumentPrefixes(text);

    switch (ctx.type) {
        case 'elementOpen':
            return completeElementOrAttributes(schema, ctx.parentElement, ctx.parentPrefix, ctx.partialText || '', text, docPrefixes);
        case 'attributeName':
            return getAttributeCompletions(schema, ctx.currentElement, ctx.currentPrefix, ctx.existingAttributes, text, docPrefixes);
        case 'attributeValue':
            return getAttributeValueCompletions(schema, ctx.currentElement, ctx.currentPrefix, ctx.currentAttribute, text, docPrefixes);
        case 'text':
            return getChildCompletions(schema, ctx.parentElement, ctx.parentPrefix, text, docPrefixes).map(item => ({
                ...item,
                insertText: `<${item.insertText}`,
                filterText: `<${item.filterText || item.label}`,
            }));
        case 'closingTag':
            return getClosingTagCompletions(ctx.parentElement, ctx.parentPrefix);
        default:
            return [];
    }
}

function completeElementOrAttributes(
    schema: SchemaModel,
    parentName: string | undefined,
    parentPrefix: string | undefined,
    partial: string,
    docText: string,
    docPrefixes: Map<string, string>
): ManifestCompletionSuggestion[] {
    const items: ManifestCompletionSuggestion[] = [];

    if (partial) {
        const { prefix, localName } = splitPrefixedName(partial);
        const elem = findManifestElement(schema, localName, prefix || undefined, docText, docPrefixes);
        if (elem) {
            // User typed a known element name — show only attribute completions
            const attrItems = getAttributeCompletions(schema, localName, prefix || undefined, [], docText, docPrefixes);
            items.push(...attrItems.map(attr => ({
                ...attr,
                insertText: ` ${attr.insertText}`,
                sortText: `2_${attr.label}`,
            })));
            return items;
        }
    }

    // No partial or partial doesn't match an element — show child elements
    if (parentName) {
        items.push(...getChildCompletions(schema, parentName, parentPrefix, docText, docPrefixes));
    } else {
        items.push(...getRootElementCompletions(schema, partial, docPrefixes));
    }

    return items;
}

function getRootElementCompletions(
    schema: SchemaModel,
    partial: string,
    docPrefixes: Map<string, string>
): ManifestCompletionSuggestion[] {
    const normalizedPartial = partial.trim().toLowerCase();
    const items: ManifestCompletionSuggestion[] = [];
    const seen = new Set<string>();

    for (const [, element] of schema.elements) {
        if (element.abstract || element.name !== 'Package') {
            continue;
        }

        const displayName = getInsertableElementName(element.name, element.namespace, docPrefixes)
            || (element.namespace === MANIFEST_NAMESPACES[''] ? element.name : undefined);
        if (!displayName || seen.has(displayName)) {
            continue;
        }
        if (normalizedPartial && !displayName.toLowerCase().startsWith(normalizedPartial)) {
            continue;
        }

        seen.add(displayName);
        items.push({
            kind: 'element',
            label: displayName,
            insertText: buildElementSnippet(displayName, element),
            detail: element.namespace ? `(${URI_TO_PREFIX.get(element.namespace) || element.namespace})` : undefined,
            documentation: element.documentation,
            sortText: `0_${element.name}`,
        });
    }

    return items;
}

export function getChildCompletions(
    schema: SchemaModel,
    parentName: string | undefined,
    parentPrefix: string | undefined,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): ManifestCompletionSuggestion[] {
    if (!parentName) { return []; }

    const items: ManifestCompletionSuggestion[] = [];
    const parentElem = findManifestElement(schema, parentName, parentPrefix, docText, docPrefixes);
    if (!parentElem) { return items; }

    const seen = new Set<string>();
    const resolvePrefix = createPrefixResolver(docText, docPrefixes);
    const addElement = (
        name: string,
        namespace: string,
        elementDef: SchemaElement | undefined,
        sortText: string
    ): void => {
        const insertable = resolvePrefix(namespace);
        if (!insertable) { return; }
        const displayName = insertable.prefix ? `${insertable.prefix}:${name}` : name;
        if (seen.has(displayName)) { return; }
        seen.add(displayName);

        items.push(withDeclaration({
            kind: 'element',
            label: displayName,
            insertText: buildElementSnippet(displayName, elementDef),
            detail: namespace ? `(${URI_TO_PREFIX.get(namespace) || namespace})` : undefined,
            documentation: elementDef?.documentation,
            sortText,
        }, namespace, insertable));
    };

    for (const child of parentElem.children) {
        const substitutions = schema.substitutionGroups.get(child.name);
        if (substitutions) {
            for (const sub of substitutions) {
                addElement(sub.name, sub.namespace, schema.elements.get(`${sub.namespace}|${sub.name}`), `0_${sub.name}`);
            }
            continue;
        }

        const childElem = schema.elements.get(`${child.namespace}|${child.name}`);
        if (childElem?.abstract) { continue; }
        addElement(child.name, child.namespace, childElem, child.minOccurs > 0 ? `0_${child.name}` : `1_${child.name}`);
    }

    return items;
}

export function getAttributeCompletions(
    schema: SchemaModel,
    elementName: string | undefined,
    prefix: string | undefined,
    existingAttrs: string[] | undefined,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): ManifestCompletionSuggestion[] {
    if (!elementName) { return []; }

    const elem = findManifestElement(schema, elementName, prefix, docText, docPrefixes);
    if (!elem) { return []; }

    const existing = new Set(existingAttrs || []);
    // Compare qualified attributes by namespace, so any alias for the same namespace counts as set.
    const existingQualified = new Set((existingAttrs || []).flatMap(name => {
        const { prefix: attrPrefix, localName } = splitPrefixedName(name);
        const namespace = attrPrefix ? docPrefixes.get(attrPrefix) : undefined;
        return namespace ? [`${namespace}|${localName}`] : [];
    }));
    const items: ManifestCompletionSuggestion[] = [];
    const resolvePrefix = createPrefixResolver(docText, docPrefixes);

    for (const attr of elem.attributes) {
        if (attr.qualified && existingQualified.has(`${attr.namespace}|${attr.name}`)) { continue; }
        let displayName = formatAttributeName(attr, docPrefixes, schema, true);
        let insertable: InsertablePrefix | undefined;
        if (!displayName && attr.qualified && attr.namespace) {
            insertable = resolvePrefix(attr.namespace);
            // Qualified attributes always need a prefix, so the default namespace cannot be used.
            if (insertable?.prefix) {
                displayName = `${insertable.prefix}:${attr.name}`;
            }
        }
        if (!displayName) { continue; }
        if (existing.has(displayName)) { continue; }

        let detail = attr.required ? '(required)' : '(optional)';
        let insertText = `${displayName}="\${1:}"`;

        if (attr.enumerations && attr.enumerations.length > 0) {
            detail += ` [${attr.enumerations.slice(0, 5).join(', ')}${attr.enumerations.length > 5 ? '...' : ''}]`;
            if (attr.enumerations.length <= 20) {
                insertText = `${displayName}="\${1|${attr.enumerations.join(',')}|}"`;
            }
        }

        const item: ManifestCompletionSuggestion = {
            kind: 'attribute',
            label: displayName,
            insertText,
            detail,
            documentation: attr.documentation,
            sortText: attr.required ? `0_${displayName}` : `1_${displayName}`,
        };
        items.push(insertable && attr.namespace ? withDeclaration(item, attr.namespace, insertable) : item);
    }

    return items;
}

export function getAttributeValueCompletions(
    schema: SchemaModel,
    elementName: string | undefined,
    prefix: string | undefined,
    attrName: string | undefined,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): ManifestCompletionSuggestion[] {
    if (!elementName || !attrName) { return []; }

    const elem = findManifestElement(schema, elementName, prefix, docText, docPrefixes);
    if (!elem) { return []; }

    const attr = findAttribute(elem.attributes, attrName, docText, docPrefixes);
    if (!attr?.enumerations) { return []; }

    return attr.enumerations.map((value, idx) => ({
        kind: 'enumValue',
        label: value,
        insertText: value,
        sortText: String(idx).padStart(4, '0'),
    }));
}

export function getClosingTagCompletions(
    parentName: string | undefined,
    parentPrefix: string | undefined
): ManifestCompletionSuggestion[] {
    if (!parentName) { return []; }
    const displayName = parentPrefix ? `${parentPrefix}:${parentName}` : parentName;
    return [{
        kind: 'closingTag',
        label: displayName,
        insertText: `${displayName}>`,
    }];
}

export function getManifestHover(schema: SchemaModel, text: string, offset: number): ManifestHoverInfo | undefined {
    const word = getWordAtOffset(text, offset);
    if (!word) { return undefined; }
    const docPrefixes = extractDocumentPrefixes(text);

    const lineInfo = getLineInfo(text, offset);
    const lineBeforeWord = lineInfo.text.substring(0, word.start - lineInfo.start);

    if (lineBeforeWord.match(/<\/?$/)) {
        return getElementHover(schema, word.value, text, docPrefixes);
    }

    const beforeOffset = text.substring(0, offset);
    const tagStart = beforeOffset.lastIndexOf('<');
    if (tagStart >= 0) {
        const tagContent = beforeOffset.substring(tagStart);
        if (!tagContent.includes('>')) {
            const elemMatch = /^<([a-zA-Z_][\w.-]*(?::[a-zA-Z_][\w.-]*)?)/.exec(tagContent);
            if (elemMatch) {
                const elemName = elemMatch[1];
                const { localName } = splitPrefixedName(elemName);
                if (word.value !== elemName && word.value !== localName) {
                    return getAttributeHover(schema, word.value, elemName, text, docPrefixes)
                        || getElementHover(schema, word.value, text, docPrefixes);
                }
                return getElementHover(schema, elemName, text, docPrefixes);
            }
        }
    }

    return getElementHover(schema, word.value, text, docPrefixes);
}

export function getElementHover(
    schema: SchemaModel,
    name: string,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): ManifestHoverInfo | undefined {
    const { prefix, localName } = splitPrefixedName(name);
    const elem = findManifestElement(schema, localName, prefix || undefined, docText, docPrefixes);
    if (!elem) { return undefined; }

    const requiredAttributes = elem.attributes
        .filter(a => a.required)
        .map(a => formatAttributeName(a, docPrefixes, schema))
        .filter((name): name is string => Boolean(name));
    const optionalAttributes = elem.attributes
        .filter(a => !a.required)
        .map(a => formatAttributeName(a, docPrefixes, schema))
        .filter((name): name is string => Boolean(name));
    const seenDisplayNames = new Set<string>();
    const childElements: Array<{ displayName: string; required: boolean }> = [];
    for (const child of elem.children.slice(0, 15)) {
        const childPrefix = URI_TO_PREFIX.get(child.namespace) || '';
        const displayName = childPrefix ? `${childPrefix}:${child.name}` : child.name;
        if (seenDisplayNames.has(displayName)) { continue; }
        seenDisplayNames.add(displayName);
        childElements.push({ displayName, required: child.minOccurs > 0 });
        if (childElements.length >= 10) { break; }
    }

    return {
        kind: 'element',
        name,
        namespace: elem.namespace,
        documentation: elem.documentation,
        requiredAttributes,
        optionalAttributes,
        childElements,
    };
}

export function getAttributeHover(
    schema: SchemaModel,
    attrName: string,
    elementName: string,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): ManifestHoverInfo | undefined {
    const { prefix, localName } = splitPrefixedName(elementName);
    const elem = findManifestElement(schema, localName, prefix || undefined, docText, docPrefixes);
    if (!elem) { return undefined; }

    const attr = findAttribute(elem.attributes, attrName, docText, docPrefixes);
    if (!attr) { return undefined; }

    return {
        kind: 'attribute',
        name: formatAttributeName(attr, docPrefixes, schema) || attrName,
        elementName,
        documentation: attr.documentation,
        required: attr.required,
        typeName: attr.typeName,
        enumerations: attr.enumerations,
    };
}

export function formatManifestHoverMarkdown(info: ManifestHoverInfo): string {
    if (info.kind === 'attribute') {
        const parts = [`**\`${info.name}\`** on \`<${info.elementName}>\`\n\n`];
        if (info.documentation) {
            parts.push(`${info.documentation}\n\n`);
        }
        parts.push(`- ${info.required ? '**Required**' : 'Optional'}\n`);
        if (info.typeName) {
            parts.push(`- Type: \`${info.typeName}\`\n`);
        }
        if (info.enumerations && info.enumerations.length > 0) {
            parts.push(`- Allowed values: ${info.enumerations.map(value => `\`${value}\``).join(', ')}\n`);
        }
        return parts.join('');
    }

    const nsLabel = info.namespace ? (URI_TO_PREFIX.get(info.namespace) || info.namespace) : '';
    const parts = [`**\`<${info.name}>\`**`];
    if (nsLabel) {
        parts.push(` _(${nsLabel})_`);
    }
    parts.push('\n\n');

    if (info.documentation) {
        parts.push(`${info.documentation}\n\n`);
    }

    if (info.requiredAttributes && info.requiredAttributes.length > 0 || info.optionalAttributes && info.optionalAttributes.length > 0) {
        parts.push('**Attributes:**\n');
        if (info.requiredAttributes && info.requiredAttributes.length > 0) {
            parts.push(`- Required: ${info.requiredAttributes.map(name => `\`${name}\``).join(', ')}\n`);
        }
        if (info.optionalAttributes && info.optionalAttributes.length > 0) {
            parts.push(`- Optional: ${info.optionalAttributes.map(name => `\`${name}\``).join(', ')}\n`);
        }
    }

    if (info.childElements && info.childElements.length > 0) {
        parts.push('\n**Child elements:**\n');
        for (const child of info.childElements) {
            parts.push(`- \`<${child.displayName}>\`${child.required ? ' (required)' : ''}\n`);
        }
    }

    return parts.join('');
}

export function findManifestElement(
    schema: SchemaModel,
    name: string,
    prefix: string | undefined,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): SchemaElement | undefined {
    const ns = resolveNamespaceFromPrefix(prefix || '', docPrefixes);

    const key = `${ns}|${name}`;
    let elem = schema.elements.get(key);
    if (elem) { return elem; }

    const typeKey = `${ns}|type:CT_${name}`;
    elem = schema.elements.get(typeKey);
    if (elem) { return elem; }

    if (prefix) { return undefined; }

    // AppxManifest documents often omit prefixes for elements that conceptually belong
    // to the default foundation namespace. Prefer that match before falling back across
    // namespaces so unprefixed lookups stay stable instead of picking an arbitrary peer.
    const defaultNamespaceMatch = schema.elements.get(`${MANIFEST_NAMESPACES['']}|${name}`);
    if (defaultNamespaceMatch) {
        return defaultNamespaceMatch;
    }

    for (const [candidateKey, candidate] of schema.elements) {
        if (candidateKey.endsWith(`|${name}`) && !candidateKey.includes('|type:')) {
            return candidate;
        }
    }

    return undefined;
}

export function extractDocumentPrefixes(text: string): Map<string, string> {
    // Strip XML comments (loop handles edge cases where removal reveals new comment patterns)
    let prev: string;
    do { prev = text; text = text.replace(/<!--[\s\S]*?-->/g, ''); } while (text !== prev);
    const prefixes = new Map<string, string>();
    const regex = /xmlns(?::([^\s=:"'<>/]+))?\s*=\s*["']([^"']+)["']/g;
    let match: RegExpExecArray | null;
    while ((match = regex.exec(text)) !== null) {
        const prefix = match[1] || '';
        if (!prefixes.has(prefix)) {
            prefixes.set(prefix, match[2]);
        }
    }
    return prefixes;
}

export function resolveNamespaceFromPrefix(prefix: string, docPrefixes: Map<string, string>): string {
    const docNs = docPrefixes.get(prefix);
    if (docNs) { return docNs; }
    return MANIFEST_NAMESPACES[prefix] || '';
}

export function getPrefixForNamespace(ns: string, docPrefixes: Map<string, string>): string {
    for (const [prefix, uri] of docPrefixes) {
        if (uri === ns) { return prefix; }
    }
    return URI_TO_PREFIX.get(ns) || '';
}

function getInsertableElementName(
    name: string,
    namespace: string,
    docPrefixes: Map<string, string>
): string | undefined {
    const defaultNamespace = docPrefixes.get('') || '';
    if (namespace === defaultNamespace) {
        return name;
    }

    const declaredPrefix = getDeclaredPrefixForNamespace(namespace, docPrefixes);
    if (!declaredPrefix) {
        return undefined;
    }

    return `${declaredPrefix}:${name}`;
}

function buildElementSnippet(displayName: string, element: SchemaElement | undefined): string {
    let snippet = displayName;
    let attrIndex = 1;

    if (element) {
        for (const attr of element.attributes.filter(attribute => attribute.required)) {
            snippet += ` ${attr.name}="\${${attrIndex}:}"`;
            attrIndex++;
        }
    }

    if (element && element.children.length > 0) {
        snippet += `>\n\t\${${attrIndex}}\n</${displayName}>`;
    } else if (element && element.children.length === 0 && element.attributes.length > 0) {
        snippet += ' />$0';
    } else {
        snippet += `>\${${attrIndex}}</${displayName}>`;
    }

    return snippet;
}

export function findAttribute(
    attributes: SchemaAttribute[],
    attrName: string,
    docText: string,
    docPrefixes: Map<string, string> = extractDocumentPrefixes(docText)
): SchemaAttribute | undefined {
    const { prefix, localName } = splitPrefixedName(attrName);
    if (!prefix) {
        return attributes.find(attribute => !attribute.qualified && attribute.name === attrName)
            || attributes.find(attribute => attribute.name === attrName);
    }

    const namespace = resolveNamespaceFromPrefix(prefix, docPrefixes);
    return attributes.find(attribute =>
        attribute.name === localName
        && attribute.qualified
        && attribute.namespace === namespace
    );
}

function formatAttributeName(
    attr: Pick<SchemaAttribute, 'name' | 'qualified' | 'namespace'>,
    docPrefixes: Map<string, string>,
    schema: SchemaModel,
    requireDeclaredPrefix = false
): string | undefined {
    if (!attr.qualified) {
        return attr.name;
    }

    const prefix = getDeclaredPrefixForNamespace(attr.namespace || '', docPrefixes)
        || (!requireDeclaredPrefix ? schema.namespacePrefixes.get(attr.namespace || '') : undefined);
    if (!prefix) {
        return undefined;
    }
    return `${prefix}:${attr.name}`;
}

function getDeclaredPrefixForNamespace(namespace: string, docPrefixes: Map<string, string>): string | undefined {
    for (const [prefix, uri] of docPrefixes) {
        if (uri === namespace && prefix) {
            return prefix;
        }
    }
    return undefined;
}

function getWordAtOffset(text: string, offset: number): { value: string; start: number; end: number } | undefined {
    if (offset < 0 || offset > text.length) { return undefined; }

    const isWordChar = (char: string) => /[A-Za-z0-9_.:-]/.test(char);
    let start = offset;
    let end = offset;

    while (start > 0 && isWordChar(text[start - 1])) {
        start--;
    }
    while (end < text.length && isWordChar(text[end])) {
        end++;
    }

    if (start === end) { return undefined; }
    return { value: text.slice(start, end), start, end };
}

function getLineInfo(text: string, offset: number): { start: number; end: number; text: string } {
    const start = text.lastIndexOf('\n', Math.max(offset - 1, 0)) + 1;
    const endIndex = text.indexOf('\n', offset);
    const end = endIndex === -1 ? text.length : endIndex;
    return {
        start,
        end,
        text: text.slice(start, end),
    };
}

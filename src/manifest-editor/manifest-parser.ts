/**
 * Parse and modify appxmanifest.xml using @xmldom/xmldom.
 * Reads XML into ManifestData for the form, and applies edits back to the XML text.
 */

export * from './xml-utils';
export * from './manifest-xml-ops';

import { XMLSerializer } from '@xmldom/xmldom';
import type { Element } from '@xmldom/xmldom';
import { parseXml } from '../xml-read';
import { isUwpApplication, type AppModelHints, type ProjectAppKind } from '../manifest-schema/semantic-validation';
import {
    ManifestData,
    IdentityData,
    PhoneIdentityData,
    PropertiesData,
    DependenciesData,
    TargetDeviceFamilyData,
    PackageDependencyData,
    MainPackageDependencyData,
    DriverConstraintData,
    OSPackageDependencyData,
    HostRuntimeDependencyData,
    ExternalDependencyData,
    ApplicationData,
    VisualElementsData,
    ResourceData,
    ExtensionField,
    ExtensionData,
} from './manifest-types';

import {
    NS,
    escapeRegex,
    escapeXmlAttr,
    escapeXmlText,
    replaceAttribute,
    removeAttribute,
    addAttributeToElement,
    replaceElementText,
    findParentBounds,
    findDirectChildElementBounds,
    ensureNamespace,
    findNthApplicationRegion,
    detectIndent,
    buildVisualChildElement,
    useDocumentUapPrefix,
    ensureIgnorableNamespace,
} from './xml-utils';

import { insertChildBeforeClose } from './manifest-xml-ops';

/** Descriptions for known extension fields, shown as help text in the editor. */
const EXTENSION_FIELD_DESCRIPTIONS: Record<string, string> = {
    // MCP Server / App Extension (windows.appExtension)
    'AppExtension.Name': 'Extension contract name, use "com.microsoft.windows.ai.mcpServer" to register as an MCP server',
    'AppExtension.Id': 'Unique identifier for this app extension instance',
    'AppExtension.DisplayName': 'Display name shown when discovering this extension',
    'AppExtension.PublicFolder': 'Folder in the package accessible to the host app, typically "Assets" or "Public"',
    'Registration': 'Path to the MCP server configuration JSON file, relative to the PublicFolder',
    // COM Server (windows.comServer)
    'ExeServer.Executable': 'Relative path to the COM server executable inside the package',
    'ExeServer.DisplayName': 'Name for this COM server, shown in system tools and diagnostics',
    'Class.Id': 'CLSID (GUID) that uniquely identifies this COM class, format: {xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}',
    // App Execution Alias (windows.appExecutionAlias)
    'ExecutionAlias.Alias': 'Command-line alias users type to launch your app (e.g., "myapp.exe"). Must end in .exe',
    // Background Tasks (windows.backgroundTasks)
    'Extension.EntryPoint': 'Activatable class ID for the background task (e.g., "MyApp.BackgroundTask"), or "Windows.FullTrustApplication" for Win32 apps',
    'Task.Type': 'Background task trigger type (e.g., "timer", "pushNotification", "systemEvent", "general")',
    // Protocol Activation (windows.protocol)
    'Protocol.Name': 'URI scheme this app handles (e.g., "myapp"). Users launch your app with myapp://. Lowercase letters, digits, and ".", "+", "-" only',
    // File Type Association (windows.fileTypeAssociation)
    'FileTypeAssociation.Name': 'Internal name for this file type association (letters, digits, periods only)',
    'DisplayName': 'User-friendly display name shown in the Open With dialog',
    'FileType': 'File extension to associate (must start with ".", e.g., ".txt", ".myext")',
    // Startup Task (windows.startupTask)
    'StartupTask.TaskId': 'Unique identifier for this startup task, used to enable/disable it programmatically',
    'StartupTask.Enabled': 'Whether the task runs automatically at user logon ("true" or "false")',
    'StartupTask.DisplayName': 'Name shown to the user in Task Manager Startup tab',
    // Share Target (windows.shareTarget)
    'DataFormat': 'Data format this share target accepts (e.g., "Text", "URI", "Bitmap", "Html", "StorageItems")',
    // App Service (windows.appService)
    'AppService.Name': 'Unique name for this app service that other apps use to connect (e.g., "com.contoso.myservice")',
    // Toast Notification Activation (windows.toastNotificationActivation)
    'ToastNotificationActivation.ToastActivatorCLSID': 'COM CLSID for toast activation, format: {xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx}',
};

interface FieldOwner { field: ExtensionField; elementName: string; ordinal: number }

/**
 * Recursively walk a DOM element extracting fields for the extension editor form.
 * Produces fully enriched fields with descriptions, editability, and text-content flags
 * so the webview can render them without re-parsing XML.
 */
function walkExtensionElement(
    element: Element, fields: ExtensionField[], isRoot: boolean,
    elementPath: number[] = [], owners: FieldOwner[] = [], occurrences = new Map<string, number>(),
): void {
    const localName = element.localName || element.nodeName.split(':').pop() || '';
    const ordinal = (occurrences.get(localName) ?? 0) + 1;
    occurrences.set(localName, ordinal);
    const addField = (field: ExtensionField): void => {
        field.elementPath = elementPath;
        fields.push(field);
        owners.push({ field, elementName: localName, ordinal });
    };

    // Category attribute on root is read-only
    if (isRoot) {
        const category = element.getAttribute('Category');
        if (category) {
            fields.push({ label: 'Category', value: category, editable: false, description: 'Extension category type' });
        }
    }

    // Extract attributes as ElementLocalName.AttributeName
    for (let i = 0; i < element.attributes.length; i++) {
        const attr = element.attributes.item(i);
        if (!attr) { continue; }
        const attrName = attr.localName || attr.nodeName;
        if (attrName === 'xmlns' || attr.nodeName.startsWith('xmlns:')) { continue; }
        if (attrName === 'Category' && isRoot) { continue; }
        const fieldKey = `${localName}.${attrName}`;
        addField({
            label: fieldKey,
            value: attr.value || '',
            editable: true,
            description: EXTENSION_FIELD_DESCRIPTIONS[fieldKey] || '',
        });
    }

    // Check for text-content elements (leaf elements with only text children)
    let hasChildElements = false;
    let textContent = '';
    const childNodes = element.childNodes;
    for (let i = 0; i < childNodes.length; i++) {
        const child = childNodes.item(i);
        if (child?.nodeType === 1) { hasChildElements = true; }
        else if (child?.nodeType === 3 || child?.nodeType === 4) { textContent += child.nodeValue || ''; }
    }

    if (!hasChildElements && textContent.trim()) {
        addField({
            label: localName,
            value: textContent.trim(),
            editable: true,
            description: EXTENSION_FIELD_DESCRIPTIONS[localName] || '',
            isTextContent: true,
        });
    } else if (!hasChildElements && !isRoot) {
        // Empty leaf element — show as editable blank field if no real attributes
        let nonXmlnsAttrs = 0;
        for (let i = 0; i < element.attributes.length; i++) {
            const attr = element.attributes.item(i);
            if (attr && !attr.nodeName.startsWith('xmlns')) { nonXmlnsAttrs++; }
        }
        if (nonXmlnsAttrs === 0) {
            addField({
                label: localName,
                value: '',
                editable: true,
                description: EXTENSION_FIELD_DESCRIPTIONS[localName] || '',
                isTextContent: true,
            });
        }
    }

    // Recurse into child elements
    let childIndex = 0;
    for (let i = 0; i < childNodes.length; i++) {
        const child = childNodes.item(i);
        if (child && child.nodeType === 1) {
            walkExtensionElement(child as Element, fields, false, [...elementPath, childIndex++], owners, occurrences);
        }
    }
}

/** Number repeated element names in labels (e.g. "Task[2].Type") so siblings are distinguishable. */
function labelRepeatedElements(owners: FieldOwner[]): void {
    const totals = new Map<string, number>();
    for (const { elementName, ordinal } of owners) {
        totals.set(elementName, Math.max(totals.get(elementName) ?? 0, ordinal));
    }
    for (const { field, elementName, ordinal } of owners) {
        if ((totals.get(elementName) ?? 0) < 2) { continue; }
        field.displayLabel = `${elementName}[${ordinal}]${field.label.substring(elementName.length)}`;
    }
}

/**
 * Parse appxmanifest.xml text into a ManifestData object.
 *
 * NOTE: Package-level <Extensions> (outside <Applications>) are not yet
 * parsed or editable. They are preserved in the XML but not surfaced in the
 * editor UI. Common package-level extensions include
 * windows.activatableClass.inProcessServer and background task host DLLs.
 * See: https://github.com/microsoft/winappVSCE/issues
 */
export function parseManifest(xmlText: string, options: { projectKind?: ProjectAppKind } = {}): ManifestData {
    const { doc, errors } = parseXml(xmlText);
    if (errors.length > 0) {
        throw new Error(`XML parse error: ${errors[0].message}`);
    }
    const root = doc.documentElement;
    if (!root) { throw new Error('Invalid XML: no root element'); }

    const capabilities = parseCapabilities(root);
    const hasRunFullTrust = capabilities.some(c => c === 'runFullTrust' || c.endsWith(':runFullTrust'));
    return {
        identity: parseIdentity(root),
        phoneIdentity: parsePhoneIdentity(root),
        properties: parseProperties(root),
        dependencies: parseDependencies(root),
        applications: parseApplications(root, { projectKind: options.projectKind, hasRunFullTrust }),
        capabilities,
        resources: parseResources(root),
    };
}

/**
 * Apply a field change to the XML text and return the updated XML string.
 * Uses surgical string replacements to preserve original formatting.
 * Falls back to DOM parse/serialize only when a new element must be created.
 */
export function applyFieldChange(
    xmlText: string,
    section: string,
    field: string,
    value: string,
    index?: number,
    subIndex?: number,
): string {
    const idx = index ?? 0;

    switch (section) {
        case 'identity':
            return applyIdentityChangeString(xmlText, field, value);
        case 'phoneIdentity':
            return applyPhoneIdentityChangeString(xmlText, field, value);
        case 'properties':
            return applyPropertiesChangeString(xmlText, field, value);
        case 'dependencies':
            return applyDependenciesChangeString(xmlText, field, value, idx, subIndex);
        case 'applications':
            return applyApplicationChangeString(xmlText, field, value, idx);
        case 'resources':
            return applyResourcesChangeString(xmlText, field, value, idx);
        default:
            return xmlText;
    }
}

// ─── Internal parsing helpers ───────────────────────────────────────

function parseIdentity(root: Element): IdentityData {
    const el = getChildByLocalName(root, 'Identity');
    return {
        name: el?.getAttribute('Name') ?? '',
        publisher: el?.getAttribute('Publisher') ?? '',
        version: el?.getAttribute('Version') ?? '',
        processorArchitecture: el?.getAttribute('ProcessorArchitecture') ?? 'neutral',
        resourceId: el?.getAttribute('ResourceId') ?? '',
    };
}

function parsePhoneIdentity(root: Element): PhoneIdentityData | null {
    const el = findChildByLocalNameNS(root, 'PhoneIdentity');
    if (!el) { return null; }
    return {
        phoneProductId: el.getAttribute('PhoneProductId') ?? '',
        phonePublisherId: el.hasAttribute('PhonePublisherId') ? (el.getAttribute('PhonePublisherId') ?? '') : undefined,
    };
}

function parseProperties(root: Element): PropertiesData {
    const el = getChildByLocalName(root, 'Properties');

    // Parse uap13:AutoUpdate → AppInstaller File (older editor builds wrote a Uri attribute)
    let autoUpdateUri = '';
    if (el) {
        const autoUpdateEl = findChildByLocalNameNS(el, 'AutoUpdate');
        if (autoUpdateEl) {
            const appInstallerEl = findChildByLocalNameNS(autoUpdateEl, 'AppInstaller');
            if (appInstallerEl) {
                autoUpdateUri = appInstallerEl.getAttribute('File') || appInstallerEl.getAttribute('Uri') || '';
            }
        }
    }

    // Parse uap10:PackageIntegrity → Content Enforcement
    let packageIntegrityEnforcement = '';
    if (el) {
        const pkgIntEl = findChildByLocalNameNS(el, 'PackageIntegrity');
        if (pkgIntEl) {
            const contentEl = findChildByLocalNameNS(pkgIntEl, 'Content');
            if (contentEl) {
                packageIntegrityEnforcement = contentEl.getAttribute('Enforcement') ?? '';
            } else {
                // PackageIntegrity exists but no Content child — mark as present but not enforced
                packageIntegrityEnforcement = 'false';
            }
        }
    }

    return {
        displayName: getChildTextContent(el, 'DisplayName'),
        publisherDisplayName: getChildTextContent(el, 'PublisherDisplayName'),
        description: getChildTextContent(el, 'Description'),
        logo: getChildTextContent(el, 'Logo'),
        framework: getChildTextContent(el, 'Framework').toLowerCase(),
        resourcePackage: getChildTextContent(el, 'ResourcePackage').toLowerCase(),
        supportedUsers: getChildTextContent(el, 'SupportedUsers'),
        allowExecution: getChildTextContent(el, 'AllowExecution'),
        fileSystemWriteVirtualization: getChildTextContent(el, 'FileSystemWriteVirtualization'),
        registryWriteVirtualization: getChildTextContent(el, 'RegistryWriteVirtualization'),
        modificationPackage: getChildTextContent(el, 'ModificationPackage').toLowerCase(),
        allowExternalContent: getChildTextContent(el, 'AllowExternalContent'),
        autoUpdateUri,
        packageIntegrityEnforcement,
        updateWhileInUse: getChildTextContent(el, 'UpdateWhileInUse'),
    };
}

function parseDependencies(root: Element): DependenciesData {
    const el = getChildByLocalName(root, 'Dependencies');
    const targetDeviceFamilies: TargetDeviceFamilyData[] = [];
    const packageDependencies: PackageDependencyData[] = [];
    const mainPackageDependencies: MainPackageDependencyData[] = [];
    const driverConstraints: DriverConstraintData[] = [];
    const osPackageDependencies: OSPackageDependencyData[] = [];
    const hostRuntimeDependencies: HostRuntimeDependencyData[] = [];
    const externalDependencies: ExternalDependencyData[] = [];

    if (el) {
        for (const child of getChildrenByLocalName(el, 'TargetDeviceFamily')) {
            targetDeviceFamilies.push({
                name: child.getAttribute('Name') ?? '',
                minVersion: child.getAttribute('MinVersion') ?? '',
                maxVersionTested: child.getAttribute('MaxVersionTested') ?? '',
            });
        }
        for (const child of getChildrenByLocalName(el, 'PackageDependency')) {
            packageDependencies.push({
                name: child.getAttribute('Name') ?? '',
                minVersion: child.getAttribute('MinVersion') ?? '',
                publisher: child.getAttribute('Publisher') ?? '',
                optional: child.getAttribute('uap6:Optional') ?? '',
            });
        }
        for (const child of getChildrenByLocalName(el, 'MainPackageDependency')) {
            mainPackageDependencies.push({
                name: child.getAttribute('Name') ?? '',
            });
        }
        for (const child of getChildrenByLocalName(el, 'DriverDependency')) {
            for (const dc of getChildrenByLocalName(child, 'DriverConstraint')) {
                driverConstraints.push({
                    name: dc.getAttribute('Name') ?? '',
                    minVersion: dc.getAttribute('MinVersion') ?? '',
                    minDate: dc.getAttribute('MinDate') ?? '',
                });
            }
        }
        for (const child of getChildrenByLocalName(el, 'OSPackageDependency')) {
            osPackageDependencies.push({
                name: child.getAttribute('Name') ?? '',
                version: child.getAttribute('Version') ?? '',
            });
        }
        for (const child of getChildrenByLocalName(el, 'HostRuntimeDependency')) {
            hostRuntimeDependencies.push({
                name: child.getAttribute('Name') ?? '',
                publisher: child.getAttribute('Publisher') ?? '',
                minVersion: child.getAttribute('MinVersion') ?? '',
            });
        }
        for (const child of getChildrenByLocalName(el, 'ExternalDependency')) {
            externalDependencies.push({
                name: child.getAttribute('Name') ?? '',
                publisher: child.getAttribute('Publisher') ?? '',
                minVersion: child.getAttribute('MinVersion') ?? '',
                optional: child.getAttribute('Optional') ?? '',
            });
        }
    }

    return {
        targetDeviceFamilies, packageDependencies,
        mainPackageDependencies, driverConstraints, osPackageDependencies,
        hostRuntimeDependencies, externalDependencies,
    };
}

function parseApplications(root: Element, hints: AppModelHints): ApplicationData[] {
    const appsEl = getChildByLocalName(root, 'Applications');
    if (!appsEl) { return []; }

    const apps: ApplicationData[] = [];
    for (const appEl of getChildrenByLocalName(appsEl, 'Application')) {
        const visualEl = findChildByLocalNameNS(appEl, 'VisualElements');
        const defaultTile = visualEl ? findChildByLocalNameNS(visualEl, 'DefaultTile') : null;
        const lockScreen = visualEl ? findChildByLocalNameNS(visualEl, 'LockScreen') : null;
        const splashScreen = visualEl ? findChildByLocalNameNS(visualEl, 'SplashScreen') : null;

        // Parse ShowNameOnTiles
        const showNameOnTiles: string[] = [];
        if (defaultTile) {
            const showNameEl = findChildByLocalNameNS(defaultTile, 'ShowNameOnTiles');
            if (showNameEl) {
                const showOnEls = getChildrenByLocalName(showNameEl, 'ShowOn');
                for (const showOn of showOnEls) {
                    const tile = showOn.getAttribute('Tile');
                    if (tile) { showNameOnTiles.push(tile); }
                }
            }
        }

        // Gather extension data: raw XML + pre-parsed fields from the DOM
        const extensions: ExtensionData[] = [];
        let hasFullTrustProcess = false;
        const extEl = getChildByLocalName(appEl, 'Extensions');
        if (extEl) {
            const serializer = new XMLSerializer();
            const extChildren = extEl.childNodes;
            for (let i = 0; i < extChildren.length; i++) {
                const child = extChildren[i];
                if (child.nodeType === 1) {
                    if ((child as Element).getAttribute('Category') === 'windows.fullTrustProcess') { hasFullTrustProcess = true; }
                    const xml = serializer.serializeToString(child as Element);
                    const fields: ExtensionField[] = [];
                    const owners: FieldOwner[] = [];
                    walkExtensionElement(child as Element, fields, true, [], owners);
                    labelRepeatedElements(owners);
                    extensions.push({ xml, fields });
                }
            }
        }

        const runtimeBehavior = appEl.getAttribute('uap10:RuntimeBehavior') ?? appEl.getAttribute('RuntimeBehavior') ?? '';
        const entryPoint = appEl.getAttribute('EntryPoint') ?? '';
        apps.push({
            id: appEl.getAttribute('Id') ?? '',
            executable: appEl.getAttribute('Executable') ?? '',
            entryPoint,
            trustLevel: appEl.getAttribute('uap10:TrustLevel') ?? appEl.getAttribute('TrustLevel') ?? '',
            runtimeBehavior,
            supportsMultipleInstances:
                appEl.getAttribute('uap4:SupportsMultipleInstances')
                ?? appEl.getAttribute('uap10:SupportsMultipleInstances')
                ?? appEl.getAttribute('desktop4:SupportsMultipleInstances')
                ?? appEl.getAttribute('iot2:SupportsMultipleInstances')
                ?? '',
            isUwp: isUwpApplication(runtimeBehavior, entryPoint, { ...hints, hasFullTrustProcess }),
            isConsole: Array.from({ length: appEl.attributes.length }, (_, i) => appEl.attributes.item(i))
                .some(attr => attr?.localName === 'Subsystem' && attr.value.trim().toLowerCase() === 'console'),
            parameters: appEl.getAttribute('uap10:Parameters') ?? '',
            visualElements: {
                displayName: visualEl?.getAttribute('DisplayName') ?? '',
                description: visualEl?.getAttribute('Description') ?? '',
                backgroundColor: visualEl?.getAttribute('BackgroundColor') ?? '',
                square150x150Logo: visualEl?.getAttribute('Square150x150Logo') ?? '',
                square44x44Logo: visualEl?.getAttribute('Square44x44Logo') ?? '',
                appListEntry: visualEl?.getAttribute('AppListEntry') ?? '',
                wide310x150Logo: defaultTile?.getAttribute('Wide310x150Logo') ?? null,
                square71x71Logo: defaultTile?.getAttribute('Square71x71Logo') ?? null,
                square310x310Logo: defaultTile?.getAttribute('Square310x310Logo') ?? null,
                shortName: defaultTile?.getAttribute('ShortName') ?? '',
                badgeLogo: lockScreen?.getAttribute('BadgeLogo') ?? null,
                lockScreenNotification: lockScreen?.getAttribute('Notification') ?? '',
                splashScreenImage: splashScreen?.getAttribute('Image') ?? null,
                splashScreenBackgroundColor: splashScreen?.getAttribute('BackgroundColor') ?? '',
                showNameOnTiles,
            },
            extensions,
        });
    }
    return apps;
}

function parseCapabilities(root: Element): string[] {
    const capsEl = getChildByLocalName(root, 'Capabilities');
    if (!capsEl) { return []; }

    const capabilities: string[] = [];
    const children = capsEl.childNodes;
    for (let i = 0; i < children.length; i++) {
        const child = children[i];
        if (child.nodeType !== 1) { continue; }
        const el = child as Element;
        const name = el.getAttribute('Name') ?? '';
        if (!name) { continue; }

        const localName = el.localName ?? '';
        const prefix = el.prefix ?? '';

        if (localName === 'DeviceCapability') {
            capabilities.push(`device:${name}`);
        } else if (localName === 'CustomCapability') {
            // uap4:CustomCapability — store as just the Name (no prefix)
            capabilities.push(name);
        } else if (prefix) {
            capabilities.push(`${prefix}:${name}`);
        } else {
            capabilities.push(name);
        }
    }
    return capabilities;
}

function parseResources(root: Element): ResourceData[] {
    const resourcesEl = getChildByLocalName(root, 'Resources');
    if (!resourcesEl) { return []; }

    const resources: ResourceData[] = [];
    for (const child of getChildrenByLocalName(resourcesEl, 'Resource')) {
        resources.push({
            language: child.getAttribute('Language') ?? '',
            scale: child.getAttribute('uap:Scale') ?? child.getAttribute('Scale') ?? '',
            dxFeatureLevel: child.getAttribute('uap:DXFeatureLevel') ?? child.getAttribute('DXFeatureLevel') ?? '',
        });
    }
    return resources;
}

// ─── Surgical string-based field change helpers ─────────────────────



function applyIdentityChangeString(xml: string, field: string, value: string): string {
    const attrMap: Record<string, string> = {
        name: 'Name',
        publisher: 'Publisher',
        version: 'Version',
        processorArchitecture: 'ProcessorArchitecture',
        resourceId: 'ResourceId',
    };
    const attr = attrMap[field];
    if (!attr) { return xml; }

    const pattern = /<Identity\b[^>]*>/s;
    // For optional fields, empty value means remove the attribute
    if (!value && field === 'resourceId') {
        return removeAttribute(xml, pattern, attr);
    }
    const result = replaceAttribute(xml, pattern, attr, value);
    if (result !== null) { return result; }

    // Attribute doesn't exist yet — add it
    return addAttributeToElement(xml, pattern, attr, value);
}

function applyPhoneIdentityChangeString(xml: string, field: string, value: string): string {
    const attrMap: Record<string, string> = {
        phoneProductId: 'PhoneProductId',
        phonePublisherId: 'PhonePublisherId',
    };
    const attr = attrMap[field];
    if (!attr) { return xml; }

    const pattern = /<(?:[\w.-]+:)?PhoneIdentity\b[^>]*>/s;

    // For optional PhonePublisherId, empty value means remove the attribute
    if (!value && field === 'phonePublisherId') {
        return removeAttribute(xml, pattern, attr);
    }

    const result = replaceAttribute(xml, pattern, attr, value);
    if (result !== null) { return result; }

    // Attribute doesn't exist yet — add it
    return addAttributeToElement(xml, pattern, attr, value);
}

function applyPropertiesChangeString(xml: string, field: string, value: string): string {
    const tagMap: Record<string, string> = {
        displayName: 'DisplayName',
        publisherDisplayName: 'PublisherDisplayName',
        description: 'Description',
        logo: 'Logo',
        framework: 'Framework',
        resourcePackage: 'ResourcePackage',
        supportedUsers: 'SupportedUsers',
        allowExecution: 'AllowExecution',
        fileSystemWriteVirtualization: 'FileSystemWriteVirtualization',
        registryWriteVirtualization: 'RegistryWriteVirtualization',
        modificationPackage: 'ModificationPackage',
        allowExternalContent: 'AllowExternalContent',
        updateWhileInUse: 'UpdateWhileInUse',
    };

    // Map of fields that need namespace prefixes when inserting new elements
    const nsPrefix: Record<string, { prefix: string; uri: string }> = {
        supportedUsers: { prefix: 'uap', uri: NS.uap },
        allowExecution: { prefix: 'uap6', uri: 'http://schemas.microsoft.com/appx/manifest/uap/windows10/6' },
        fileSystemWriteVirtualization: { prefix: 'desktop6', uri: 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/6' },
        registryWriteVirtualization: { prefix: 'desktop6', uri: 'http://schemas.microsoft.com/appx/manifest/desktop/windows10/6' },
        modificationPackage: { prefix: 'rescap6', uri: 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities/6' },
        allowExternalContent: { prefix: 'uap10', uri: NS.uap10 },
        updateWhileInUse: { prefix: 'uap17', uri: 'http://schemas.microsoft.com/appx/manifest/uap/windows10/17' },
    };

    // Special handling for autoUpdateUri (nested: uap13:AutoUpdate > uap13:AppInstaller File="...")
    if (field === 'autoUpdateUri') {
        return applyAutoUpdateUri(xml, value);
    }

    // Special handling for packageIntegrityEnforcement (nested: uap10:PackageIntegrity > uap10:Content Enforcement="...")
    if (field === 'packageIntegrityEnforcement') {
        return applyPackageIntegrityEnforcement(xml, value);
    }

    const tag = tagMap[field];
    if (!tag) { return xml; }

    // Match <Tag>text</Tag> (with any namespace prefix)
    const tagRegex = new RegExp(`(<${tag}>|<[\\w.-]+:${tag}>)(.*?)(<\\/${tag}>|<\\/[\\w.-]+:${tag}>)`, 's');

    // If value is empty, remove the element entirely
    if (!value) {
        const fullTagRegex = new RegExp(`[ \t]*(?:<${tag}>|<[\\w.-]+:${tag}>).*?(?:<\\/${tag}>|<\\/[\\w.-]+:${tag}>)[ \t]*\\r?\\n?`, 's');
        const removeMatch = fullTagRegex.exec(xml);
        if (removeMatch) {
            return xml.substring(0, removeMatch.index) + xml.substring(removeMatch.index + removeMatch[0].length);
        }
        return xml;
    }

    // Writing the current value leaves the text unchanged, so "not found" must come from the match itself.
    if (tagRegex.test(xml)) {
        return replaceElementText(xml, tagRegex, value);
    }

    // The element wasn't found and the value is non-empty: insert it into <Properties>
    let workXml = xml;

    // Ensure namespace for prefixed elements
    const ns = nsPrefix[field];
    if (ns) {
        workXml = ensureIgnorableNamespace(ensureNamespace(workXml, ns.prefix, ns.uri), ns.prefix);
    }

    let propsBounds = findParentBounds(workXml, 'Properties');
    if (!propsBounds) {
        // Create <Properties> before </Package>
        const pkgClose = workXml.lastIndexOf('</Package>');
        if (pkgClose < 0) { return xml; }
        const pkgIndent = detectIndent(workXml, pkgClose);
        const propsIndent = pkgIndent + '  ';
        const block = propsIndent + '<Properties>\n' + propsIndent + '</Properties>\n';
        let lineStart = pkgClose;
        while (lineStart > 0 && workXml[lineStart - 1] !== '\n') { lineStart--; }
        workXml = workXml.substring(0, lineStart) + block + workXml.substring(lineStart);
        propsBounds = findParentBounds(workXml, 'Properties');
        if (!propsBounds) { return xml; }
    }
    const propIndent = detectIndent(workXml, propsBounds.openStart);
    const elemTag = ns ? `${ns.prefix}:${tag}` : tag;
    return insertChildBeforeClose(workXml, propsBounds.contentEnd, `<${elemTag}>${escapeXmlText(value)}</${elemTag}>`, propIndent);
}

/** Namespace URI that older editor builds wrote for uap13 by mistake. */
const LEGACY_UAP13_URI = 'http://schemas.microsoft.com/appx/manifest/uap/windows/10/13';

/** Handle autoUpdateUri: manages uap13:AutoUpdate > uap13:AppInstaller File="..." */
function applyAutoUpdateUri(xml: string, value: string): string {
    const autoUpdateRegex = /[ \t]*<(?:[\w.-]+:)?AutoUpdate\b[^>]*>[\s\S]*?<\/(?:[\w.-]+:)?AutoUpdate\s*>[ \t]*\r?\n?/s;
    if (!value) {
        // Remove entire AutoUpdate block
        const match = autoUpdateRegex.exec(xml);
        if (match) {
            return xml.substring(0, match.index) + xml.substring(match.index + match[0].length);
        }
        return xml;
    }

    // Update the existing AppInstaller File, migrating markup written by older editor builds.
    const workingXml = xml.replace(
        new RegExp(`(xmlns:uap13\\s*=\\s*)(["'])${escapeRegex(LEGACY_UAP13_URI)}\\2`), `$1$2${NS.uap13}$2`);
    const autoUpdateBounds = findParentBounds(workingXml, 'AutoUpdate');
    if (autoUpdateBounds) {
        const appInstallerRegex = /<(?:[\w.-]+:)?AppInstaller\b[^>]*\/?>/s;
        const scopedXml = workingXml.substring(autoUpdateBounds.contentStart, autoUpdateBounds.contentEnd);
        const appInstallerMatch = appInstallerRegex.exec(scopedXml);
        if (appInstallerMatch) {
            const absStart = autoUpdateBounds.contentStart + appInstallerMatch.index;
            const absEnd = absStart + appInstallerMatch[0].length;
            let tag = workingXml.substring(absStart, absEnd);
            if (!/\sFile\s*=/.test(tag)) {
                tag = tag.replace(/(\s)Uri(\s*=)/, '$1File$2');
            }
            const migrated = workingXml.substring(0, absStart) + tag + workingXml.substring(absEnd);
            const result = replaceAttribute(migrated, new RegExp(escapeRegex(tag)), 'File', value);
            if (result !== null) { return result; }
        }
    }

    // No AutoUpdate element — insert one into Properties (guard against duplicate)
    if (/AutoUpdate/i.test(workingXml)) { return xml; }
    const workXml = ensureIgnorableNamespace(ensureNamespace(workingXml, 'uap13', NS.uap13), 'uap13');
    const propsBounds = findParentBounds(workXml, 'Properties');
    if (!propsBounds) { return xml; }
    const propIndent = detectIndent(workXml, propsBounds.openStart);
    const childIndent = propIndent + '  ';
    const block = `<uap13:AutoUpdate>\n${childIndent}  <uap13:AppInstaller File="${escapeXmlAttr(value)}" />\n${childIndent}</uap13:AutoUpdate>`;
    return insertChildBeforeClose(workXml, propsBounds.contentEnd, block, propIndent);
}

/** Handle packageIntegrityEnforcement: manages uap10:PackageIntegrity > uap10:Content Enforcement="..." */
function applyPackageIntegrityEnforcement(xml: string, value: string): string {
    const pkgIntRegex = /[ \t]*<(?:[\w.-]+:)?PackageIntegrity\b[^>]*>[\s\S]*?<\/(?:[\w.-]+:)?PackageIntegrity\s*>[ \t]*\r?\n?/s;
    if (!value) {
        // Remove entire PackageIntegrity block
        const match = pkgIntRegex.exec(xml);
        if (match) {
            return xml.substring(0, match.index) + xml.substring(match.index + match[0].length);
        }
        return xml;
    }

    // Try to update existing Content Enforcement attribute (scoped to PackageIntegrity block)
    const pkgIntBounds = findParentBounds(xml, 'PackageIntegrity');
    if (pkgIntBounds) {
        const contentRegex = /<(?:[\w.-]+:)?Content\b[^>]*\/?>/s;
        const scopedXml = xml.substring(pkgIntBounds.contentStart, pkgIntBounds.contentEnd);
        const contentMatch = contentRegex.exec(scopedXml);
        if (contentMatch) {
            const absStart = pkgIntBounds.contentStart + contentMatch.index;
            const absEnd = absStart + contentMatch[0].length;
            const fullRegex = new RegExp(escapeRegex(xml.substring(absStart, absEnd)));
            const result = replaceAttribute(xml, fullRegex, 'Enforcement', value);
            if (result !== null) { return result; }
        }
    }

    // No PackageIntegrity element — insert one into Properties (guard against duplicate)
    if (/PackageIntegrity/i.test(xml)) { return xml; }
    const workXml = ensureIgnorableNamespace(ensureNamespace(xml, 'uap10', NS.uap10), 'uap10');
    const propsBounds = findParentBounds(workXml, 'Properties');
    if (!propsBounds) { return xml; }
    const propIndent = detectIndent(workXml, propsBounds.openStart);
    const childIndent = propIndent + '  ';
    const block = `<uap10:PackageIntegrity>\n${childIndent}  <uap10:Content Enforcement="${escapeXmlAttr(value)}" />\n${childIndent}</uap10:PackageIntegrity>`;
    return insertChildBeforeClose(workXml, propsBounds.contentEnd, block, propIndent);
}

/** Find the Nth element matching tagRegex, then replace or add the given attribute. */
function applyNthElementAttrChange(
    xml: string, tagRegex: RegExp, index: number, attr: string, value: string,
    opts?: { removeOnEmpty?: boolean }
): string {
    let match: RegExpExecArray | null;
    let count = 0;
    while ((match = tagRegex.exec(xml)) !== null) {
        if (count === index) {
            // Use positional slicing to ensure we operate on this specific match,
            // not the first textually-identical element elsewhere in the XML.
            const pos = match.index;
            const elemText = match[0];
            const before = xml.substring(0, pos);
            const after = xml.substring(pos + elemText.length);
            const elemRegex = new RegExp(escapeRegex(elemText));
            if (opts?.removeOnEmpty && !value) {
                const modified = removeAttribute(elemText, elemRegex, attr);
                return before + modified + after;
            }
            const replaced = replaceAttribute(elemText, elemRegex, attr, value);
            if (replaced !== null) { return before + replaced + after; }
            const added = addAttributeToElement(elemText, elemRegex, attr, value);
            return before + added + after;
        }
        count++;
    }
    return xml;
}

const DEP_FIELD_CONFIG: Record<string, {
    prefix: string;
    tagRegex: RegExp;
    attrMap: Record<string, string>;
    removeOnEmpty?: string[];
    ensureNamespace?: { prefix: string; uri: string; fields: string[] };
}> = {
    targetDeviceFamily: {
        prefix: 'targetDeviceFamily.',
        tagRegex: /<TargetDeviceFamily\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', minVersion: 'MinVersion', maxVersionTested: 'MaxVersionTested' },
    },
    packageDependency: {
        prefix: 'packageDependency.',
        tagRegex: /<PackageDependency\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', minVersion: 'MinVersion', publisher: 'Publisher', optional: 'uap6:Optional' },
        removeOnEmpty: ['optional'],
        ensureNamespace: { prefix: 'uap6', uri: 'http://schemas.microsoft.com/appx/manifest/uap/windows10/6', fields: ['optional'] },
    },
    mainPackageDependency: {
        prefix: 'mainPackageDependency.',
        tagRegex: /<uap3:MainPackageDependency\b[^>]*\/?>/gs,
        attrMap: { name: 'Name' },
    },
    osPackageDependency: {
        prefix: 'osPackageDependency.',
        tagRegex: /<uap7:OSPackageDependency\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', version: 'Version' },
    },
    hostRuntimeDependency: {
        prefix: 'hostRuntimeDependency.',
        tagRegex: /<uap10:HostRuntimeDependency\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', publisher: 'Publisher', minVersion: 'MinVersion' },
    },
    externalDependency: {
        prefix: 'externalDependency.',
        tagRegex: /<win32dependencies:ExternalDependency\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', publisher: 'Publisher', minVersion: 'MinVersion', optional: 'Optional' },
        removeOnEmpty: ['optional'],
    },
    driverConstraint: {
        prefix: 'driverConstraint.',
        tagRegex: /<uap5:DriverConstraint\b[^>]*\/?>/gs,
        attrMap: { name: 'Name', minVersion: 'MinVersion', minDate: 'MinDate' },
    },
};

function applyDependenciesChangeString(xml: string, field: string, value: string, index: number, subIndex?: number): string {
    for (const cfg of Object.values(DEP_FIELD_CONFIG)) {
        if (field.startsWith(cfg.prefix)) {
            const subField = field.replace(cfg.prefix, '');
            const attr = cfg.attrMap[subField];
            if (!attr) { return xml; }
            // Reset lastIndex since regexes have the global flag
            cfg.tagRegex.lastIndex = 0;
            const removeOnEmpty = cfg.removeOnEmpty?.includes(subField);
            // Ensure namespace if configured for this field
            if (cfg.ensureNamespace && cfg.ensureNamespace.fields.includes(subField) && value) {
                xml = ensureNamespace(xml, cfg.ensureNamespace.prefix, cfg.ensureNamespace.uri); // lgtm[js/incomplete-multi-character-sanitization]
            }
            return applyNthElementAttrChange(xml, cfg.tagRegex, index, attr, value,
                removeOnEmpty ? { removeOnEmpty: true } : undefined);
        }
    }

    return xml;
}

function applyResourcesChangeString(xml: string, field: string, value: string, index: number): string {
    const attrMap: Record<string, string> = {
        language: 'Language',
        scale: 'uap:Scale',
        dxFeatureLevel: 'uap:DXFeatureLevel',
    };
    let attr = attrMap[field];
    if (!attr) { return xml; }

    const regex = /<Resource\b[^>]*\/?>/gs;
    let match: RegExpExecArray | null;
    let count = 0;
    while ((match = regex.exec(xml)) !== null) {
        if (count === index) {
            // M4: Detect if the element uses unprefixed variant (Scale vs uap:Scale)
            if (attr.startsWith('uap:')) {
                const bareAttr = attr.substring(4);
                if (match[0].includes(`${bareAttr}=`) && !match[0].includes(`uap:${bareAttr}=`)) {
                    attr = bareAttr;
                }
            }

            const elemRegex = new RegExp(escapeRegex(match[0]));
            if (!value) {
                return removeAttribute(xml, elemRegex, attr);
            }

            // Ensure uap namespace when adding uap-prefixed attrs
            let workXml = xml;
            if (attr.startsWith('uap:')) {
                workXml = ensureNamespace(workXml, 'uap', NS.uap);
                // Re-find element after possible namespace insertion shift
                const reMatch = new RegExp(escapeRegex(match[0])).exec(workXml);
                if (!reMatch) { return workXml; }
            }

            const workElemRegex = new RegExp(escapeRegex(match[0]));
            const result = replaceAttribute(workXml, workElemRegex, attr, value);
            if (result !== null) { return result; }
            return addAttributeToElement(workXml, workElemRegex, attr, value);
        }
        count++;
    }
    return xml;
}

function applyApplicationChangeString(xml: string, field: string, value: string, index: number): string {
    const supportsMultipleInstancesAttrs = [
        { qName: 'uap4:SupportsMultipleInstances', prefix: 'uap4', uri: NS.uap4 },
        { qName: 'uap10:SupportsMultipleInstances', prefix: 'uap10', uri: NS.uap10 },
        { qName: 'desktop4:SupportsMultipleInstances', prefix: 'desktop4', uri: NS.desktop4 },
        { qName: 'iot2:SupportsMultipleInstances', prefix: 'iot2', uri: NS.iot2 },
    ];
    const getExistingSupportsMultipleInstancesAttr = (elementText: string): typeof supportsMultipleInstancesAttrs[number] | undefined =>
        supportsMultipleInstancesAttrs.find(attr => new RegExp(`(?:^|\\s)${escapeRegex(attr.qName)}\\s*=`).test(elementText));

    // Top-level Application attributes
    const appAttrMap: Record<string, string> = {
        id: 'Id',
        executable: 'Executable',
        entryPoint: 'EntryPoint',
    };
    // Optional Application attributes that should be removed when empty
    const optionalAppAttrs: Record<string, string> = {
        trustLevel: 'uap10:TrustLevel',
        runtimeBehavior: 'uap10:RuntimeBehavior',
        supportsMultipleInstances: 'uap10:SupportsMultipleInstances',
        parameters: 'uap10:Parameters',
    };
    if (appAttrMap[field] || optionalAppAttrs[field]) {
        const attr = appAttrMap[field] || optionalAppAttrs[field];
        const regex = /<Application\b[^>]*>/gs;
        let match: RegExpExecArray | null;
        let count = 0;
        while ((match = regex.exec(xml)) !== null) {
            if (count === index) {
                const elemRegex = new RegExp(escapeRegex(match[0]));
                if (field === 'supportsMultipleInstances') {
                    const existingAttr = getExistingSupportsMultipleInstancesAttr(match[0]) ?? supportsMultipleInstancesAttrs[1];
                    if (!value) {
                        return removeAttribute(xml, elemRegex, existingAttr.qName);
                    }

                    let workXml = ensureNamespace(xml, existingAttr.prefix, existingAttr.uri);
                    const regex2 = /<Application\b[^>]*>/gs;
                    let m2: RegExpExecArray | null;
                    let c2 = 0;
                    while ((m2 = regex2.exec(workXml)) !== null) {
                        if (c2 === index) {
                            const elemRegex2 = new RegExp(escapeRegex(m2[0]));
                            const result = replaceAttribute(workXml, elemRegex2, existingAttr.qName, value);
                            if (result !== null) { return result; }
                            return addAttributeToElement(workXml, elemRegex2, existingAttr.qName, value);
                        }
                        c2++;
                    }
                    return workXml;
                }

                // Optional attrs: remove when empty
                if (optionalAppAttrs[field] && !value) {
                    return removeAttribute(xml, elemRegex, attr);
                }
                // Ensure uap10 namespace for uap10: attributes
                if (optionalAppAttrs[field]?.startsWith('uap10:')) {
                    xml = ensureNamespace(xml, 'uap10', 'http://schemas.microsoft.com/appx/manifest/uap/windows10/10');
                    // Re-find after namespace insertion
                    const regex2 = /<Application\b[^>]*>/gs;
                    let m2: RegExpExecArray | null;
                    let c2 = 0;
                    while ((m2 = regex2.exec(xml)) !== null) {
                        if (c2 === index) {
                            const elemRegex2 = new RegExp(escapeRegex(m2[0]));
                            const result = replaceAttribute(xml, elemRegex2, attr, value);
                            if (result !== null) { return result; }
                            return addAttributeToElement(xml, elemRegex2, attr, value);
                        }
                        c2++;
                    }
                    return xml;
                }
                const result = replaceAttribute(xml, elemRegex, attr, value);
                if (result !== null) { return result; }
                return addAttributeToElement(xml, elemRegex, attr, value);
            }
            count++;
        }
        return xml;
    }

    // VisualElements attributes — scope searches to the nth Application's region
    if (field.startsWith('visualElements.')) {
        const veField = field.replace('visualElements.', '');

        // Find the bounds of the nth Application element to scope all searches
        const appRegion = findNthApplicationRegion(xml, index);
        if (!appRegion) { return xml; }
        const { start: appStart, end: appEnd } = appRegion;
        const appXml = xml.substring(appStart, appEnd);

        function applyScopedAttrOp(
            fullXml: string, pattern: RegExp, attrName: string,
            op: 'replace' | 'add' | 'remove', newValue?: string
        ): string | null {
            const region = fullXml.substring(appStart, appEnd);
            const match = pattern.exec(region);
            if (!match) { return null; }
            const absIdx = appStart + match.index;
            const elemRegex = new RegExp(escapeRegex(match[0]));
            const before = fullXml.substring(0, absIdx);
            const after = fullXml.substring(absIdx);
            if (op === 'remove') {
                const removed = removeAttribute(after, elemRegex, attrName);
                return removed !== after ? before + removed : fullXml;
            } else if (op === 'replace') {
                const replaced = replaceAttribute(after, elemRegex, attrName, newValue!);
                return replaced !== null ? before + replaced : null;
            } else {
                const added = addAttributeToElement(after, elemRegex, attrName, newValue!);
                return before + added;
            }
        }

        // Attributes on DefaultTile
        const defaultTileAttrs: Record<string, string> = {
            wide310x150Logo: 'Wide310x150Logo',
            square71x71Logo: 'Square71x71Logo',
            square310x310Logo: 'Square310x310Logo',
            shortName: 'ShortName',
        };
        if (defaultTileAttrs[veField]) {
            const dtPattern = /<(?:[\w.-]+:)?DefaultTile\b[^>]*?\/?>/s;
            if (!value && veField === 'shortName') {
                return applyScopedAttrOp(xml, dtPattern, defaultTileAttrs[veField], 'remove') ?? xml;
            }
            const result = applyScopedAttrOp(xml, /<(?:[\w.-]+:)?DefaultTile\b[^>]*>/s, defaultTileAttrs[veField], 'replace', value);
            if (result !== null) { return result; }
            const addResult = applyScopedAttrOp(xml, dtPattern, defaultTileAttrs[veField], 'add', value);
            if (addResult !== null) { return addResult; }
            // No DefaultTile element exists — fall through to create one
        }

        // Attributes on LockScreen
        if (veField === 'badgeLogo' || veField === 'lockScreenNotification') {
            const lockAttr = veField === 'badgeLogo' ? 'BadgeLogo' : 'Notification';
            const lsPattern = /<(?:[\w.-]+:)?LockScreen\b[^>]*?\/?>/s;
            if (!value && veField === 'lockScreenNotification') {
                return applyScopedAttrOp(xml, lsPattern, lockAttr, 'remove') ?? xml;
            }
            const result = applyScopedAttrOp(xml, /<(?:[\w.-]+:)?LockScreen\b[^>]*>/s, lockAttr, 'replace', value);
            if (result !== null) { return result; }
            const addResult = applyScopedAttrOp(xml, lsPattern, lockAttr, 'add', value);
            if (addResult !== null) { return addResult; }
            // No LockScreen element exists — fall through to create one
        }

        // Attributes on SplashScreen
        if (veField === 'splashScreenImage' || veField === 'splashScreenBackgroundColor') {
            const splashAttr = veField === 'splashScreenImage' ? 'Image' : 'BackgroundColor';
            const ssPattern = /<(?:[\w.-]+:)?SplashScreen\b[^>]*?\/?>/s;
            if (!value && veField === 'splashScreenBackgroundColor') {
                return applyScopedAttrOp(xml, ssPattern, splashAttr, 'remove') ?? xml;
            }
            const result = applyScopedAttrOp(xml, /<(?:[\w.-]+:)?SplashScreen\b[^>]*>/s, splashAttr, 'replace', value);
            if (result !== null) { return result; }
            const addResult = applyScopedAttrOp(xml, ssPattern, splashAttr, 'add', value);
            if (addResult !== null) { return addResult; }
            // No SplashScreen element exists — fall through to create one
        }

        // AppListEntry on VisualElements
        const attrMap: Record<string, string> = {
            displayName: 'DisplayName',
            description: 'Description',
            backgroundColor: 'BackgroundColor',
            square150x150Logo: 'Square150x150Logo',
            square44x44Logo: 'Square44x44Logo',
            appListEntry: 'AppListEntry',
        };
        if (attrMap[veField]) {
            if (!value && veField === 'appListEntry') {
                return applyScopedAttrOp(xml, /<(?:[\w.-]+:)?VisualElements\b[^>]*?\/?>/s, attrMap[veField], 'remove') ?? xml;
            }
            return applyScopedAttrOp(xml, /<(?:[\w.-]+:)?VisualElements\b[^>]*>/s, attrMap[veField], 'replace', value) ?? xml;
        }

        // Fallback: surgically insert new child element inside VisualElements
        const veClosePattern = /(<(?:[\w.-]+:)?VisualElements\b[^>]*?)\s*\/>/s;
        const veCloseMatch = veClosePattern.exec(appXml);
        if (veCloseMatch) {
            // Self-closing VisualElements — convert to open/close and insert child
            const absPos = appStart + veCloseMatch.index;
            const indent = detectIndent(xml, absPos);
            const childIndent = indent + '  ';
            const childXml = useDocumentUapPrefix(buildVisualChildElement(veField, value) ?? '', xml);
            const veName = /^<([^\s/>]+)/.exec(veCloseMatch[1])![1];
            if (childXml) {
                return xml.substring(0, absPos)
                    + veCloseMatch[1] + '>\n'
                    + childIndent + childXml + '\n'
                    + indent + `</${veName}>`
                    + xml.substring(absPos + veCloseMatch[0].length);
            }
        } else {
            // Non-self-closing VisualElements — insert before closing tag
            const veEndPattern = /<\/(?:[\w.-]+:)?VisualElements\s*>/s;
            const veEndMatch = veEndPattern.exec(appXml);
            if (veEndMatch) {
                const absEndPos = appStart + veEndMatch.index;
                // Try to detect child indent from an existing child element (e.g., DefaultTile)
                const existingChildPattern = /\n([ \t]+)<(?:[\w.-]+:)?(?:DefaultTile|LockScreen|SplashScreen)\b/;
                const existingChildMatch = existingChildPattern.exec(appXml);
                const veEndIndent = detectIndent(xml, absEndPos);
                const childIndent = existingChildMatch ? existingChildMatch[1] : (veEndIndent + '  ');
                const childXml = useDocumentUapPrefix(buildVisualChildElement(veField, value) ?? '', xml);
                if (childXml) {
                    // Find the start of the whitespace preceding the closing tag
                    const beforeClose = xml.substring(0, absEndPos);
                    const trailingWsMatch = /\n[ \t]*$/.exec(beforeClose);
                    const insertPos = trailingWsMatch ? absEndPos - trailingWsMatch[0].length : absEndPos;
                    return xml.substring(0, insertPos)
                        + '\n' + childIndent + childXml
                        + '\n' + veEndIndent + veEndMatch[0]
                        + xml.substring(absEndPos + veEndMatch[0].length);
                }
            }
        }

        return xml;
    }

    return xml;
}

// ─── DOM utility helpers ────────────────────────────────────────────

function getChildByLocalName(parent: Element | null, localName: string): Element | null {
    if (!parent) { return null; }
    const children = parent.childNodes;
    for (let i = 0; i < children.length; i++) {
        const child = children[i];
        if (child.nodeType === 1 && (child as Element).localName === localName) {
            return child as Element;
        }
    }
    return null;
}

function getChildrenByLocalName(parent: Element, localName: string): Element[] {
    const result: Element[] = [];
    const children = parent.childNodes;
    for (let i = 0; i < children.length; i++) {
        const child = children[i];
        if (child.nodeType === 1 && (child as Element).localName === localName) {
            result.push(child as Element);
        }
    }
    return result;
}

/** Find a child element by local name, checking across all namespaces (for uap:VisualElements, etc.). */
function findChildByLocalNameNS(parent: Element, localName: string): Element | null {
    const children = parent.childNodes;
    for (let i = 0; i < children.length; i++) {
        const child = children[i];
        if (child.nodeType === 1 && (child as Element).localName === localName) {
            return child as Element;
        }
    }
    return null;
}

function getChildTextContent(parent: Element | null, localName: string): string {
    const child = getChildByLocalName(parent, localName);
    return child?.textContent ?? '';
}

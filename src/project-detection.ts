import * as fsp from 'fs/promises';
import * as path from 'path';
import { walkDirectoryTree } from './directory-walk';
import type { Element } from '@xmldom/xmldom';
import { attributeValue, elementText, findElementsByLocalName, hasAttributeOnSelfOrAncestor, tryParseXml } from './xml-read';

/**
 * Mirrors the C# DetectedProjectType enum from WinApp.Cli.
 */
export type DetectedProjectType = 'Tauri' | 'Electron' | 'Flutter' | '.NET' | 'Rust' | 'C++';

/** Mirrors the C# DetectedProject record from WinApp.Cli. */
export interface DetectedProject {
	type: DetectedProjectType;
	directory: string;
	displayPath: string;
	projectFileName: string;
}

/**
 * Returns a display string like ".NET project (./src/MyApp/MyApp.csproj)"
 */
export function getDisplayFilePath(project: DetectedProject): string {
	return project.displayPath === '.'
		? `./${project.projectFileName}`
		: `./${project.displayPath}/${project.projectFileName}`;
}

/**
 * Returns a human-readable label like ".NET project (./src/MyApp/MyApp.csproj)"
 */
export function getProjectLabel(project: DetectedProject): string {
	return `${project.type} project (${getDisplayFilePath(project)})`;
}

/** Shared scan exclusions; build-output discovery keeps `bin` searchable. */
export const ALWAYS_SKIP_DIRS = [
	'node_modules', '.git', '.vs', '.vscode', '.idea', 'packages', '.winapp'
] as const;

/**
 * Real-path containment rejects symlink/junction escapes.
 *
 * A candidate that does not exist yet still has to be judged, so containment
 * falls back to the nearest ancestor that *does* exist: that is where a
 * reparse point could redirect the path, and resolving it keeps the check
 * meaningful without demanding the leaf be present. Only a container we
 * cannot resolve at all fails the check, because there is then nothing to
 * anchor containment to.
 */
export async function isContainedInReal(container: string, candidate: string): Promise<boolean> {
	const resolved = path.resolve(container, candidate);
	if (!isContainedIn(container, resolved)) {
		return false;
	}

	let realContainer: string;
	try {
		realContainer = await fsp.realpath(container);
	} catch {
		// Without a resolvable container there is no boundary to enforce.
		return false;
	}

	const realResolved = await realpathNearestAncestor(resolved);
	if (realResolved === undefined) {
		return false;
	}

	return isContainedIn(realContainer, realResolved);
}

/**
 * Resolves the deepest existing ancestor of `target` and re-appends the
 * missing tail, so a path under a symlinked parent still resolves through it.
 */
async function realpathNearestAncestor(target: string): Promise<string | undefined> {
	let current = target;
	const missing: string[] = [];

	for (;;) {
		try {
			return path.join(await fsp.realpath(current), ...missing.reverse());
		} catch {
			const parent = path.dirname(current);
			if (parent === current) {
				// Reached the filesystem root without resolving anything.
				return undefined;
			}
			missing.push(path.basename(current));
			current = parent;
		}
	}
}

/** True when `candidate` is inside `container` (or is `container` itself). */
export function isContainedIn(container: string, candidate: string): boolean {
	const relative = path.relative(path.resolve(container), path.resolve(candidate));
	if (relative === '' ) { return true; }
	// Compare whole segments: a sibling named `..generated` is contained, while
	// `..` and `../x` are not.
	const escapes = relative === '..' || relative.startsWith(`..${path.sep}`);
	return !escapes && !path.isAbsolute(relative);
}

/** Directories excluded from project-file discovery, by BFS and by glob. */
export const PROJECT_SCAN_SKIP_DIRS = new Set<string>([
	...ALWAYS_SKIP_DIRS,
	// Build inputs/outputs and language caches: a project file found under
	// these is a copy, not a source.
	'bin', 'obj', 'debug', 'release', 'dist', 'build', 'out', 'target',
	'artifacts', 'testresults', 'appx', '__pycache__',
	'.gradle', '.dart_tool', '.pub-cache', '.nuget', '.cargo'
]);

/** Mirrors ProjectDetectionService.DetectProject from WinApp.Cli. */
export async function detectProjectAt(directory: string, searchRoot: string): Promise<DetectedProject | undefined> {
	const displayPath = getRelativeDisplayPath(directory, searchRoot);

	// Tauri: check immediate subdirectories for tauri.conf.json
	const tauriConf = await findTauriConfFile(directory);
	if (tauriConf) {
		return { type: 'Tauri', directory, displayPath, projectFileName: tauriConf };
	}

	// Electron: package.json with electron dependency
	if (await isElectronProject(directory)) {
		return { type: 'Electron', directory, displayPath, projectFileName: 'package.json' };
	}

	// Flutter: pubspec.yaml
	if (await fileExists(path.join(directory, 'pubspec.yaml'))) {
		return { type: 'Flutter', directory, displayPath, projectFileName: 'pubspec.yaml' };
	}

	// .NET: *.csproj (only executable, non-test projects)
	const csprojName = await findExecutableCsproj(directory);
	if (csprojName) {
		return { type: '.NET', directory, displayPath, projectFileName: csprojName };
	}

	// Rust: Cargo.toml
	if (await fileExists(path.join(directory, 'Cargo.toml'))) {
		return { type: 'Rust', directory, displayPath, projectFileName: 'Cargo.toml' };
	}

	// C++: CMakeLists.txt
	if (await fileExists(path.join(directory, 'CMakeLists.txt'))) {
		return { type: 'C++', directory, displayPath, projectFileName: 'CMakeLists.txt' };
	}

	return undefined;
}

/** Breadth-first project detection with periodic yielding for UI responsiveness. */
export async function detectProjects(root: string, maxProjects: number = 10): Promise<DetectedProject[]> {
	const results: DetectedProject[] = [];

	await walkDirectoryTree(root, async (current) => {
		const detected = await detectProjectAt(current, root);
		if (!detected) {
			return 'descend';
		}

		results.push(detected);
		// Don't recurse into detected project directories.
		return results.length >= maxProjects ? 'stop' : 'skip';
	}, { skipDirs: PROJECT_SCAN_SKIP_DIRS });

	return results;
}

/** Directories to exclude from build-output scanning. */
export const BUILD_OUTPUT_SKIP_DIRS = new Set<string>([
	...ALWAYS_SKIP_DIRS,
	// `bin`, the configuration folders under it, and `artifacts` (the .NET 8+
	// artifacts output layout) are deliberately absent: build-output discovery
	// is looking for exactly what lives there.
	'appx', 'obj'
]);

/**
 * Maximum depth (in path segments relative to root) for build-output results.
 */
export const BUILD_OUTPUT_MAX_DEPTH = 8;

/**
 * Maximum number of executable matches to consider before stopping.
 */
export const BUILD_OUTPUT_MAX_RESULTS = 10;

/** Deduplicates executable parent folders and enforces `maxDepth`. */
export function deduplicateBuildOutputFolders(
	filePaths: string[],
	workspacePath: string,
	maxDepth: number = BUILD_OUTPUT_MAX_DEPTH
): string[] {
	const folderSet = new Set<string>();
	for (const filePath of filePaths) {
		const folderPath = path.dirname(filePath);
		const relativeFolder = path.relative(workspacePath, folderPath);
		if (relativeFolder !== '' && relativeFolder.split(path.sep).length > maxDepth) {
			continue;
		}
		folderSet.add(folderPath);
	}

	return [...folderSet].sort((left, right) =>
		path.relative(workspacePath, left).localeCompare(path.relative(workspacePath, right))
	);
}

/**
 * Project-mode builds can leave an inner `publish` directory containing the
 * executable but not the generated package manifest. That directory can run,
 * but it is not a complete package layout and `winapp pack` rejects it.
 *
 * Keep other folder names eligible because non-.NET apps may use arbitrary
 * output conventions and can resolve their manifest from the command cwd.
 */
export function isPackableDiscoveredOutput(
	folderPath: string,
	fileNames: readonly string[]
): boolean {
	if (path.basename(folderPath).toLowerCase() !== 'publish') {
		return true;
	}

	const normalizedNames = fileNames.map(name => name.toLowerCase());
	return normalizedNames.includes('appxmanifest.xml')
		|| normalizedNames.includes('package.appxmanifest');
}

/**
 * VS Code-compatible glob exclude pattern for build-output scanning.
 */
export const BUILD_OUTPUT_EXCLUDE_GLOB = `{${[...BUILD_OUTPUT_SKIP_DIRS].map(d => `**/${d}/**`).join(',')}}`;

async function fileExists(filePath: string): Promise<boolean> {
	try {
		await fsp.access(filePath);
		return true;
	} catch {
		return false;
	}
}

function getRelativeDisplayPath(directory: string, searchRoot: string): string {
	const relative = path.relative(searchRoot, directory);
	if (!relative || relative === '.') {
		return '.';
	}
	return relative.replace(/\\/g, '/');
}

async function findTauriConfFile(directory: string): Promise<string | undefined> {
	try {
		const entries = await fsp.readdir(directory, { withFileTypes: true });
		for (const entry of entries) {
			if (!entry.isDirectory()) { continue; }
			if (entry.name.startsWith('.')) { continue; }
			const subDir = path.join(directory, entry.name);
			try {
				const stat = await fsp.lstat(subDir);
				if (stat.isSymbolicLink()) { continue; }
			} catch {
				continue;
			}
			if (await fileExists(path.join(subDir, 'tauri.conf.json'))) {
				return `${entry.name}/tauri.conf.json`;
			}
		}
	} catch {
		// Skip if we can't read
	}
	return undefined;
}

async function isElectronProject(directory: string): Promise<boolean> {
	const packageJsonPath = path.join(directory, 'package.json');
	if (!await fileExists(packageJsonPath)) { return false; }
	try {
		const content = await fsp.readFile(packageJsonPath, 'utf-8');
		const pkg = JSON.parse(content);
		const deps = { ...pkg.dependencies, ...pkg.devDependencies };
		return 'electron' in deps;
	} catch {
		return false;
	}
}

async function findExecutableCsproj(directory: string): Promise<string | undefined> {
	try {
		const entries = await fsp.readdir(directory);
		for (const entry of entries) {
			if (!entry.endsWith('.csproj')) { continue; }
			const filePath = path.join(directory, entry);
			try {
				const content = await fsp.readFile(filePath, 'utf-8');
				if (isExecutableCsproj(content)) {
					return entry;
				}
			} catch {
				continue;
			}
		}
	} catch {
		// Skip if we can't read
	}
	return undefined;
}

/** `unknown` stays visible because only the CLI can fully evaluate MSBuild. */
export type ProjectRunnability = 'app' | 'test' | 'library' | 'unknown';

/**
 * Package id prefixes that mark a test project, mirroring the CLI's
 * `TestPackagePrefixes` in `ProjectDetectionService`. Matching the CLI matters
 * because it is the component that ultimately refuses to run these.
 */
const TEST_PACKAGE_PREFIXES = [
	'microsoft.net.test.sdk',
	'microsoft.testplatform.testhost',
	'mstest',
	'xunit',
	'nunit'
];

/** The MSBuild project SDK used by `dotnet new mstest` since MSTest 3.3. */
const TEST_PROJECT_SDK_PREFIX = 'mstest.sdk';

function isKnownTestPackage(packageId: string | undefined): boolean {
	const id = packageId?.trim().toLowerCase();
	return id !== undefined && TEST_PACKAGE_PREFIXES.some(prefix => id.startsWith(prefix));
}

/**
 * True when the project carries an *unconditional* test marker: the VS
 * `TestContainer` capability or a test-framework package reference. Conditional
 * markers are ignored because only MSBuild can tell whether they are active,
 * and assuming they are would hide a real app from the run picker.
 */
function hasInlineTestMarkers(doc: ReturnType<typeof tryParseXml>): boolean {
	if (!doc) {
		return false;
	}

	const unconditional = (elements: ReturnType<typeof findElementsByLocalName>) =>
		elements.filter(element => !hasAttributeOnSelfOrAncestor(element, 'Condition'));

	for (const element of unconditional(findElementsByLocalName(doc, 'ProjectCapability'))) {
		if (attributeValue(element, 'Include')?.trim().toLowerCase() === 'testcontainer') {
			return true;
		}
	}

	for (const element of unconditional(findElementsByLocalName(doc, 'PackageReference'))) {
		// `Update` carries the id just as `Include` does when the reference
		// comes from central package management.
		const id = attributeValue(element, 'Include') ?? attributeValue(element, 'Update');
		if (isKnownTestPackage(id)) {
			return true;
		}
	}

	return false;
}

type XmlDoc = NonNullable<ReturnType<typeof tryParseXml>>;

/** True inside a `<Target>`, which only runs at build time, not evaluation. */
function isInsideTarget(element: Element): boolean {
	for (let node = element.parentNode; node && node.nodeType === 1; node = node.parentNode) {
		if (((node as Element).localName || node.nodeName).toLowerCase() === 'target') {
			return true;
		}
	}
	return false;
}

/** Evaluation-time declarations of `name`, in document order. */
function findProperties(doc: XmlDoc, name: string): Element[] {
	return findElementsByLocalName(doc, name).filter(element => !isInsideTarget(element));
}

function outputTypeRunnability(element: Element): ProjectRunnability {
	const outputType = elementText(element).toLowerCase();
	if (outputType === 'exe' || outputType === 'winexe') {
		return 'app';
	}
	return outputType === 'library' ? 'library' : 'unknown';
}

/** Effective OutputType of one file; `undefined` when none is declared. */
function classifyDeclaredOutputType(doc: XmlDoc): ProjectRunnability | undefined {
	const outputTypes = findProperties(doc, 'OutputType');
	if (outputTypes.length === 0) {
		return undefined;
	}

	// Last declaration wins in MSBuild. A conditional last one may override an
	// earlier Library default, so leave it to the CLI; an Exe default stays an app.
	const last = outputTypes[outputTypes.length - 1];
	if (hasAttributeOnSelfOrAncestor(last, 'Condition')) {
		const unconditional = outputTypes.filter(element => !hasAttributeOnSelfOrAncestor(element, 'Condition'));
		const fallback = unconditional[unconditional.length - 1];
		return fallback && outputTypeRunnability(fallback) === 'app' ? 'app' : 'unknown';
	}
	return outputTypeRunnability(last);
}

/** Unconditional `IsTestProject` value, or `undefined` when not declared. */
function declaredIsTestProject(doc: XmlDoc): boolean | undefined {
	const values = findProperties(doc, 'IsTestProject')
		.filter(element => !hasAttributeOnSelfOrAncestor(element, 'Condition'));
	const last = values[values.length - 1];
	return last ? elementText(last).toLowerCase() === 'true' : undefined;
}

function isTestDocument(doc: XmlDoc): boolean {
	for (const element of findElementsByLocalName(doc, 'IsTestProject')) {
		if (elementText(element).toLowerCase() === 'true') {
			return true;
		}
	}

	// `dotnet new mstest` now emits `<Project Sdk="MSTest.Sdk/3.x">` with no
	// package references at all, so the SDK attribute is the only inline
	// signal that the project is a test project.
	for (const element of findElementsByLocalName(doc, 'Project')) {
		if (attributeValue(element, 'Sdk')?.trim().toLowerCase().startsWith(TEST_PROJECT_SDK_PREFIX)) {
			return true;
		}
	}

	return hasInlineTestMarkers(doc);
}

/** Classifies project content; `undefined` means no OutputType is declared. */
function classifyProjectContent(content: string): ProjectRunnability | undefined {
	const doc = tryParseXml(content);
	if (!doc) {
		// Malformed or half-written. Falling back to `unknown` keeps the
		// project visible, which is the safe direction for this heuristic.
		return 'unknown';
	}
	return isTestDocument(doc) ? 'test' : classifyDeclaredOutputType(doc);
}

/** Only explicit `test`/`library` markers demote; pending microsoft/winappCli#957. */
export function classifyProjectRunnability(content: string): ProjectRunnability {
	// No OutputType means not runnable, matching the CLI's `ClassifyRunnableStatic`,
	// so `dotnet new classlib` is never offered or auto-run. Use
	// `readProjectRunnability` to also honour Directory.Build files.
	return classifyProjectContent(content) ?? 'library';
}

/** Matches the `GetPathOfFileAbove` import that chains to a parent Directory.Build file. */
function importsParentFile(doc: XmlDoc, fileName: string): boolean {
	const needle = fileName.toLowerCase();
	return findElementsByLocalName(doc, 'Import').some(element => {
		const project = attributeValue(element, 'Project')?.toLowerCase() ?? '';
		return project.includes('getpathoffileabove') && project.includes(needle);
	});
}

/**
 * Parses the `fileName` (Directory.Build.props/.targets) MSBuild auto-imports
 * for `projectDir`, nearest first, following parent chains. Unparseable files
 * are `undefined` entries.
 */
async function readInheritedDocuments(projectDir: string, fileName: string): Promise<(XmlDoc | undefined)[]> {
	const docs: (XmlDoc | undefined)[] = [];
	let dir = path.resolve(projectDir);
	for (;;) {
		let content: string | undefined;
		try {
			content = await fsp.readFile(path.join(dir, fileName), 'utf-8');
		} catch {
			content = undefined;
		}

		if (content !== undefined) {
			const doc = tryParseXml(content);
			docs.push(doc);
			// MSBuild imports only the nearest file unless it chains upward itself.
			if (!doc || !importsParentFile(doc, fileName)) {
				return docs;
			}
		}

		const parent = path.dirname(dir);
		if (parent === dir) {
			return docs;
		}
		dir = parent;
	}
}

/** The nearest inherited OutputType; an unparseable file makes it `unknown`. */
function inheritedOutputType(docs: readonly (XmlDoc | undefined)[]): ProjectRunnability | undefined {
	for (const doc of docs) {
		const declared = doc ? classifyDeclaredOutputType(doc) : 'unknown';
		if (declared !== undefined) {
			return declared;
		}
	}
	return undefined;
}

/** False when the project or its props opt out of, or redirect, Directory.Build.targets. */
function importsDefaultTargets(docs: readonly XmlDoc[]): boolean {
	return docs.every(doc =>
		findProperties(doc, 'DirectoryBuildTargetsPath').length === 0
		&& findProperties(doc, 'ImportDirectoryBuildTargets').every(element =>
			!hasAttributeOnSelfOrAncestor(element, 'Condition') && elementText(element).toLowerCase() === 'true'));
}

/** Unreadable project files are `unknown` so I/O hiccups never hide them. */
export async function readProjectRunnability(projectPath: string): Promise<ProjectRunnability> {
	let content: string;
	try {
		content = await fsp.readFile(projectPath, 'utf-8');
	} catch {
		return 'unknown';
	}

	const declared = classifyProjectContent(content);
	if (declared === 'test') {
		return declared;
	}

	const projectDir = path.dirname(projectPath);
	const props = await readInheritedDocuments(projectDir, 'Directory.Build.props');
	const projectDoc = tryParseXml(content);
	const parsedProps = props.filter((doc): doc is XmlDoc => doc !== undefined);
	const targets = importsDefaultTargets(projectDoc ? [projectDoc, ...parsedProps] : parsedProps)
		? await readInheritedDocuments(projectDir, 'Directory.Build.targets')
		: [];

	// Shared test settings (a tests/Directory.Build.props) make every project
	// under them a test project unless the project explicitly opts back out.
	const inherited = [...props, ...targets].filter((doc): doc is XmlDoc => doc !== undefined);
	const optsOut = projectDoc ? declaredIsTestProject(projectDoc) === false : false;
	if (!optsOut && inherited.some(doc => declaredIsTestProject(doc) === true || hasInlineTestMarkers(doc))) {
		return 'test';
	}

	// MSBuild order: Directory.Build.props, then the project body, then
	// Directory.Build.targets, so later declarations win.
	return inheritedOutputType(targets)
		?? declared
		?? inheritedOutputType(props)
		?? 'library';
}

/** True when a project should be offered as a run target. */
export function isOfferableProject(runnability: ProjectRunnability): boolean {
	return runnability === 'app' || runnability === 'unknown';
}

/** Strict wrapper: `unknown` is not an app here; offerable projects may include it. */
function isExecutableCsproj(content: string): boolean {
	return classifyProjectRunnability(content) === 'app';
}

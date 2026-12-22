#!/usr/bin/env node
// Compares a WinApp CLI `--cli-schema` dump with the reviewed surface in cli-surface.json and
// reports new commands and flags, plus used ones that disappeared. See cli-surface.json.
// Usage: node scripts/cli-surface.mjs <check|update|publish> [--schema file] [--report file] [--dry-run]

import { execFileSync } from 'node:child_process';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
export const baselinePath = join(root, 'cli-surface.json');
export const issueLabel = 'cli-surface';

const COMMAND_TOKEN = /^[a-z0-9][a-z0-9-]*$/i;
const OPTION_NAME = /^-{1,2}[a-z0-9][a-z0-9-]*$/i;

/** Flattens a schema into `path -> { aliases, items }`; items are flags and `<argument>` names. */
export function flattenSchema(schema) {
	const commands = new Map();
	const walk = (node, path) => {
		for (const [name, child] of Object.entries(node.subcommands ?? {})) {
			if (child.hidden) { continue; }
			if (!COMMAND_TOKEN.test(name)) { throw new Error(`Unexpected command name: ${name}`); }
			const childPath = path ? `${path} ${name}` : name;
			const items = new Map();
			for (const [option, spec] of Object.entries(child.options ?? {})) {
				if (spec.hidden) { continue; }
				if (!OPTION_NAME.test(option)) { throw new Error(`Unexpected option name: ${option}`); }
				items.set(option, spec.description ?? '');
			}
			for (const [argument, spec] of Object.entries(child.arguments ?? {})) {
				if (spec.hidden) { continue; }
				if (!COMMAND_TOKEN.test(argument)) { throw new Error(`Unexpected argument name: ${argument}`); }
				items.set(`<${argument}>`, spec.description ?? '');
			}
			const aliases = [child.aliases ?? []].flat();
			commands.set(childPath, { aliases, description: child.description ?? '', items });
			walk(child, childPath);
		}
	};
	walk(schema, '');
	return commands;
}

function nearestEntry(baseline, path) {
	const tokens = path.split(' ');
	for (let i = tokens.length; i > 0; i--) {
		const key = tokens.slice(0, i).join(' ');
		if (baseline.commands[key]) { return { key, entry: baseline.commands[key] }; }
	}
	return undefined;
}

/**
 * Diffs a flattened CLI surface against the baseline. Findings are grouped under the nearest
 * baseline command with an `issue`, otherwise under their top-level command.
 */
export function diffSurface(baseline, cli) {
	const common = new Set(baseline.commonOptions ?? []);
	const groups = new Map();
	const removed = [];
	const group = (path) => {
		const tokens = path.split(' ');
		let key = tokens[0];
		for (let i = tokens.length; i > 0; i--) {
			const candidate = tokens.slice(0, i).join(' ');
			if (baseline.commands[candidate]?.issue) { key = candidate; break; }
		}
		if (!groups.has(key)) {
			groups.set(key, { command: key, issue: baseline.commands[key]?.issue ?? null, added: [], breaking: [] });
		}
		return groups.get(key);
	};

	for (const [path, command] of cli) {
		const nearest = nearestEntry(baseline, path);
		if (nearest?.key === path && nearest.entry.status === 'used') {
			const known = nearest.entry.options ?? {};
			for (const [item, description] of command.items) {
				if (!(item in known) && !common.has(item)) {
					group(path).added.push({ kind: item.startsWith('<') ? 'argument' : 'option', path, name: item, description });
				}
			}
			continue;
		}
		if (nearest?.entry.status === 'skip') { continue; }
		// Report only the topmost new command; its subcommands are summarized with it.
		const parent = path.split(' ').slice(0, -1).join(' ');
		if (parent && cli.has(parent) && nearestEntry(baseline, parent)?.key !== parent) { continue; }
		const subcommands = [...cli.keys()].filter(key => key.startsWith(`${path} `)).length;
		group(path).added.push({ kind: 'command', path, name: path, description: command.description, subcommands });
	}

	for (const [path, entry] of Object.entries(baseline.commands)) {
		const command = cli.get(path);
		if (!command) {
			if (entry.status === 'used') {
				group(path).breaking.push({ kind: 'command', path, name: path, problem: 'removed' });
			} else {
				removed.push(path);
			}
			continue;
		}
		if (entry.invokedAs && entry.invokedAs !== path.split(' ').pop() && !command.aliases.includes(entry.invokedAs)) {
			group(path).breaking.push({ kind: 'alias', path, name: entry.invokedAs, problem: 'removed' });
		}
		for (const [item, status] of Object.entries(entry.options ?? {})) {
			if (command.items.has(item)) { continue; }
			if (status === 'used') {
				group(path).breaking.push({ kind: item.startsWith('<') ? 'argument' : 'option', path, name: item, problem: 'removed' });
			} else {
				removed.push(`${path} ${item}`);
			}
		}
	}

	const changed = [...groups.values()].filter(g => g.added.length || g.breaking.length);
	return { groups: changed.sort((a, b) => a.command.localeCompare(b.command)), removed };
}

/** Marks everything in the CLI as reviewed. Throws while a used item is missing. */
export function updateBaseline(baseline, cli, cliVersion) {
	const { groups } = diffSurface(baseline, cli);
	const breaking = groups.flatMap(g => g.breaking);
	if (breaking.length) {
		throw new Error(`The extension uses items the CLI removed: ${breaking.map(b => `${b.path} ${b.kind === 'command' ? '' : b.name}`.trim()).join(', ')}. Stop using them in src/, then mark them "unused" (or remove the command entry or its "invokedAs") in cli-surface.json and run update again.`);
	}
	const common = new Set(baseline.commonOptions ?? []);
	const commands = {};
	for (const [path, entry] of Object.entries(baseline.commands)) {
		const command = cli.get(path);
		if (!command) { continue; }
		if (entry.status !== 'used') { commands[path] = entry; continue; }
		const options = {};
		for (const item of [...command.items.keys()].sort()) {
			if (!common.has(item)) { options[item] = entry.options?.[item] ?? 'unused'; }
		}
		commands[path] = { ...entry, options };
	}
	for (const added of groups.flatMap(g => g.added).filter(a => a.kind === 'command')) {
		commands[added.path] = { status: 'skip', note: `New in ${cliVersion}; not exposed yet.` };
	}
	const sorted = Object.fromEntries(Object.keys(commands).sort().map(key => [key, commands[key]]));
	return { ...baseline, cliVersion, commands: sorted };
}

function plain(text, max = 200) {
	const flat = String(text).replace(/\s+/g, ' ').replace(/[<>`|[\]]/g, '').replace(/[@#](?=\w)/g, '$&\u200b').replace(/:\/\//g, ':/\u200b/').trim();
	return flat.length > max ? `${flat.slice(0, max - 3)}...` : flat;
}

export function marker(command) {
	return `<!-- cli-surface:${command} -->`;
}

/** Markdown for one command group. Names were validated in flattenSchema; descriptions are flattened. */
export function renderGroup(group, cliVersion, baselineVersion) {
	const lines = [
		`WinApp CLI \`${cliVersion}\` changes \`winapp ${group.command}\` compared with the surface the extension last reviewed (\`${baselineVersion}\` in \`cli-surface.json\`).`,
		''
	];
	if (group.breaking.length) {
		lines.push('### Removed, but the extension uses it', '');
		for (const item of group.breaking) {
			lines.push(item.kind === 'command' ? `- \`winapp ${item.path}\`` : `- \`winapp ${item.path}\` ${item.kind} \`${item.name}\``);
		}
		lines.push('');
	}
	if (group.added.length) {
		lines.push('### New in the CLI', '');
		for (const item of group.added) {
			if (item.kind === 'command') {
				const subs = item.subcommands ? ` (${item.subcommands} subcommands)` : '';
				lines.push(`- Command \`winapp ${item.path}\`${subs}: ${plain(item.description)}`);
			} else {
				lines.push(`- \`winapp ${item.path}\` ${item.kind} \`${item.name}\`: ${plain(item.description)}`);
			}
		}
		lines.push('');
	}
	lines.push(
		'Decide which of these the extension should expose. Close this issue if none are worth it; it reopens only if this list changes. To mark them reviewed, run `npm run cli-surface -- update` with this CLI in `bin/`.',
		'',
		marker(group.command)
	);
	return lines.join('\n');
}

function gh(args, input) {
	return execFileSync('gh', args, { encoding: 'utf8', input, stdio: ['pipe', 'pipe', 'inherit'] });
}

/** Opens, updates, or comments on one issue per changed command group. */
export function publish(report, { dryRun = false, run = gh } = {}) {
	const actions = [];
	const act = (description, args, input) => {
		actions.push(description);
		if (!dryRun) { run(args, input); }
	};
	if (!report.groups.length) { return actions; }
	if (!dryRun) {
		try {
			run(['label', 'create', issueLabel, '--color', '5319e7', '--description', 'WinApp CLI surface the extension has not reviewed']);
		} catch { /* the label already exists */ }
	}
	// Closed issues count too, so closing one as "won't expose" is not undone every week.
	const known = JSON.parse(run(['issue', 'list', '--state', 'all', '--label', issueLabel, '--limit', '200', '--json', 'number,state,body']))
		.sort((a, b) => (a.state === 'OPEN' ? 0 : 1) - (b.state === 'OPEN' ? 0 : 1));
	for (const group of report.groups) {
		const body = renderGroup(group, report.cliVersion, report.baselineVersion);
		const versionMarker = `<!-- cli-surface:${group.command}:${report.cliVersion} -->`;
		const breaking = group.breaking.length > 0;
		const bugLabel = breaking ? ['--add-label', 'bug'] : [];
		if (group.issue) {
			const tracked = JSON.parse(run(['issue', 'view', String(group.issue), '--json', 'state,comments']));
			if (tracked.state === 'OPEN') {
				if (!tracked.comments.some(c => c.body.includes(versionMarker))) {
					act(`comment on #${group.issue} for ${group.command}`, ['issue', 'comment', String(group.issue), '--body-file', '-'], `${body}\n${versionMarker}`);
					if (breaking) { act(`label #${group.issue} bug`, ['issue', 'edit', String(group.issue), ...bugLabel]); }
				}
				continue;
			}
		}
		const title = breaking
			? `WinApp CLI ${report.cliVersion} removes winapp ${group.command} surface the extension uses`
			: `WinApp CLI ${report.cliVersion}: new winapp ${group.command} surface to review`;
		const existing = known.find(issue => issue.body.includes(marker(group.command)));
		if (existing) {
			const number = String(existing.number);
			if (existing.state !== 'OPEN') {
				if (sameItems(existing.body, body)) { continue; }
				act(`reopen #${number} for ${group.command}`, ['issue', 'reopen', number]);
			}
			if (existing.body !== body) {
				// A body edit sends no notification, so a new removal also retitles and labels the issue.
				const retitle = breaking && !sameItems(existing.body, body) ? ['--title', title, ...bugLabel] : [];
				act(`update #${number} for ${group.command}`, ['issue', 'edit', number, ...retitle, '--body-file', '-'], body);
			}
			continue;
		}
		const labels = [issueLabel, breaking ? 'bug' : 'enhancement'].join(',');
		act(`open issue for ${group.command}`, ['issue', 'create', '--title', title, '--label', labels, '--body-file', '-'], body);
	}
	return actions;
}

/** Compares issue bodies without the first line, which only names the CLI versions. */
function sameItems(a, b) {
	const items = (text) => text.replace(/\r\n/g, '\n').split('\n').slice(1).join('\n').trim();
	return items(a) === items(b);
}

function readSchema(file) {
	if (file) { return JSON.parse(readFileSync(file, 'utf8')); }
	const cli = ['win-x64', 'win-arm64'].map(arch => join(root, 'bin', arch, 'winapp.exe')).find(existsSync);
	if (!cli) { throw new Error('No --schema file and no bin/*/winapp.exe. Run "npm run download-cli" first.'); }
	return JSON.parse(execFileSync(cli, ['--cli-schema'], { encoding: 'utf8', maxBuffer: 16 * 1024 * 1024 }));
}

function cliTag(schema) {
	const version = String(schema.version ?? '').replace(/\+.*$/, '');
	if (!/^\d+\.\d+\.\d+(-[0-9a-z.-]+)?$/i.test(version)) { throw new Error(`Unexpected CLI version: ${version}`); }
	return `v${version}`;
}

function main(argv) {
	const [mode, ...rest] = argv;
	const flag = (name) => {
		const i = rest.indexOf(name);
		return i >= 0 ? rest[i + 1] : undefined;
	};
	const baseline = JSON.parse(readFileSync(baselinePath, 'utf8'));

	if (mode === 'publish') {
		const report = JSON.parse(readFileSync(flag('--report') ?? 'cli-surface-report.json', 'utf8'));
		for (const action of publish(report, { dryRun: rest.includes('--dry-run') })) { console.log(action); }
		return;
	}

	const schema = readSchema(flag('--schema'));
	const cliVersion = cliTag(schema);
	const cli = flattenSchema(schema);

	if (mode === 'update') {
		writeFileSync(baselinePath, `${JSON.stringify(updateBaseline(baseline, cli, cliVersion), null, '\t')}\n`);
		console.log(`cli-surface.json now reflects winapp ${cliVersion}.`);
		return;
	}
	if (mode !== 'check') { throw new Error('Usage: cli-surface.mjs <check|update|publish> [--schema file] [--report file] [--dry-run]'); }

	const report = { cliVersion, baselineVersion: baseline.cliVersion, ...diffSurface(baseline, cli) };
	const reportFile = flag('--report');
	if (reportFile) { writeFileSync(reportFile, `${JSON.stringify(report, null, 2)}\n`); }
	if (!report.groups.length) {
		console.log(`winapp ${cliVersion} matches the reviewed surface.`);
	}
	for (const group of report.groups) {
		console.log(`\n${renderGroup(group, cliVersion, baseline.cliVersion)}`);
	}
	if (report.removed.length) { console.log(`\nRemoved, unused by the extension: ${report.removed.join(', ')}`); }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
	try {
		main(process.argv.slice(2));
	} catch (error) {
		console.error(error.message);
		process.exitCode = 1;
	}
}

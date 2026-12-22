import { describe, it } from 'node:test';
import assert from 'node:assert';
import * as path from 'path';
import * as fs from 'fs';
import * as os from 'os';
import {
	ALWAYS_SKIP_DIRS,
	BUILD_OUTPUT_SKIP_DIRS,
	classifyProjectRunnability,
	isOfferableProject,
	PROJECT_SCAN_SKIP_DIRS,
	readProjectRunnability
} from '../project-detection';

function csproj(body: string): string {
	return `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>${body}</PropertyGroup></Project>`;
}

describe('classifyProjectRunnability', () => {
	it('classifies WinExe and Exe as runnable apps', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<OutputType>WinExe</OutputType>')), 'app');
		assert.strictEqual(classifyProjectRunnability(csproj('<OutputType>Exe</OutputType>')), 'app');
	});

	it('is case and whitespace insensitive', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<outputtype>  winexe  </outputtype>')), 'app');
	});

	it('classifies an explicit Library output as a library', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<OutputType>Library</OutputType>')), 'library');
	});

	it('classifies IsTestProject as a test project', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<IsTestProject>true</IsTestProject>')), 'test');
	});

	it('classifies a Microsoft.NET.Test.Sdk reference as a test project even without IsTestProject', () => {
		const content = '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>'
			+ '<PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.11.1" />'
			+ '</ItemGroup></Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'test');
	});

	it('treats a test project as a test project even when it declares an executable output', () => {
		const content = csproj('<OutputType>Exe</OutputType><IsTestProject>true</IsTestProject>');
		assert.strictEqual(classifyProjectRunnability(content), 'test');
	});

	// `ClassifyRunnableStatic` in the CLI requires Exe/WinExe, so a project
	// whose OutputType is absent is not something the CLI will run from a
	// directory scan either. Calling it `unknown` here put `dotnet new
	// classlib` in the picker — and auto-ran it when it was the only
	// candidate. Browse still reaches a project that gets its OutputType from
	// an import.
	it('reports library when no OutputType is declared at all', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<TargetFramework>net8.0</TargetFramework>')), 'library');
	});

	it('reports unknown for an unrecognised OutputType', () => {
		assert.strictEqual(classifyProjectRunnability(csproj('<OutputType>Module</OutputType>')), 'unknown');
	});

	// Each of these passed the old regex scan, which could not tell markup
	// from text. Every fixture declares a real Exe output, so reading the
	// commented-out or prose markup would flip the result away from 'app'.
	it('ignores a commented-out Library output', () => {
		const content = csproj('<OutputType>Exe</OutputType><!-- <OutputType>Library</OutputType> -->');
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('ignores a commented-out IsTestProject marker', () => {
		const content = csproj('<OutputType>Exe</OutputType><!-- <IsTestProject>true</IsTestProject> -->');
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('ignores an OutputType mentioned only in documentation text', () => {
		const content = csproj('<OutputType>Exe</OutputType><Description>Set &lt;OutputType&gt;Library&lt;/OutputType&gt; to build a DLL.</Description>');
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	// A conditioned OutputType is the "cannot tell without MSBuild" case, so
	// it must stay visible rather than being read as unconditional. It is also
	// why an absent OutputType and an inactive one are not the same thing.
	it('does not read a conditioned OutputType as the effective value', () => {
		const content = csproj('<OutputType Condition="\'$(Configuration)\'==\'Debug\'">Library</OutputType>');
		assert.strictEqual(classifyProjectRunnability(content), 'unknown');
	});

	it('reports unknown when a conditional OutputType follows an unconditional default', () => {
		const content = csproj('<OutputType>Library</OutputType>'
			+ '<OutputType Condition="\'$(MSBuildProjectName)\'==\'App\'">WinExe</OutputType>');
		assert.strictEqual(classifyProjectRunnability(content), 'unknown');
	});

	// A Release-only Library must not cost a WinExe project its app status.
	it('keeps an executable default when a later OutputType is conditional', () => {
		const content = csproj('<OutputType>WinExe</OutputType>'
			+ '<OutputType Condition="\'$(Configuration)\'==\'Release\'">Library</OutputType>');
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('ignores an OutputType assigned inside a build target', () => {
		const content = '<Project Sdk="Microsoft.NET.Sdk">'
			+ '<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>'
			+ '<Target Name="Pack"><PropertyGroup><OutputType>Library</OutputType></PropertyGroup></Target>'
			+ '</Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('takes the last unconditional OutputType, as MSBuild does', () => {
		const content = '<Project Sdk="Microsoft.NET.Sdk">'
			+ '<PropertyGroup><OutputType>Library</OutputType></PropertyGroup>'
			+ '<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>'
			+ '</Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('classifies the MSTest project SDK as a test project', () => {
		// `dotnet new mstest` emits this and no package references at all.
		assert.strictEqual(classifyProjectRunnability('<Project Sdk="MSTest.Sdk/3.6.4"></Project>'), 'test');
	});

	it('classifies the TestContainer project capability as a test project', () => {
		const content = '<Project Sdk="Microsoft.NET.Sdk">'
			+ '<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>'
			+ '<ItemGroup><ProjectCapability Include="TestContainer" /></ItemGroup>'
			+ '</Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'test');
	});

	it('classifies xunit, nunit and mstest package references as test projects', () => {
		for (const id of ['xunit.v3', 'NUnit', 'MSTest.TestFramework', 'Microsoft.TestPlatform.TestHost']) {
			const content = '<Project Sdk="Microsoft.NET.Sdk">'
				+ '<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>'
				+ `<ItemGroup><PackageReference Include="${id}" Version="1.0.0" /></ItemGroup>`
				+ '</Project>';
			assert.strictEqual(classifyProjectRunnability(content), 'test', id);
		}
	});

	it('ignores a conditioned test package reference', () => {
		// Only MSBuild knows whether the condition is active, and assuming it
		// is would drop a real app from the picker.
		const content = '<Project Sdk="Microsoft.NET.Sdk">'
			+ '<PropertyGroup><OutputType>WinExe</OutputType></PropertyGroup>'
			+ '<ItemGroup Condition="\'$(Configuration)\'==\'Debug\'">'
			+ '<PackageReference Include="xunit" Version="2.9.0" /></ItemGroup>'
			+ '</Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'app');
	});

	it('accepts a single-quoted Include on the test SDK reference', () => {
		const content = "<Project Sdk='Microsoft.NET.Sdk'><ItemGroup>"
			+ "<PackageReference Include='Microsoft.NET.Test.Sdk' Version='17.11.1' />"
			+ '</ItemGroup></Project>';
		assert.strictEqual(classifyProjectRunnability(content), 'test');
	});

	it('reports unknown for malformed XML rather than hiding the project', () => {
		assert.strictEqual(classifyProjectRunnability('<Project><OutputType>Library'), 'unknown');
	});
});

describe('isOfferableProject', () => {
	it('offers apps and unknowns', () => {
		assert.strictEqual(isOfferableProject('app'), true);
		assert.strictEqual(isOfferableProject('unknown'), true);
	});

	it('hides libraries and test projects', () => {
		assert.strictEqual(isOfferableProject('library'), false);
		assert.strictEqual(isOfferableProject('test'), false);
	});
});

describe('readProjectRunnability', () => {
	it('classifies a project file on disk', async () => {
		const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'runnability-'));
		try {
			const file = path.join(dir, 'App.csproj');
			fs.writeFileSync(file, csproj('<OutputType>WinExe</OutputType>'));
			assert.strictEqual(await readProjectRunnability(file), 'app');
		} finally {
			fs.rmSync(dir, { recursive: true, force: true });
		}
	});

	it('reports unknown for an unreadable path so discovery keeps the candidate', async () => {
		const missing = path.join(os.tmpdir(), 'does-not-exist-runnability', 'App.csproj');
		assert.strictEqual(await readProjectRunnability(missing), 'unknown');
	});

	// Issue #319: OutputType inherited from Directory.Build files must count.
	async function withTree(files: Record<string, string>, run: (dir: string) => Promise<void>): Promise<void> {
		const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'runnability-tree-'));
		try {
			for (const [name, content] of Object.entries(files)) {
				fs.mkdirSync(path.dirname(path.join(dir, name)), { recursive: true });
				fs.writeFileSync(path.join(dir, name), content);
			}
			await run(dir);
		} finally {
			fs.rmSync(dir, { recursive: true, force: true });
		}
	}

	const props = (body: string) => `<Project><PropertyGroup>${body}</PropertyGroup></Project>`;
	const bare = csproj('<TargetFramework>net8.0</TargetFramework>');

	it('classifies a project inheriting WinExe from Directory.Build.props as an app', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>WinExe</OutputType>'),
			'App/App.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'app');
		});
	});

	it('lets an inline OutputType override the inherited one', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>WinExe</OutputType>'),
			'Core/Core.csproj': csproj('<OutputType>Library</OutputType>')
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Core', 'Core.csproj')), 'library');
		});
	});

	it('still reports library when Directory.Build.props declares no OutputType', async () => {
		await withTree({
			'Directory.Build.props': props('<Nullable>enable</Nullable>'),
			'Lib/Lib.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Lib', 'Lib.csproj')), 'library');
		});
	});

	it('keeps a project visible when the inherited OutputType is conditional', async () => {
		await withTree({
			'Directory.Build.props': '<Project><PropertyGroup Condition="\'$(MSBuildProjectName)\'==\'App\'">'
				+ '<OutputType>WinExe</OutputType></PropertyGroup></Project>',
			'App/App.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'unknown');
		});
	});

	// MSBuild imports only the nearest Directory.Build.props unless it chains upward.
	it('stops at the nearest Directory.Build.props unless it imports its parent', async () => {
		const chain = '<Project><Import Project="$([MSBuild]::GetPathOfFileAbove(\'Directory.Build.props\', \'$(MSBuildThisFileDirectory)../\'))" /></Project>';
		await withTree({
			'Directory.Build.props': props('<OutputType>WinExe</OutputType>'),
			'chained/Directory.Build.props': chain,
			'chained/App/App.csproj': bare,
			'isolated/Directory.Build.props': '<Project />',
			'isolated/Lib/Lib.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'chained', 'App', 'App.csproj')), 'app');
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'isolated', 'Lib', 'Lib.csproj')), 'library');
		});
	});

	it('lets Directory.Build.targets override Directory.Build.props', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>Library</OutputType>'),
			'Directory.Build.targets': props('<OutputType>WinExe</OutputType>'),
			'App/App.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'app');
		});
	});

	// A per-project WinExe override on top of a shared Library default.
	it('keeps a project whose inherited WinExe override is conditional', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>Library</OutputType>'
				+ '<OutputType Condition="\'$(MSBuildProjectName)\'==\'App\'">WinExe</OutputType>'),
			'App/App.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'unknown');
		});
	});

	// A tests/Directory.Build.props commonly sets test settings for every project below it.
	it('treats a project inheriting test settings as a test project', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>Exe</OutputType><IsTestProject>true</IsTestProject>'),
			'Tests/Tests.csproj': bare,
			'Shared/Directory.Build.props': '<Project><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>'
				+ '<ItemGroup><PackageReference Include="xunit" Version="2.9.0" /></ItemGroup></Project>',
			'Shared/Unit/Unit.csproj': bare
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Tests', 'Tests.csproj')), 'test');
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Shared', 'Unit', 'Unit.csproj')), 'test');
		});
	});

	it('lets a project opt out of inherited IsTestProject', async () => {
		await withTree({
			'Directory.Build.props': props('<IsTestProject>true</IsTestProject>'),
			'App/App.csproj': csproj('<OutputType>WinExe</OutputType><IsTestProject>false</IsTestProject>')
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'app');
		});
	});

	it('ignores Directory.Build.targets when the project opts out or redirects it', async () => {
		await withTree({
			'Directory.Build.targets': props('<OutputType>Library</OutputType>'),
			'OptOut/OptOut.csproj': csproj('<OutputType>WinExe</OutputType><ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>'),
			'Custom/Custom.csproj': csproj('<OutputType>WinExe</OutputType><DirectoryBuildTargetsPath>build/x.targets</DirectoryBuildTargetsPath>')
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'OptOut', 'OptOut.csproj')), 'app');
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Custom', 'Custom.csproj')), 'app');
		});
	});

	// MSBuild imports Directory.Build.targets after the project body.
	it('lets Directory.Build.targets override an inline OutputType', async () => {
		await withTree({
			'Directory.Build.targets': props('<OutputType>WinExe</OutputType>'),
			'App/App.csproj': csproj('<OutputType>Library</OutputType>')
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'App', 'App.csproj')), 'app');
		});
	});

	it('does not let an inherited WinExe override a test project', async () => {
		await withTree({
			'Directory.Build.props': props('<OutputType>WinExe</OutputType>'),
			'Directory.Build.targets': props('<OutputType>WinExe</OutputType>'),
			'Tests/Tests.csproj': csproj('<IsTestProject>true</IsTestProject>')
		}, async dir => {
			assert.strictEqual(await readProjectRunnability(path.join(dir, 'Tests', 'Tests.csproj')), 'test');
		});
	});
});

describe('skip directory lists', () => {
	it('shares the always-skip base with every scan', () => {
		for (const dir of ALWAYS_SKIP_DIRS) {
			assert.ok(BUILD_OUTPUT_SKIP_DIRS.has(dir), `${dir} missing from build output skips`);
		}
	});

	// Build output lives in bin/ and, for .NET 8+, artifacts/ — excluding them
	// would make build-output discovery find nothing.
	it('does not exclude build output directories from build output discovery', () => {
		const always: readonly string[] = ALWAYS_SKIP_DIRS;
		for (const dir of ['bin', 'artifacts', 'Debug', 'Release']) {
			assert.ok(!always.includes(dir), `${dir} must not be always-skipped`);
		}
	});

	// Apps with no project file reach folder mode only through the .exe scan,
	// and Electron/Rust put their output in exactly the directories that
	// .csproj discovery treats as build copies. The two lists must disagree
	// here, so assert both halves rather than just one.
	it('scans project-less output directories that project discovery skips', () => {
		for (const dir of ['dist', 'out', 'build', 'target']) {
			assert.ok(!BUILD_OUTPUT_SKIP_DIRS.has(dir), `${dir} must be scanned for executables`);
			assert.ok(PROJECT_SCAN_SKIP_DIRS.has(dir), `${dir} must be skipped when finding project files`);
		}
	});

	// Every Electron workspace vendors an electron.exe here. Scanning it would
	// bury the real app under framework binaries.
	it('never scans node_modules for executables', () => {
		assert.ok(BUILD_OUTPUT_SKIP_DIRS.has('node_modules'));
	});
});

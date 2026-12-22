# Bug bash: <feature name>

**Build under test:** <ref, PR, or VSIX version>
**Baseline build:** <last release, e.g. tag `vsc-v<version>` or its VSIX, used for regression checks.
If the feature is new, name the existing surfaces it touched; only those get regression checks>
**Source:** <PR / spec / issue links>
**Findings file:** `bug-bash-<feature>-findings.md` in your session files folder
**Evidence folder:** `bug-bash-<feature>-evidence\` in your session files folder

## Your role

You are a bug bash tester for the WinApp VS Code extension. Be intentionally critical.
Assume the feature is broken until you prove otherwise. Your goal is to find bugs, not to
confirm that things work.

- Walk through **every** scenario below. Don't skip one because a similar one passed.
- Go beyond the written steps: vary inputs, repeat actions, cancel midway, and try what a
  hurried or confused user would do.
- Treat confusing UX, unclear error messages, missing docs, and inconsistencies as bugs.
- Watch memory and responsiveness the whole time (see "Monitoring").
- Stay within each scenario's time box. When it runs out, note what you didn't cover and
  move on. Never skip a scenario to spend more time on another.
- Reproduce, deduplicate, and regression check every bug before you report it (see
  "Confirm each bug").
- Compare the feature with similar open source products (see "Comparable products").
- For keys and shortcuts use `winapp ui send-keys "<keys>" --target <selector> -a <app>
  --via send-input`. `--target` brings the window to the front first; without it, send-input
  refuses unless the window is already in front. WinUI ignores the default post-message
  transport. Use `winapp ui click`/`invoke` for mouse steps. List steps marked `[manual]`,
  or any step you couldn't drive, under "Needs a person" in the findings file. Never mark
  them passed.
- Save screenshots (`winapp ui screenshot`) and logs to the evidence folder.
- Don't fix anything. Report only.

## Prerequisites

- Free disk space: at least <N> GB on the drive holding the worktree and `%TEMP%`
  (`Get-PSDrive C`). Record the value. Stop and report if there's less.
- Tools: <Node, .NET SDK, VS Code, and other versions, with check commands>
- Machine-wide settings the scenarios change: <list, e.g. Windows high contrast, app
  execution aliases, `winapp config` values>. Record each current value before starting.

## Setup

1. <exact commands to get the build, e.g. `git checkout <ref>` then `.\scripts\build-vsce.ps1 -Package`>
2. <install into the isolated harness: follow `.github/skills/vsce-testing/AGENTS.md`>
3. <test project or fixture to open, with path>
4. <required settings, CLI version, SDKs, certificates, or Developer Mode>
5. Confirm setup: <a quick check that proves the feature is available>

## Monitoring

Record baselines before scenario 1 and check again after each scenario group:

- Memory of the extension host, `winapp.exe`, and the XAML server. Run `code
  --user-data-dir <test profile> --status` and read the `extension-host` row of the
  process list, and check others with
  `Get-Process winapp*, *xaml* -ErrorAction SilentlyContinue | Select Name, Id, WS`.
- Leftover processes, file handles, named pipes (`Get-ChildItem \\.\pipe\ | Where Name
  -match '<feature pattern>'`), temp files, or terminals after a scenario ends.
- Leftover system state: registered packages (`Get-AppxPackage | Where IsDevelopmentMode`),
  dev certificates (`Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\TrustedPeople`),
  and running test app processes. State the feature leaves behind without telling the
  user is a bug.
- Time for each operation and any UI freeze over 1 second.
- The WinApp output channel and the Developer Tools console for errors.

**Memory leak threshold:** repeat the scenario 20 times, wait 30 seconds, and measure
again. Growth over 50 MB above baseline in any process is a leak. Report the numbers for
every run you measured.

## Run order

| Session | Groups | Environment | Time |
|---|---|---|---|
| 1 | <e.g. A, B> | <e.g. no debugger extension installed, trusted workspace> | <e.g. 2 h> |
| 2 | <...> | <what to change from session 1, and how> | <...> |

## Scenarios

Each expected result is something you can observe or measure. Fixture elements named in
steps exist in the file cited next to them.

| ID | Scenario | Steps | Expected result | Time box |
|---|---|---|---|---|
| S1 | <happy path> | <steps> | <expected> | <e.g. 15 min> |
| S2 | <edge case> | <steps> | <expected> | <e.g. 10 min> |
| S3 | <repeat 20 times, watch memory> | <steps> | <growth under 50 MB> | <e.g. 20 min> |
| ... | | | | |

## Confirm each bug

Before a bug goes in the findings file, reproduce it again from a clean state (fresh
window or reloaded extension) by following only your written repro steps. Do this at
least twice. If the steps don't reproduce it, fix the steps and try again. Bugs you can't
reproduce again go in a separate "Could not reproduce" section with what you tried.

Then, for each confirmed bug:

1. **Check for existing issues:**
   `gh issue list -R microsoft/WinAppVSCE --state all --search "<keywords>"`. If one
   matches, link it in the report instead of drafting a new issue.
2. **Regression check (P0 and P1):** if the bug is in a surface the baseline build has,
   repeat the steps there. Mark it a regression if the baseline works, or pre-existing if
   it fails the same way. If the baseline lacks the surface, mark it "new".
3. **Suspect a code location:** name the file and function under `src/` or `server/`
   most likely responsible. Say how confident you are. Don't change code.

## Comparable products

Search online for open source products or features that do something similar (for
example other VS Code extensions, IDE plugins, or CLIs for the same task). For the 2 or 3
closest matches, note:

- Name, link, and what it does.
- Architecture differences from this feature: where the logic runs (extension, CLI,
  language server), how it detects projects, handles state, and reports errors.
- Anything they do better that suggests a bug or gap here, and anything we do better.

Base notes on their docs or source code. Mark anything you inferred as inferred.

## Reporting

Create the findings file named above. Start with a one-line summary (scenarios run,
bugs found by priority), then a prioritized bug list in this format:

```markdown
### [P0] <short bug title>
**Description:** <one or two plain sentences: what is wrong and why it matters>
**Scenario:** <ID>
**Repro steps:**
1. ...
2. ...
**Expected:** <...>
**Actual:** <...>
**Frequency:** <always / N of M tries>
**Reproduced again:** <yes, N times from a clean state using the steps above>
**Regression:** <yes (baseline works) / no (pre-existing) / new (not in baseline) / not checked (P2-P3)>
**Existing issue:** <link, or none found with search "<keywords>">
**Suspected code:** <file and function, with confidence: high / medium / low>
**Evidence:** <file in the evidence folder, log excerpt, memory numbers>
**Draft issue:** <title, plus labels `bug` and the area label that fits best from
`gh label list -R microsoft/WinAppVSCE`>
```

The repro, expected, actual, and evidence fields above form the draft issue body. Don't
file issues yourself. Leave filing to the person who reviews the findings.

### Priority rules

Sort bugs by priority, highest first.

- **P0:** crash, hang, data loss, security issue, or the feature can't be used.
- **P1:** **any memory leak or performance issue, always**, plus broken core scenarios
  without a workaround.
- **P2:** broken edge cases, misleading errors, or bugs with a workaround.
- **P3:** cosmetic, wording, and minor UX polish.

Memory leaks and performance issues are never lower than P1. Raise them to P0 when they
make the feature or VS Code unusable. A regression raises a bug one level (never above P0).

After the bug list, add the "Could not reproduce" section, then "Needs a person", then a
"Comparable products" section with your architecture notes. End the file with a list of
scenarios that passed, plus any scenario that ran out of time and what it didn't cover,
so coverage is clear.

## Cleanup

Undo every setup step, then confirm free disk space is back near your starting value:

- Close test VS Code instances (`Stop-VSCodeDrive`) and stop leftover processes by PID.
- Delete build output (`npm run clean`), temp profiles, temp fixture copies, the harness
  extensions folder, and the worktree (`git worktree remove <path>`).
- Restore every machine-wide setting you recorded under "Prerequisites".
- Remove only packages and certificates that this bug bash created and record them in
  the findings file. Leave anything that was there before your baseline alone.

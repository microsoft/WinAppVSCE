---
name: bug-bash
description: Author a bug bash doc for a feature of microsoft/WinAppVSCE. Activate for "create a bug bash doc", "write a bug bash for <feature>", "plan a bug bash", or "bug bash this PR". Interviews the contributor, researches the feature in code, and writes a self-contained doc that tells a testing agent how to set up, walk every scenario critically, and file a prioritized bug findings report. Does not run the bug bash or fix bugs.
infer: true
---

# Bug bash doc authoring

Produces a bug bash doc: a standalone instruction file that a testing agent (or a person)
can follow end to end without extra context. The doc's output is a prioritized bug report.

## Authority

- Reading code, docs, PRs, issues, and specs is allowed.
- Writing the doc to the session files folder is allowed.
- **Ask first** before writing the doc into the repo, committing, or posting it anywhere.
- **Never** run the bug bash or fix bugs in this skill. Offer to start a separate session
  that executes the doc.

## Steps

1. **Scope the feature.** Ask the contributor (with `ask_user`) for anything not already
   given: the feature name, the PR, branch, or spec it comes from, the build to test
   (`main`, a PR head, or a released VSIX), the baseline build for regression checks
   (default: the latest `vsc-v<version>` tag), and any known risky areas. Don't guess scope.
   If the feature is new in the build under test, say so: the baseline then applies only
   to existing surfaces the change touched.
2. **Research the feature yourself.** Read the PR diff (`gh pr diff <n>`), the spec, the
   code under `src/` or `server/`, `package.json` contributions, settings, README, and the
   feature's user docs. If the code isn't in your checkout, read it with
   `gh api repos/microsoft/WinAppVSCE/contents/<path>?ref=<sha>` instead of fetching. List
   every entry point: commands, menus, keybindings, settings, `launch.json` fields,
   editors, webviews, and CLI flags. Also read:
   - Past bugs: `gh issue list -R microsoft/WinAppVSCE --state all --search "<feature>"`.
     Every past bug gets a scenario that would catch it again.
   - Existing unit and E2E tests for the feature, to aim scenarios at what they miss.
3. **Derive scenarios.** Cover each entry point with:
   - Happy paths for each supported project type (WinUI, WPF, WinForms, Electron, C++).
   - First-run docs walkthrough: follow the feature's docs step by step as a new user.
   - Edge cases: empty, missing, or malformed input; paths with spaces or Unicode; no
     workspace; multi-root workspaces; missing CLI or SDK; cancellation midway.
   - Repetition and lifecycle: run it 20 times, reload the window, restart the extension
     host, disable and re-enable the extension, move webviews to a new window.
   - Performance and memory: large projects or files, rapid repeated actions, long sessions.
   - Errors and messaging: every failure tells the user what happened and what to do.
   - Security: untrusted workspaces, HTML or script in any text a webview renders, malformed
     files the feature reads, secrets in logs or UI, and other processes reaching its pipes,
     ports, or files.
   - Accessibility and theming: keyboard only, screen reader names, high contrast, light
     and dark themes, zoom.
   - Interaction with nearby features the change could regress.
4. **Check every scenario can run.** For each one:
   - The fixture must contain every element, page, or state it names. Cite the file. If
     it's missing, add setup steps that create it in a copy of the fixture.
   - It must be drivable by an agent. Keys and shortcuts go through `winapp ui send-keys
     --via send-input --target <selector>`; clicks through `winapp ui click`/`invoke`.
     Mark steps that need a person (such as a screen reader or a physical device) as
     `[manual]`.
   - Expected results must be observable and measurable, not "clear" or "works". For
     contrast, use 3:1 for UI parts and 4.5:1 for text.
   Group scenarios by the environment they need (debugger installed or not, trust, OS
   settings) and order the groups to minimize switching. Give each scenario a time box
   sized to its risk. If the total is over 4 hours, split it into sessions. Present the
   scenario list, run order, and time boxes to the contributor and confirm them before
   writing the doc.
5. **Write the doc** from [`template.md`](template.md). Fill every section with concrete,
   copy-pasteable commands and paths, with no placeholders left. Keep the critical-tester
   instructions, monitoring checks and leak threshold, bug confirmation and comparable
   products sections, the reporting format, and the priority rules from the template
   unchanged.
6. **Save** to `<session files>/bug-bash-<feature>.md` and show the path. Offer to move it
   to a repo location the contributor names, or to start a session that runs it.

## Rules

- The doc must stand alone. Never write "see above" or rely on this conversation.
- Setup steps must name exact commands, refs, fixtures, and settings. Prefer existing
  fixtures in `test/fixtures/` and `src/test/fixtures/` and the `vsce-testing` harness.
- Cleanup must undo every setup step: worktrees, temp copies, installed extensions, and
  any machine-wide setting a scenario changed.
- Each scenario has an ID, steps, and the expected result so deviations are obvious.
- Keep the doc concise. No em dashes.

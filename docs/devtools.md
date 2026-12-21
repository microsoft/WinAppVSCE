# WinUI DevTools

WinUI DevTools in VS Code is the VS Code version of the [WinApp CLI's DevTools](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools.md). It shows a running WinUI 3 app's live XAML tree beside your code. You can inspect and edit properties, resources and bindings, follow focus, find the markup behind something on screen, and leave review comments on elements.

It uses the same DevTools engine as `winapp run --devtools`. The VS Code panel takes the place of the CLI's DevTools window, mirrors its layout and labels, and works alongside the `winapp devtools` commands (see [Use it with the WinApp CLI](#use-it-with-the-winapp-cli)).

DevTools has two halves, and you can use either on its own:

- **The in-app toolbar:** drawn over the running app. Use it to point at an element on screen, highlight it, or send it to VS Code.
- **The DevTools panel:** opens beside your code in VS Code. This is where you read and change the tree.

## Get started

1. Open a WinUI 3 project.
2. Add a WinApp launch configuration to `.vscode/launch.json`. Click **Yes** when WinApp offers to add one, or in **Run and Debug** choose **create a launch.json file** and pick **WinApp**. 
3. Press **F5**. The app starts with the toolbar over it, and the **WinUI DevTools** panel opens beside your code.
4. Select an element in the tree, or click **Pick element** (Ctrl+Shift+C) and click something in the app.

To control DevTools, set `devTools` in that `winapp` configuration:

```jsonc
{
    "type": "winapp",
    "request": "launch",
    "name": "WinApp: Launch with DevTools",
    "devTools": "on"
}
```

| `devTools` | Behavior |
|---|---|
| omitted | Follows the CLI's saved default: on for WinUI 3 apps unless you ran `winapp config set run.devtools off`. The app still launches if DevTools can't attach. |
| `on` | DevTools with the in-app toolbar. If DevTools can't attach, a WinUI app fails to launch so you can see why. |
| `headless` | DevTools draws nothing in the app and the panel doesn't open, as with `winapp run --devtools headless`. Use it with `winapp devtools` commands and agents, or when the toolbar can't load. Press **Ctrl+Shift+F12** in the app for the toolbar, or run **WinApp: Show DevTools Panel**; until the toolbar is shown, Pick element and the boxes in the app are off, and the panel says so. |
| `off` | No DevTools. |

DevTools works with WinUI 3 apps only. WPF, Windows Forms, Electron and other app types still launch, without DevTools.

**DevTools continues to work if you are running without a debugger.** Set `"noDebug": true`, or use **Run Without Debugging** (Ctrl+F5), and you get the toolbar and the panel with no debugger extension involved.

## The in-app toolbar

With `devTools` set to `on` (or omitted), a small toolbar sits in a corner of the running app. It works with the VS Code panel: what you pick or comment on in the app shows up in the panel.

| Feature | Description |
|---|---|
| **Select element** | Click an element in the app to select it in the VS Code panel. Picking then turns off, so your next click reaches the app. Press **Esc** before clicking to cancel. This is the same as the panel's **Pick element**. |
| **Comments** | Click an element to open a comment box next to it in the app, showing where the element is declared. Saved comments appear in the panel's **Comments** tab right away. |
| **Comment markers** | Saved comments show as markers on their elements. The arrow beside **Comments** lists them and hides or shows the markers. |
| **Layout adorners** | Draws the margin, padding and size of the element selected in the panel over the app. |
| **Switch app theme** | Switches the running app between light and dark, to check your theme resources. It changes only the app, not Windows, and it's gone when the app restarts. |
| **Open DevTools window** | Opens the VS Code panel. VS Code takes over as the app's inspector, so the toolbar never opens a separate DevTools window while the panel is attached. |
| **⋯ menu** | Hide the toolbar, keep it open, or set what happens when the app starts. This changes the same default as `winapp config set run.devtools`. |

- **Ctrl+Shift+F12** brings back a hidden toolbar, including with `devTools` set to `headless`.
- The toolbar reads **Picking** or **Commenting** while that mode is on, because your clicks go to DevTools instead of the app. Collapsed, it reads **DevTools**.
- Clicking part of a control's template selects the control from your XAML. Turn off **Just my XAML** in the panel to pick the template parts themselves.
- In a Reactor app, a red count shows render errors and warnings since launch, and **Highlight updates** outlines components as they re-render.

## DevTools Panel

### Visual tree

| Feature | Description |
|---|---|
| **Tree** | View your app's live element tree. Hover over a row to highlight the element in the app; select an element to select it in the app too. Expand a truncated branch to load its children. Drag the divider between the tree and properties to widen the tree. |
| **Filter** | Type to match element types, names and on-screen text; start with `#` to search names only. |
| **Pick element** (Ctrl+Shift+C) | Click an element in the running app to select it in the tree. |
| **Track keyboard focus** | Follow focus as you tab through the app, for tab-order and accessibility bugs. |
| **Just my XAML** | Hide framework-internal elements so the tree matches your markup. On by default. If the app has no XAML source information (DevTools attached after it started), the panel says so and shows the full tree. |
| **Windows** | When the app has more than one window, a picker chooses which one the tree shows. |

### Properties

Select an element to see its properties. The header names the element and its ancestors, and links to the file and line that declared it; click the link to open that XAML beside the panel.

- **Computed** shows every property's resolved value. **Set** shows only what was authored, grouped by where it came from.
- Expand a property to see **DERIVED FROM**: what your source says, and every value competing for the property, with the winner marked.
- **Size & spacing** (collapsed until you open it) draws the element's margin, padding and content as a box model, with its desired and actual size, its parent, and why it is clipped or smaller than it asked for. To draw the adorners over the app, turn on the toolbar's **Layout adorners**; they appear around the selected element.
- **References** lists the element's links to and from other elements, such as `AutomationProperties.LabeledBy` and XY focus targets.
- **Passwords stay hidden.** A property whose name ends in `Password` shows **(value hidden)** and can't be edited, a Reactor prop or hook holding a password shows `<redacted>`, and a binding path that reads a password is refused. See the CLI's [password rules](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools.md#find-and-inspect-an-element) for the full list.

### Editing

Expand a property to edit it. Similar to the WinApp CLI's DevTools Window, the KIND picker choose the type of value:

| KIND | Editor |
|---|---|
| **Literal** | A plain value: a text box, a number, a True/False toggle, a dropdown for enums, a color picker with presets, or separate fields for values like `Margin`. |
| **{ThemeResource}** / **{StaticResource}** | A resource key box, suggested from the keys that fit the property. |
| **{Binding}** | A path and a mode. The path is checked against the DataContext as you type, and a TwoWay binding can write a test value to its source. |
| **{x:Bind}** | Shown for reference. An `x:Bind` is compiled into the app and can't be created or changed at run time, but you can switch it to a `{Binding}`. |

Choosing a different kind stages it; nothing changes in the app until you click **Apply**. **Restore original** puts back what an edit replaced, when the app could save it. A test value written through a binding has no undo; the panel shows the old value so you can write it back.

**Edits change the running app only.** They don't write to your XAML; rebuild to keep a change.

While the debugger has the app stopped at a breakpoint or paused, the panel says so and refuses edits; it reads the element again when you continue.

### Comments

Leave review notes on elements for yourself, your team or an agent.

- **Add:** select an element and click **Comment** in the properties header. Type, then press **Enter** to save (**Shift+Enter** for a new line, **Esc** to close). An element with no XAML line, such as one created in code, gets a comment that is "not linked to source".
- **Edit or resolve:** an element's open comment shows as a card under its source link, with **Edit** and **Resolve**.
- **Review:** the **Comments** tab lists open comments by file, then resolved ones. A filled dot means the element is on screen; "not on this screen" means it isn't right now. Click a comment to select its element; **Show in tree** jumps back to the tree.

Comments are saved in `.winapp/ui-comments.json` in the app's repository and follow the element's declaration as your source changes. An agent can read them with `winapp devtools comments list --status open --json`. Run **WinApp: Open DevTools Comments** to read, resolve or delete comments without running the app.

### Reactor apps

For a [Microsoft.UI.Reactor](https://github.com/microsoft/microsoft-ui-reactor) app, tree rows show components, C# names and call sites, and **Just my XAML** becomes **Just my code**. The header links to the C# that created the element. A component section shows its props, hooks and handlers: edit a state hook live, or **Run** a handler that takes no argument. A property set in C# is reapplied when its component re-renders with a changed value, so a live edit to it can be overwritten.

## Use it with the winapp CLI

The panel and the `winapp devtools` commands talk to the same running app, so you can use both at once, from a terminal or an agent. Changes made through the commands show up in the panel:

| From the CLI | In the panel |
|---|---|
| `winapp devtools set-property`, `set-resource` | The selected element's properties update. |
| `winapp devtools comments add`, `update`, `delete` | The Comments tab, the badge and the element's card update right away. |
| `winapp devtools set-state`, `rerender`, `invoke-handler` (Reactor) | The component section and the tree update. |
| A window opening or closing in the app | The window picker updates. |

Changes made in the panel are visible to the commands too, for example `winapp devtools get-property` reads a value you just edited. When more than one app has DevTools, add `-a <app>` to choose one.

Useful commands while the panel is open:

```powershell
winapp devtools search Save                          # find elements by text, type or x:Name
winapp devtools get-property SaveButton Content      # read a live value and where it came from
winapp devtools diagnose-binding SaveButton Content  # explain a binding
winapp devtools comments list                        # open comments, for you or an agent
winapp devtools comments update <id> --status resolved --note "Fixed"
```

The winapp CLI guides cover more than this page: running DevTools without VS Code, Windows Sandbox, attaching to a running app, query targeting, comment storage, the protocol, and Reactor details. See [Inspect a WinUI app with DevTools](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools.md), [Advanced DevTools](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools-advanced.md) and [Inspect a Reactor app](https://github.com/microsoft/winappCli/blob/main/docs/guides/devtools-reactor.md).

## Commands

| Command | What it does |
|---|---|
| **WinApp: Attach DevTools to Running App** | Open DevTools for a WinUI 3 app that's already running. This attaches DevTools, not a debugger. |
| **WinApp: Show DevTools Panel** | Reopen the panel for the app you're debugging, or pick another app that has DevTools attached. |
| **WinApp: Open DevTools Comments** | Read and manage a project's saved comments without running the app. Lists only projects that have saved comments. |
| **WinApp: Toggle Pick Element in DevTools** (Ctrl+Shift+C) | Turn pick mode on or off while the panel is focused. |

## Good to know

- **The panel closes with the app.** Stopping the session, closing VS Code, Reload Window and Restart Extension Host all stop the app VS Code launched, and its panel closes. Closing the panel yourself keeps VS Code as the app's inspector, so the toolbar's **Open DevTools window** brings the panel back. Launching a project whose comments are open turns that tab into the live panel.
- **Packaged apps** need **App execution aliases** turned on in Windows Settings for DevTools to attach.
- **DevTools needs a trusted workspace.** In Restricted Mode its commands are hidden and the panel doesn't open.

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| The panel doesn't open on F5 | There's no WinApp launch configuration, so F5 used another debugger; or `devTools` is `off`, the app isn't WinUI 3, or the CLI's saved default is off. | Add a WinApp configuration to `launch.json` (see [Get started](#get-started)) and set `"devTools": "on"`. For other app types, a warning explains why DevTools was skipped. |
| The panel opens but never connects | The app is packaged and App execution aliases are off, or the app closed before DevTools attached. | Turn on **App execution aliases** in Windows Settings and relaunch. The panel shows why it couldn't connect. |
| The tree shows framework elements, not my XAML | DevTools attached after the app started, so there's no XAML source information. | Launch the app with DevTools from the start (F5). |
| DevTools reports an error | | The **WinUI DevTools** output channel logs DevTools errors, such as failed requests to the app. It appears in the Output panel after the first one. |

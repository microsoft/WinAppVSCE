# WinUI DevTools

WinUI DevTools shows a running WinUI 3 app's live XAML tree inside VS Code. You can inspect and edit properties, resources and bindings, follow focus, find the markup behind something on screen, and leave review comments on elements. It uses the same engine as `winapp run --devtools`, so what you see matches the CLI's DevTools window.

DevTools has two halves, and you can use either on its own:

- **The in-app toolbar:** drawn over the running app. Use it to point at an element on screen, highlight it, or send it to VS Code.
- **The DevTools panel:** opens beside your code in VS Code. This is where you read and change the tree.

## Get started

1. Open a WinUI 3 project.
2. Add a WinApp launch configuration to `.vscode/launch.json`. Click **Yes** when WinApp offers to add one, or in **Run and Debug** choose **create a launch.json file** and pick **WinApp**. Without it, F5 may start the app with another debugger (such as C#'s), and DevTools won't start.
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
| `headless` | DevTools with no toolbar over the app; the VS Code panel still works. Useful for demos and screenshots. |
| `off` | No DevTools. |

DevTools works with WinUI 3 apps only. WPF, Windows Forms, Electron and other app types still launch, without DevTools, and a warning explains why if you asked for it.

**Without a debugger.** DevTools doesn't need one. Set `"noDebug": true`, or use **Run Without Debugging** (Ctrl+F5), and you get the toolbar and the panel with no debugger extension involved.

## The panel

### Visual tree

| | |
|---|---|
| **Tree** | The live element tree. Hovering a row highlights the element in the app; selecting it selects it in the app too. Expand a truncated branch to load its children. |
| **Filter** | Type to match element types, names and on-screen text; start with `#` to search names only. The selected element stays visible while filtering. |
| **Pick element** (Ctrl+Shift+C) | Click an element in the running app to select it in the tree. Picking clears the filter; an element outside the tree, such as part of a control template, appears as an extra root. |
| **Track keyboard focus** | Follow focus as you tab through the app, for tab-order and accessibility bugs. |
| **Layout adorners** | Draw margin, padding and alignment over the selected element, in the app and as a box model in the panel. |
| **Just my XAML** | Hide framework-internal elements so the tree matches your markup. On by default. If the app has no XAML source information (DevTools attached after it started), the panel says so and shows the full tree. |
| **Windows** | When the app has more than one window, a picker chooses which one the tree shows. |

### Properties

Select an element to see its properties. The header names the element and its ancestors, and links to the file and line that declared it; click the link to open that XAML beside the panel.

- **Computed** shows every property's resolved value. **Set** shows only what was authored, grouped by where it came from.
- Expand a property to see **DERIVED FROM**: what your source says, and every value competing for the property, with the winner marked.
- **References** lists the element's links to and from other elements, such as `AutomationProperties.LabeledBy` and XY focus targets.

### Editing

Expand a property to edit it. The **KIND** menu chooses what the value is, as in the CLI's window:

| KIND | Editor |
|---|---|
| **Literal** | A plain value: a text box, a number, a True/False toggle, a dropdown for enums, a color picker with presets, or separate fields for values like `Margin`. |
| **{ThemeResource}** / **{StaticResource}** | A resource key box, suggested from the keys that fit the property. |
| **{Binding}** | A path and a mode. The path is checked against the DataContext as you type, and a TwoWay binding can write a test value to its source. |
| **{x:Bind}** | Shown for reference. An `x:Bind` is compiled into the app and can't be created or changed at run time, but you can switch it to a `{Binding}`. |

Choosing a different kind stages it; nothing changes in the app until you click **Apply**. **Restore original** puts back what an edit replaced, when the app could save it. A test value written through a binding has no undo; the panel shows the old value so you can write it back.

Edits change the running app only. They don't write to your XAML; rebuild to keep a change.

### Comments

Leave review notes on elements for yourself, your team or an agent.

- **Add:** select an element and click **Comment** in the properties header. Type, then press **Enter** to save (**Shift+Enter** for a new line, **Esc** to close).
- **Edit or resolve:** an element's open comment shows as a card under its source link, with **Edit** and **Resolve**.
- **Review:** the **Comments** tab lists open comments by file, then resolved ones. A filled dot means the element is on screen; "not on this screen" means it isn't right now. Click a comment to select its element; **Show in tree** jumps back to the tree.

Comments are saved in `.winapp/ui-comments.json` in the app's repository and follow the element's declaration as your source changes. An agent can read them with `winapp devtools comments list --status open --json`. Run **WinApp: Open DevTools Comments** to read, resolve or delete comments without running the app.

### Reactor apps

For a [Microsoft.UI.Reactor](https://github.com/microsoft/microsoft-ui-reactor) app, tree rows show components, C# names and call sites, and **Just my XAML** becomes **Just my code**. The header links to the C# that created the element. A component section shows its props, hooks and handlers: edit a state hook live, or **Run** a handler that takes no argument. A property set in C# is reapplied when its component re-renders with a changed value, so a live edit to it can be overwritten.

## Commands

| Command | What it does |
|---|---|
| **WinApp: Attach DevTools to Running App** | Open DevTools for a WinUI 3 app that's already running. This attaches DevTools, not a debugger. |
| **WinApp: Show DevTools Panel** | Reopen the panel for an app that still has DevTools attached. |
| **WinApp: Open DevTools Comments** | Read and manage saved comments without running the app. |
| **WinApp: Toggle Pick Element in DevTools** (Ctrl+Shift+C) | Turn pick mode on or off while the panel is focused. |

## Good to know

- **One inspector.** VS Code takes over as the app's inspector, so the toolbar's inspect button, its comments list and **Open in DevTools** all open the VS Code panel instead of a separate window.
- **The panel outlives the app.** When debugging stops, the panel stays open with live controls disabled and saved comments still available.
- **Packaged apps** need **App execution aliases** turned on in Windows Settings for DevTools to attach.
- **Bindings:** writing a test value through a binding, and restoring an app's original binding, need a .NET app.

## Troubleshooting

| Problem | Likely cause | Fix |
|---|---|---|
| The panel doesn't open on F5 | There's no WinApp launch configuration, so F5 used another debugger; or `devTools` is `off`, the app isn't WinUI 3, or the CLI's saved default is off. | Add a WinApp configuration to `launch.json` (see [Get started](#get-started)) and set `"devTools": "on"`. For other app types, a warning explains why DevTools was skipped. |
| The panel opens but never connects | The app is packaged and App execution aliases are off, or the app closed before DevTools attached. | Turn on **App execution aliases** in Windows Settings and relaunch. The panel shows why it couldn't connect. |
| The tree shows framework elements, not my XAML | DevTools attached after the app started, so there's no XAML source information. | Launch the app with DevTools from the start (F5). |
| Protocol details | | The **WinUI DevTools** output channel logs the panel's traffic with the app. |

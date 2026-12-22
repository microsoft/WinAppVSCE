# WinUI XAML Preview for Visual Studio — Highlights & Usage Guide

Live design-time preview for WinUI 3 `.xaml` files inside Visual Studio. It renders the XAML directly from your editor buffer (not the last build) using a live WinUI 3 surface and updates as you type.

![Overview of WinUI XAML Preview side-by-side with the Visual Studio XAML editor](images/overview.png)

---

## Prerequisites and Installation

### Prerequisites
- **OS:** Windows 10 (build 17763 or later) or Windows 11 — **x64** or **ARM64**
- **IDE:** Visual Studio 2022 (**17.14+**) or Visual Studio 2026 (Community, Professional, or Enterprise)
- **Runtime:** .NET 10 SDK or .NET 10 Desktop Runtime (plus your project's restored Windows App SDK packages, or Windows App Runtime 2.2+ for the bundled fallback host)
- **Project:** A WinUI 3 project (or standalone WinUI `.xaml` file)

### Installation
1. Download the `WinUIXamlPreview.vsix` package from `[INSERT DOWNLOAD LINK]`.
2. Close all running instances of Visual Studio.
3. If an older preview build is already installed, open Visual Studio first and uninstall it under **Extensions > Manage Extensions**, then close Visual Studio.
4. Unzip the download (if zipped) and double-click `WinUIXamlPreview.vsix` to run the VSIX Installer.
5. Reopen Visual Studio and open your WinUI 3 solution.

![WinUI XAML Preview shown in Visual Studio Extension Manager](images/install.png)

---

## Loading a Preview

- **Opens automatically:** Open any WinUI 3 `.xaml` file (including loose `.xaml` files) and the preview pane appears beside the editor automatically. Non-WinUI files (such as WPF `.xaml` and plain `.xml`) are ignored.
- **Toggle on/off:** Press **`Shift+F7`** (or choose **View > Other Windows > Toggle WinUI XAML Preview**) to hide or restore the preview for the active file.
- **Tool window & keyboard access:**
  - **View > Other Windows > WinUI XAML Preview** opens the preview in a standalone dockable tool window.
  - **View > Other Windows > Focus WinUI XAML Preview Toolbar** moves keyboard focus to the toolbar (`Esc` returns focus to the XAML editor).
- **Live editing:** Edits re-render automatically ~500 ms after you pause typing. If your XAML has a syntax or parse error, an inline banner shows `Line X, col Y — message` with a **Go to line** button while keeping the last valid render visible.
- **Project fidelity & builds:**
  - Plain WinUI pages preview immediately on the bundled host without building.
  - For restored projects using Windows App SDK 1.8+/2.x or third-party WinUI control libraries, the previewer automatically prepares and caches a project-matched host in the background (first run takes longer; subsequent opens reuse the cache).
  - **Build your project once** when a page uses custom controls defined in your project or styles/resources from `App.xaml`. The preview refreshes automatically whenever a build completes. Make sure your build architecture matches your machine (**ARM64** on ARM64 PCs, **x64** on x64 PCs).
  - You can switch between **Automatic** (project-matched) and **Bundled** host modes in **Tools > Options > WinUI XAML Preview > General**.

![Inline XAML error banner showing line location and Go to line button while preserving the last successful render](images/loading-preview.png)

---

## What Works and What Doesn't

### What Works
- **Live WinUI 3 rendering:** Hosted in a real reparented WinUI 3 window (not a static image), so controls render with native WinUI layout, fonts, themes, and DPI scaling.
- **Visual fidelity:** Built-in WinUI 3 controls, visual states, control-template animations (`ProgressRing`, indeterminate `ProgressBar`), in-app `AcrylicBrush`, and `ThemeShadow` / `Translation`.
- **Supported XAML roots:** `Page`, `UserControl`, `Window` / `WindowEx` (hosted as content), and `ResourceDictionary`.
- **Custom & third-party controls:** Project-defined controls, `App.xaml` resources, and NuGet WinUI control libraries (once restored and built).
- **Localization:** `x:Uid` resources loaded from `Strings\<lang>\Resources.resw`.
- **Design-time sample data:** `d:` attributes (e.g., `d:Text="Jane Doe"`), `FallbackValue` / `TargetNullValue`, `{PropertyName}` binding placeholders, repeated sample items for bound lists, and chart placeholders.
- **Two-way editor sync:** Click elements in the preview to jump to their XAML, or move your caret in XAML to highlight the element in the preview.

### Current Limitations
- **No app code execution:** Code-behind and `App` startup never run — live ViewModels, runtime dependency injection, code-added resources, and code-behind storyboards are not executed.
- **Window chrome & system backdrops:** No native app `Window` title bar; `Window.SystemBackdrop` (Mica / DesktopAcrylic wallpaper tint) is approximated with `ApplicationPageBackgroundThemeBrush`.
- **`WebView2`:** Renders as a placeholder (live web content is never loaded inside the preview).
- **Popups and zoom:** Menus, flyouts, and `ComboBox` dropdowns open at 100% scale outside the zoomed artboard.
- **Read-only Properties window:** You can search, inspect, and copy property values, but editing properties directly in the Properties panel is not yet supported.
- **Design-mode detection:** `Windows.ApplicationModel.DesignMode.DesignModeEnabled` reports `false`. Custom controls that need to branch in the previewer can check the environment variable `WINUI_XAML_DESIGN_MODE=1`.
- **Not a live-app preview:** This is a design-time previewer for XAML files, not Live Visual Tree / Hot Reload against a running debug session.

---

## Toolbar Options

The command bar sits at the top-left of the preview pane. When the pane is narrow, buttons progressively move into the **`⋯`** overflow menu.

![WinUI XAML Preview top toolbar](images/toolbar.png)

| Control | What it does |
| --- | --- |
| **Select / Interact** | Toggle between **Select** mode (default — hover/click to inspect and sync with XAML) and **Interact** mode (click buttons, open menus, type, and scroll inside the live UI). |
| **Properties** | Opens or focuses the **WinUI XAML Properties** tool window for the currently selected element. |
| **Theme** | Switch the preview between **Light** (default), **Dark**, or **Default** (follows your Windows app theme). |
| **Sample data** | Toggle design-time sample data on or off (off by default). When **On**, `{x:Bind}` and `{Binding}` values resolve in priority order: `d:` design-time values → `FallbackValue`/`TargetNullValue` → `{PropertyName}` placeholders, plus sample rows for bound lists. (`d:DesignWidth`/`d:DesignHeight` apply even when off.) |
| **Show bounds** | Toggle layout bounding-box outlines for panels and container elements on the canvas. |
| **Layout** | Choose how the preview is arranged: **Split Right**, **Split Left**, **Split Bottom**, **Split Top**, **Swap Panes**, **Full Preview**, or pop out to a dockable **Tool Window**. |
| **Hide** | Collapses the preview for the current file into a thin edge strip (click the strip or press `Shift+F7` to expand it again). |
| **More options (`⋯`)** | Contains **Reload** (force re-render), **Size** presets (**Auto**, **Narrow** 360×640, **Tablet** 768×1024, **Desktop** 1280×800, **Full HD** 1920×1080), and any toolbar buttons that overflowed on narrow panes. |

### Canvas Zoom & Dimensions Bar
A floating control bar in the **bottom-left corner** of the canvas gives quick viewport controls:
- **Zoom:** Click **`-`** / **`+`**, click the zoom percentage to pick **Fit to view**, **Fit selection**, a preset (`50%`–`400%`), or type a custom percentage, or click **Zoom to fit**.
- **Custom canvas size & orientation:** Click the dimensions readout (`W × H`) to enter a custom DIP width/height, or click the **Flip** button to swap portrait and landscape.
- **Mouse navigation:**
  - `Ctrl + Scroll` — zoom in/out around the cursor
  - `Scroll` / `Shift + Scroll` — pan vertically / horizontally
  - Middle-drag, `Space + Drag`, or left-drag on empty canvas — pan freely

![Bottom-left zoom and canvas size bar with zoom flyout open](images/zoom-bar.png)

---

## Element Select Options and Properties

### Selecting Elements on the Canvas
In **Select** mode:
- **Hover** over the preview to outline authored XAML elements.
- **Click** an element to select it and jump the XAML editor caret straight to its markup.
- **Click the same spot again** to step one level up the parent chain (helpful for selecting a wrapping `Grid`, `StackPanel`, or `Border`).
- **Move the caret in XAML** to automatically highlight the corresponding element in the preview.
- A **selection badge** appears next to the selected element showing its type name, `x:Name` (if set), rendered dimensions (`ActualWidth × ActualHeight`), and an actions menu button.

### Element Actions Menu
**Right-click** any element in Select mode (or click the **`⋯`** actions button on its selection badge) to open the quick actions flyout:
- **Open `<Control>.xaml`** — shown when selecting a custom control (or a list/container whose `ItemTemplate` uses custom controls) to jump directly to that control's XAML definition.
- **Select Parent** — selects the immediate authored parent container.
- **Properties** — opens the **WinUI XAML Properties** window for the element.

![Selected FleetTile control with selection badge and element actions flyout](images/element-select.png)

### Properties Window (Read-Only)
Click **Properties** on the toolbar or in the element actions menu to inspect the selected element's live design-time properties:
- **Header:** Displays the selected element's type and `x:Name`.
- **Search:** Filter rows live by property name, value, or category.
- **Sort:** Switch between **Categorized** (`Common`, `Content`, `Layout`, `Appearance`, `Text`, `Interaction`, `Focus & Keyboard`, `Accessibility`, `Transform`, `Theme & Language`, `Misc`) and **Alphabetical (A–Z)**.
- **One-click copy:** Hover over any property row and click the copy icon to copy its formatted value.

![WinUI XAML Properties tool window showing categorized properties, search, and copy action](images/properties-panel.png)

---

## Feedback

We'd love your feedback — bug reports, rough edges, unsupported XAML patterns, and feature ideas are all welcome!

- **Where to share feedback:** `[INSERT FEEDBACK LINK / GITHUB ISSUES URL / EMAIL OR TEAMS CHANNEL]`
- **Helpful details to include with bug reports:**
  1. Visual Studio version (e.g., VS 2022 17.14 / VS 2026), Windows architecture (**x64** or **ARM64**), and your project's Windows App SDK version.
  2. What you expected vs. what rendered (screenshots or a short `.xaml` snippet help a lot).
  3. **Diagnostic logs:** Attach `%LOCALAPPDATA%\WinUIXamlPreview\preview.log` (you can also view live logs in Visual Studio's **Output** window by selecting **WinUI XAML Preview** from the dropdown).

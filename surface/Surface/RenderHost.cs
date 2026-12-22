using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Surface;

/// <summary>
/// A warm, reusable off-screen render surface. Unlike the S1/S2 batch harness (which
/// opened a fresh window per document and then exited), this host is created ONCE on the
/// UI thread at server startup and then services many render requests over its lifetime:
/// <list type="bullet">
///   <item>a persistent, cloaked, off-screen <c>_anchor</c> window keeps the WinUI message
///     loop alive for the whole process (WinUI ends the loop when the last window closes);</item>
///   <item>a single reusable, cloaked, off-screen <c>_renderWindow</c> is kept activated and
///     simply has its <see cref="Window.Content"/> swapped per render — the "warm" reuse that
///     avoids the cost/flicker of standing up a window for every frame.</item>
/// </list>
/// All members must be invoked on the UI (dispatcher) thread; the TCP server marshals here
/// via <c>DispatcherQueue.TryEnqueue</c>.
/// </summary>
internal sealed class RenderHost
{
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

    private Window? _anchor;
    private Window? _renderWindow;
    // The render window's top-level HWND, cached at creation. SetParent (client reparent) does NOT
    // change the HWND, but once the window is a WS_CHILD, `Window.AppWindow` returns null — so any
    // path that needs the HWND after reparent (native re-host) must use this cached value, never
    // re-derive it from AppWindow.Id.
    private IntPtr _renderHwnd = IntPtr.Zero;
    private double _dpiScale = 1.0;

    // Design-time selection layer (plan §41). The previewer defaults to "design" (select) mode: clicks pick
    // an element instead of interacting with the live app. _design is the layer mounted by the current
    // native host (null in frame mode); _designMode/_showBounds persist across re-hosts so toggles stick.
    private bool _designMode = true;
    private bool _showBounds;
    private PreviewSurface? _design;

    /// <summary>
    /// BB-061: the app control most likely causing a layout cycle — the deepest element in the live preview whose
    /// type is app code (<paramref name="isUserType"/>) that overrides MeasureOverride or ArrangeOverride. Returned
    /// as "TypeName" or "TypeName 'x:Name'"; null when no such element is in the tree. UI thread only.
    /// </summary>
    internal string? FindLayoutCycleSuspect(Func<Type, bool> isUserType)
    {
        string? best = null;
        int bestDepth = -1;
        var pending = new Stack<(DependencyObject Node, int Depth)>();
        foreach (var root in new[] { _renderWindow?.Content, _anchor?.Content })
        {
            if (root is not null) { pending.Push((root, 0)); }
        }
        for (int visited = 0; pending.Count > 0 && visited < 20_000; visited++)
        {
            var (node, depth) = pending.Pop();
            if (node is FrameworkElement fe && depth > bestDepth && OverridesLayout(fe.GetType(), isUserType))
            {
                best = string.IsNullOrEmpty(fe.Name) ? fe.GetType().Name : $"{fe.GetType().Name} '{fe.Name}'";
                bestDepth = depth;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) { pending.Push((VisualTreeHelper.GetChild(node, i), depth + 1)); }
        }
        return best;
    }

    private static bool OverridesLayout(Type? type, Func<Type, bool> isUserType)
    {
        const System.Reflection.BindingFlags Declared = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.DeclaredOnly;
        for (var t = type; t != null && isUserType(t); t = t.BaseType)
        {
            if (t.GetMethod("MeasureOverride", Declared) != null || t.GetMethod("ArrangeOverride", Declared) != null)
            {
                return true;
            }
        }
        return false;
    }

    // Preview theme (Light / Dark / Default) applied to the preview canvas host Grid on both the image
    // and native paths, and updated live when SetTheme arrives without relaunching the process.
    // _sizeOverride pins the preview canvas to a device preset (null = auto: the page's own size / default
    // canvas). _designCanvasHost is the host Grid of the mounted surface.
    private ElementTheme _currentTheme = ParseTheme(Environment.GetEnvironmentVariable("SURFACE_THEME"));
    private (double w, double h)? _sizeOverride;
    private Grid? _designCanvasHost;
    private bool _designCanvasUsesLiteralFallback;
    // Persistent native-mode content root: successive preview surfaces are cross-swapped inside it so a live
    // edit never shows an empty/unfitted frame (see HostLiveAsync).
    private Grid? _liveStage;

    /// <summary>Raised (UI thread) when the user picks an element in the mounted preview surface.</summary>
    public event Action<DesignSelectionPayload>? SelectionChanged;

    /// <summary>Raised (UI thread) after a live property edit re-reads the selected element (Phase C).</summary>
    public event Action<DesignSelectionPayload>? PropsRefreshed;

    /// <summary>Raised (UI thread) when the user's zoom/scroll on the native preview surface settles.</summary>
    public event Action<PreviewSurface.ViewState>? ViewStateChanged;

    /// <summary>Raised (UI thread) when the user selects a canvas size or orientation flip from the surface pill.</summary>
    public event Action<double, double>? CanvasSizeRequested;

    /// <summary>Raised (UI thread) when the user invokes an element action from the selection chip or right-click menu.</summary>
    public event Action<string, string?>? ElementActionRequested;

    // Supersample bounds for the output frame. We render the tree at canvasDIP × outputScale so the
    // webview can display the frame at its logical DIP size and stay crisp on a HiDPI display. 1.0 =
    // never below logical size; 2.0 covers the common 125–200% display range without ballooning frame
    // size. The client requests a scale (its devicePixelRatio); we clamp it here.
    private const double MinOutputScale = 1.0;
    private const double MaxOutputScale = 2.0;

    /// <summary>DPI scale of the render window (physical px per DIP), e.g. 1.25 at 125%.</summary>
    public double DpiScale => _dpiScale;

    /// <summary>
    /// Stands up the persistent anchor + reusable render windows. Must run on the UI thread.
    /// </summary>
    public void Initialize()
    {
        // BB-005: Window.Activate() below hands the system foreground to these off-screen windows (typed keys in VS
        // were lost). Remember who had it so OnHiddenWindowActivated can give it back.
        _startupForeground = GetForegroundWindow();

        // Anchor: sole purpose is to keep the Application message loop alive for the entire
        // server lifetime, independent of anything we do to the render window.
        _anchor = new Window();
        var anchorHwnd = Win32Interop.GetWindowFromWindowId(_anchor.AppWindow.Id);
        HideFromSwitchers(_anchor);
        SetToolWindowStyle(anchorHwnd);
        SetCloaked(anchorHwnd, true);
        _anchor.AppWindow.Move(new PointInt32(-32000, -32000));
        _anchor.Activated += (_, e) => OnHiddenWindowActivated(anchorHwnd, e);
        _anchor.Activate();

        // Reusable render window: cloaked + parked off-screen, activated once, kept warm.
        _renderWindow = new Window();
        var renderHwnd = Win32Interop.GetWindowFromWindowId(_renderWindow.AppWindow.Id);
        _renderHwnd = renderHwnd;
        HideFromSwitchers(_renderWindow);
        SetToolWindowStyle(renderHwnd);
        SetCloaked(renderHwnd, true);
        SetResizeFill(renderHwnd);
        _dpiScale = GetDpiForWindow(renderHwnd) / 96.0;
        _renderWindow.AppWindow.Move(new PointInt32(-32000, -32000));
        _renderWindow.AppWindow.Resize(new SizeInt32(800, 600));
        _renderWindow.Activated += (_, e) => OnHiddenWindowActivated(renderHwnd, e);
        _renderWindow.Activate();

        App.Log($"RenderHost ready (anchor + warm render window; dpiScale {_dpiScale:0.##}).");
    }

    private IntPtr _startupForeground;

    /// <summary>
    /// An off-screen top-level window (the anchor, or the render window while it isn't reparented into the IDE)
    /// must never hold the foreground: return it to the window that had it when the surface started.
    /// </summary>
    private void OnHiddenWindowActivated(IntPtr hwnd, WindowActivatedEventArgs e)
    {
        try
        {
            var prev = _startupForeground;
            if (e.WindowActivationState == WindowActivationState.Deactivated ||
                (GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_CHILD) != 0 ||
                GetForegroundWindow() != hwnd || prev == IntPtr.Zero || prev == hwnd || !IsWindow(prev))
            {
                return;
            }

            if (SetForegroundWindow(prev))
            {
                App.Log("Returned the foreground to the IDE after a hidden window activated.");
            }
        }
        catch (Exception ex) { App.Log($"Foreground hand-back failed: {ex.Message}"); }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    /// <summary>
    /// The design-time XAML cleaning hook (S4 §10). Delegates to <see cref="XamlCleaner"/> to turn a
    /// real project document (with <c>x:Class</c>, <c>{x:Bind}</c>, event handlers, <c>d:</c>/<c>mc:</c>
    /// design attributes, …) into markup the runtime <c>XamlReader.Load</c> accepts. The application
    /// resource-scope key resolver (Layer 2) is passed through so the cleaner can distinguish a resolvable
    /// <c>{StaticResource}</c> from a genuinely-undefined one.
    /// </summary>
    internal static string CleanXaml(string xaml, ISet<string>? forcePlaceholderTypes = null, bool sampleData = false, SampleTypeModel? sampleTypes = null, IList<ChartFixup>? chartFixups = null, ISet<string>? missingFrameworkTypes = null, bool designValues = true, ISet<string>? designPromotions = null, PageDictionaries? pageDictionaries = null, UidStrings? uidStrings = null)
    {
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        var unmapped = new SortedSet<string>(StringComparer.Ordinal);
        var designSized = new HashSet<string>(StringComparer.Ordinal);
        var forcedSwaps = new SortedSet<string>(StringComparer.Ordinal);
        XamlCleaner.ProviderTypeResolver ??= ProviderUnderlyingType;
        var cleaned = XamlCleaner.Clean(xaml, App.ResourceKeyResolver, ProviderMapsFullName, forcePlaceholderTypes, sampleData, missing, unmapped, sampleTypes, chartFixups, missingFrameworkTypes, designSized, designValues, designPromotions, pageDictionaries is null ? null : pageDictionaries.Resolve, forcedSwaps, uidStrings is null ? null : uidStrings.Get);
        LastMissingKeys = missing.ToArray();
        LastUnmappedTypes = unmapped.ToArray();
        LastPlaceholderTypes = forcedSwaps.ToArray();
        LastDesignSizedRoot = designSized;
        LastNewerTypes = missingFrameworkTypes is { Count: > 0 } ? missingFrameworkTypes.OrderBy(t => t, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        // WS2-F5: name keys the preview can't resolve (e.g. added in App.xaml.cs), once per distinct set.
        var summary = string.Join(", ", missing);
        if (missing.Count > 0 && summary != _lastMissingKeys)
        {
            App.Log($"Unresolved resource key(s) (defined in code or outside App.xaml?): {summary}");
        }
        _lastMissingKeys = summary;
        return cleaned;
    }

    private static string? _lastMissingKeys;

    /// <summary>Resource keys the most recent clean could not resolve (reported to the client with each render).</summary>
    internal static string[] LastMissingKeys { get; private set; } = Array.Empty<string>();

    /// <summary>Custom types the most recent clean had to placeholder/drop because nothing could map them.</summary>
    internal static string[] LastUnmappedTypes { get; private set; } = Array.Empty<string>();

    /// <summary>Custom types the most recent clean placeholdered although they map (heavy or throwing constructor).</summary>
    internal static string[] LastPlaceholderTypes { get; private set; } = Array.Empty<string>();

    private static readonly List<string> _placeholderReasons = new();

    /// <summary>BB-015: why the safety net placeholdered controls in the most recent parse ("Type threw Ex: message").</summary>
    internal static string[] LastPlaceholderReasons => _placeholderReasons.ToArray();

    /// <summary>Root dimensions ("Width"/"Height") the most recent clean took from <c>d:</c> markup; a device preset overrides these.</summary>
    internal static IReadOnlySet<string> LastDesignSizedRoot { get; private set; } = new HashSet<string>();

    /// <summary>
    /// True when the most recent render dropped the page's <c>d:</c> design values because the page failed to load
    /// with them (e.g. <c>d:Width="abc"</c>). The app ignores them, so the preview renders without them and says so.
    /// </summary>
    internal static bool LastDesignValuesSkipped { get; private set; }

    /// <summary>
    /// WinUI types the page uses that this host's WinUI doesn't have (a newer WinAppSDK added them), which the
    /// most recent clean left out. Lets the client say a version-matched host would render them.
    /// </summary>
    internal static string[] LastNewerTypes { get; private set; } = Array.Empty<string>();

    private static HashSet<string>? _winUiTypeNames;

    /// <summary>
    /// True when this host's WinUI has a public <c>Microsoft.UI.Xaml.*</c> type named <paramref name="simpleName"/>.
    /// Errs on true when the projection can't be enumerated, so a type is never wrongly treated as missing.
    /// </summary>
    private static bool HostWinUiHas(string simpleName)
    {
        try
        {
            _winUiTypeNames ??= typeof(UIElement).Assembly.GetExportedTypes()
                .Where(t => t.Namespace?.StartsWith("Microsoft.UI.Xaml", StringComparison.Ordinal) == true)
                .Select(t => t.Name)
                .ToHashSet(StringComparer.Ordinal);
            return _winUiTypeNames.Count == 0 || _winUiTypeNames.Contains(simpleName);
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>
    /// True when <paramref name="simpleName"/> is a real WinUI type that this host's WinUI lacks, i.e. one a newer
    /// WinAppSDK added. An unknown name such as a typo is false, so it stays a XAML error instead of being
    /// quietly left out.
    /// </summary>
    internal static bool IsNewerWinUiType(string simpleName) =>
        !HostWinUiHas(simpleName) && KnownWinUiTypes.Contains(simpleName);

    /// <summary>
    /// WS2-F6: when true, <c>{x:Bind}</c> text properties render a placeholder and bound lists get dummy
    /// rows (see <see cref="SampleListFiller"/>). Set by the client's <c>sampleData</c> message field.
    /// </summary>
    public bool SampleData { get; set; } = true;

    private string? _documentPath;

    /// <summary>Path of the XAML file being previewed (from the client); locates the project source the sample values are typed from. Null: name-based values.</summary>
    public string? DocumentPath
    {
        get => _documentPath;
        set
        {
            _documentPath = value;
            if (_design is not null)
            {
                _design.DocumentPath = value;
            }
        }
    }

    /// <summary>
    /// Rule 7 (T2) predicate for <see cref="XamlCleaner"/>: true when the runtime provider chain that
    /// <see cref="XamlReader.Load"/> consults (<see cref="Application.Current"/>, which implements
    /// <see cref="IXamlMetadataProvider"/>) maps <paramref name="fullName"/>. Because this is the exact
    /// resolver <c>XamlReader.Load</c> uses, "not mapped" means "Load would fail with type-not-found",
    /// so the cleaner can safely substitute the unmappable element. A provider-mapped custom control
    /// (a user app's own control) returns true and is preserved so it renders for real.
    /// </summary>
    private static bool ProviderMapsFullName(string fullName)
    {
        try
        {
            return (Application.Current as IXamlMetadataProvider)?.GetXamlType(fullName) is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The CLR type the provider chain maps <paramref name="fullName"/> to. Asking loads a dependency's projection
    /// assembly (e.g. Win2D's) that nothing has touched yet, so the cleaner can see the type's events.
    /// </summary>
    private static Type? ProviderUnderlyingType(string fullName)
    {
        try
        {
            return (Application.Current as IXamlMetadataProvider)?.GetXamlType(fullName)?.UnderlyingType;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Parses <paramref name="rawXaml"/> at runtime, hosts it in the warm off-screen window,
    /// and captures it to a JPEG at (contentDIP × <paramref name="scale"/>) pixels. Never
    /// throws for document problems — categorises them into a <see cref="RenderResult"/> with
    /// a <c>parse</c>/<c>activation</c>/<c>render</c> phase so the caller can report and keep
    /// serving. Must run on the UI thread.
    /// </summary>
    public async Task<RenderResult> RenderAsync(string rawXaml, double width, double height, double scale, RenderTimings? timings = null)
    {
        if (_renderWindow is null)
        {
            return RenderResult.Fail("render", "RenderHost not initialized.");
        }

        if (width <= 0) width = 800;
        if (height <= 0) height = 600;
        if (scale <= 0) scale = 1.0;

        long tTotal = Stopwatch.GetTimestamp();

        // ---------------- parse / activation phase ----------------
        var (root, phase, message, line, column) = TryParseRoot(rawXaml, timings);
        if (root is null)
        {
            // P1: a structurally non-designable root (ResourceDictionary, Window, VS template placeholder)
            // is reported as a DISTINCT NonPage status, not a generic failure, so the previewer shows a
            // sensible message and an oracle need not count these non-pages as broken previews.
            return phase == NonPagePhase
                ? RenderResult.NonPage(message!)
                : RenderResult.Fail(phase!, message!, line, column);
        }

        // ---------------- render phase ----------------
        try
        {
            var result = await RenderElementAsync(root, width, height, scale, timings);
            if (timings is not null)
            {
                timings.TotalMs = ElapsedMs(tTotal);
                timings.FrameBytes = result.Image?.Length ?? 0;
            }
            return result;
        }
        catch (Exception ex)
        {
            App.Log($"Render error: {Flatten(ex)}");
            return RenderResult.Fail("render", Flatten(ex));
        }
        finally
        {
            // Release the user's tree from the warm window so it doesn't linger between frames.
            _renderWindow.Content = null;
        }
    }

    /// <summary>
    /// Shared design-time parse: clean the markup then <see cref="XamlReader.Load"/> it, categorising
    /// any failure into a <c>(phase, message, line, column)</c> exactly as the render path reports it.
    /// Returns a non-null <c>root</c> on success; otherwise the phase/message describe the failure.
    /// Used by both the image path (<see cref="RenderAsync"/>) and the native path
    /// (<see cref="HostLiveAsync"/>) so their error semantics stay identical.
    /// </summary>
    private (FrameworkElement? root, string? phase, string? message, int? line, int? column) TryParseRoot(
        string rawXaml, RenderTimings? timings = null)
    {
        LastMissingKeys = Array.Empty<string>();
        LastUnmappedTypes = Array.Empty<string>();
        LastPlaceholderTypes = Array.Empty<string>();
        _placeholderReasons.Clear();
        LastNewerTypes = Array.Empty<string>();
        LastDesignSizedRoot = new HashSet<string>();
        LastDesignValuesSkipped = false;
        try
        {
            // BB-044: XamlReader.Load throws ArgumentException on "" and crashes the process natively on
            // whitespace-only text, so an empty buffer is reported as a non-page instead of being loaded.
            if (string.IsNullOrWhiteSpace(rawXaml))
            {
                App.Log("NONPAGE: empty document.");
                return (null, NonPagePhase, "The file is empty. Add a Page or UserControl to preview it.", null, null);
            }

            // BB-011: preview a Window's content (as a UserControl) instead of refusing it.
            // BB-043: name problems are checked on the user's own text first so line numbers match their file.
            foreach (var issue in XamlCleaner.NameIssues(rawXaml))
            {
                App.Log("NAME: " + issue);
                _placeholderReasons.Add(issue);
            }
            if (XamlCleaner.WindowRootAsUserControl(rawXaml) is { } windowContent)
            {
                App.Log("WINDOW-ROOT: previewing the Window's content as a UserControl.");
                rawXaml = windowContent;
            }

            // P1 (non-page classification): a structurally non-designable root — a ResourceDictionary
            // (styles/themes/control-template dictionary), a Window/WindowEx that couldn't be rewritten above, or a
            // Visual Studio project-template placeholder ($safeprojectname$, never a resolvable type) — is
            // not a broken preview, it is simply not a designable page. Detect it from the markup up front
            // and return a DISTINCT NonPage status so the previewer shows a sensible message and an oracle
            // stops scoring these as failures. Cheap + defensive; fires ONLY on non-visual roots, so every
            // real Page/UserControl/Control is completely unaffected (certified default path untouched).
            var nonPageReason = ClassifyNonDesignableMarkup(rawXaml);
            if (nonPageReason is not null)
            {
                App.Log($"NONPAGE: {nonPageReason}");
                return (null, NonPagePhase, nonPageReason, null, null);
            }

            long tClean = Stopwatch.GetTimestamp();

            // Layer 2 (T2) instantiation-throw safety net. If a RESOLVED control throws in its
            // constructor at XamlReader.Load (hardware access, heavy DI, a bad .xbf, …), identify it,
            // force it to a placeholder, and re-clean + retry — so one throwing control does not fail the
            // whole page. Also recovers a "type 'X' was not found" that survived Rule 7 (the provider
            // claimed to map it but Load could not construct it) by placeholdering X. Bounded so a
            // pathological page cannot loop; hanging constructors are avoided earlier by the cleaner's
            // pre-swap list (a hang can never reach a catch).
            HashSet<string>? forced = null;
            // WinUI types this host lacks (newer WinAppSDK), found one Load failure at a time.
            HashSet<string>? missingFramework = null;
            // Bounded wait: a cold project parse that runs long finishes in the background for the next render.
            // Also fetch when the root has a prefix (e.g. <local:ItemsPageBase>) so Rule 1b can rebase custom
            // roots from source even when SampleData is off and the user assembly isn't loaded.
            var sampleTypes = SampleData || XamlCleaner.HasPrefixedRoot(rawXaml)
                ? SampleTypeModel.ForDocument(DocumentPath, TimeSpan.FromSeconds(3))
                : null;
            const int maxSafetyNetRetries = 5;
            // d: values (d:Text, d:Background, …) apply with Sample data on; dropped once if the page won't load with them.
            var designValues = SampleData;
            var pageDictionaries = PageDictionaries.For(DocumentPath);
            var uidStrings = UidStrings.For(DocumentPath);
            for (int attempt = 0; ; attempt++)
            {
                var chartFixups = new List<ChartFixup>();
                var designPromotions = new HashSet<string>(StringComparer.Ordinal);
                var xaml = CleanXaml(rawXaml, forced, SampleData, sampleTypes, chartFixups, missingFramework, designValues, designPromotions, pageDictionaries, uidStrings);
                if (attempt == 0 && timings is not null) timings.CleanMs = ElapsedMs(tClean);

                object? parsed;
                long tParse = Stopwatch.GetTimestamp();
                var ctorWatch = new CtorThrowWatch();
                try
                {
                    parsed = XamlReader.Load(xaml);
                }
                catch (Exception ex)
                {
                    // Runs BEFORE the parse/activation split because WinUI sometimes wraps a constructor
                    // throw (or a late type-resolution failure) in a XamlParseException. Only a
                    // recoverable offender we have not already retired triggers a retry. WinUI usually
                    // drops the managed exception at the native boundary (an opaque "text associated with
                    // this error code could not be found"), so the first-chance watch is the main source.
                    // A WinUI (default-xmlns) type this host's WinUI doesn't have: the page targets a newer
                    // WinAppSDK. Leave it out and retry; Rule 7 never touches default-xmlns elements otherwise.
                    // Only names on the known WinUI list qualify, so a typo still falls through to a XAML error.
                    // Its own budget, so a page using several newer types still gets the custom-type retries.
                    // WinUI can repeat an earlier failure's text with the new failure's position, so a "not
                    // found" for a type already left out is stale: neither an offender nor a usable message.
                    var missingType = ExtractMissingTypeName(ex);
                    var staleText = missingType is not null && missingFramework?.Contains(missingType) == true;
                    if (!staleText && missingType is not null && IsNewerWinUiType(missingType) &&
                        Regex.IsMatch(rawXaml, "<" + Regex.Escape(missingType) + @"[\s/>]") &&
                        (missingFramework?.Count ?? 0) < maxSafetyNetRetries &&
                        (missingFramework ??= new(StringComparer.Ordinal)).Add(missingType))
                    {
                        App.Log($"SAFETY-NET: '{missingType}' isn't in this host's WinUI (newer WinAppSDK?) — leaving it out and retrying.");
                        continue;
                    }

                    var offender = staleText ? ctorWatch.Offender : ExtractRecoverableOffender(ex) ?? ctorWatch.Offender;
                    if (attempt < maxSafetyNetRetries && offender is not null &&
                        (forced ??= new(StringComparer.Ordinal)).Add(offender))
                    {
                        if (offender == ctorWatch.Offender && ctorWatch.OffenderMessage is { } why)
                        {
                            _placeholderReasons.Add($"{offender} threw {why}");
                        }
                        App.Log($"SAFETY-NET: '{offender}' failed at Load — placeholdering and retrying.");
                        continue;
                    }

                    var (l, c) = ExtractLineColumn(ex);
                    // WinUI reports positions in the cleaned document; point at the user's file instead.
                    if (l is int cl && c is int cc && XamlErrorText.MapToSource(xaml, rawXaml, cl, cc) is var (ml, mc))
                    {
                        (l, c) = (ml, mc);
                    }

                    // A d: value the app never uses may be what broke the page (d:Width="abc", a d:Background resource
                    // that isn't in scope, …): render once more without d: values rather than fail on design-only markup.
                    if (designValues && designPromotions.Count > 0)
                    {
                        App.Log($"SAFETY-NET: Load failed with d: values ({string.Join(", ", designPromotions)}) — retrying without them. {Flatten(ex)}");
                        designValues = false;
                        LastDesignValuesSkipped = true;
                        continue;
                    }

                    // Backstop: an opaque failure (no position, no identifiable constructor) is most likely
                    // user code in some custom control, and a named offender past the per-type budget is too.
                    // Retire every custom element once rather than fail the page; a positioned markup error
                    // with no offender is reported as-is. ForceAll is added at most once, so this terminates.
                    if (attempt <= maxSafetyNetRetries && (offender is not null || (l is null && c is null)) &&
                        (forced ??= new(StringComparer.Ordinal)).Add(XamlCleaner.ForceAllCustomTypes))
                    {
                        App.Log(offender is not null
                            ? $"SAFETY-NET: '{offender}' still failing after {attempt} retries — placeholdering all custom controls and retrying."
                            : $"SAFETY-NET: unidentified Load failure ({Flatten(ex)}) — placeholdering all custom controls and retrying.");
                        continue;
                    }

                    if (IsParseException(ex))
                    {
                        App.Log($"Render parse error: {Flatten(ex)}");
                        var message = Flatten(ex);
                        if (XamlErrorText.MalformedXml(rawXaml) is var (xmlMessage, xl, xc))
                        {
                            (message, l, c) = (xmlMessage, xl ?? l, xc ?? c);
                        }
                        else if (staleText)
                        {
                            (message, l, c) = XamlErrorText.Describe(rawXaml, l, c);
                        }
                        else if (XamlErrorText.ChartsHint(message, rawXaml, ChartsResourcesLoaded()) is string chartsHint)
                        {
                            message = chartsHint;
                        }
                        else if (XamlErrorText.Informative(message, rawXaml, xaml) is string useful)
                        {
                            message = useful;
                        }
                        else
                        {
                            (message, l, c) = XamlErrorText.Describe(rawXaml, l, c);
                        }

                        message = XamlErrorText.WithDepthHint(message, rawXaml, Flatten(ex));
                        return (null, "parse", message, l, c);
                    }

                    // A non-markup exception means a type resolved but failed to activate.
                    App.Log($"Render activation error: {Flatten(ex)}");
                    return (null, "activation", XamlErrorText.WithDepthHint(Flatten(ex), rawXaml, Flatten(ex)), l, c);
                }
                finally
                {
                    ctorWatch.Dispose();
                }

                if (timings is not null) timings.ParseMs = ElapsedMs(tParse);

                if (parsed is not FrameworkElement fe)
                {
                    // P1 backstop: a parsed non-FrameworkElement root (ResourceDictionary/Window/Application)
                    // is not a designable page. Classify it distinctly rather than as a generic render error.
                    string reason = parsed switch
                    {
                        ResourceDictionary rd =>
                            $"ResourceDictionary ({rd.Count} resource(s), {rd.MergedDictionaries.Count} merged) is not a designable page.",
                        Window => "Window root is not a designable page. The preview hosts Pages, UserControls, and Controls.",
                        Application => "Application root is not a designable page.",
                        null => "Parsed root is null (empty markup).",
                        _ => $"Parsed root is '{parsed.GetType().FullName}', not a designable page.",
                    };
                    return (null, NonPagePhase, reason, null, null);
                }

                // §51 M1: honor the Blend design namespace's d:DataContext (d:DesignInstance / d:DesignData)
                // so a classic {Binding} page renders real sample data. Never
                // throws — a bad design hint can only fail to add data, never fail an otherwise-good render.
                if (designValues)
                {
                    ApplyDesignTimeData(fe, rawXaml);
                    ApplyNestedDesignTimeData(fe, rawXaml);
                }
                if (SampleData && xaml.Contains(SampleListFiller.TagPrefix, StringComparison.Ordinal))
                {
                    SampleListFiller.Attach(fe);
                }
                if (SampleData)
                {
                    SampleChartFiller.Attach(fe, chartFixups);
                }

                return (fe, null, null, null, null);
            }
        }
        catch (Exception ex)
        {
            return (null, "parse", Flatten(ex), null, null);
        }
    }

    /// <summary>
    /// True when the app's merged resources include the WinAppSDK chart styles (<c>XamlChartsResources</c>), searched
    /// through merged dictionaries. Any failure counts as loaded so no misleading hint is shown.
    /// </summary>
    private static bool ChartsResourcesLoaded()
    {
        static bool Has(ResourceDictionary rd, int depth)
        {
            if (rd.GetType().Name == "XamlChartsResources" || rd.ContainsKey("ChartsControlBackgroundBrush"))
            {
                return true;
            }
            return depth < 8 && rd.MergedDictionaries.Any(m => m is not null && Has(m, depth + 1));
        }
        try
        {
            return Application.Current?.Resources is { } res && Has(res, 0);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// P1: the phase string that marks a <see cref="RenderResult"/>/<see cref="LiveResult"/> as a
    /// structurally non-designable root (ResourceDictionary/Window/template placeholder) rather than a
    /// broken preview — distinct from the "parse"/"activation"/"render" failure phases.
    /// </summary>
    internal const string NonPagePhase = "nonpage";

    /// <summary>
    /// P1 (non-page classification): recognise a root that is not a designable page directly from the
    /// markup, before any activation or parse attempt. Returns a human-readable reason, or null when the
    /// root looks like a real page. Handles the three non-page families the gallery corpus surfaces:
    /// <list type="bullet">
    /// <item>Visual Studio project-template placeholders (<c>$safeprojectname$</c>): the token is never a
    /// resolvable CLR type, so the file is a template stub, not a page.</item>
    /// <item><c>Window</c>/<c>WindowEx</c> roots: a window is not a designable page (the host mounts
    /// pages/controls into its own window).</item>
    /// <item><c>ResourceDictionary</c> roots (styles, themes, control-template dictionaries): a resource
    /// dictionary has no visual root. Caught here (not just post-parse) so a dictionary whose templates
    /// reference unresolvable types is still classified as a non-page rather than a parse error.</item>
    /// </list>
    /// Cheap and fully defensive — any failure returns null (fall through to the normal parse path).
    /// </summary>
    private static string? ClassifyNonDesignableMarkup(string rawXaml)
    {
        if (string.IsNullOrWhiteSpace(rawXaml)) return null;
        try
        {
            if (rawXaml.Contains("$safeprojectname$", StringComparison.Ordinal) ||
                rawXaml.Contains("$ext_safeprojectname$", StringComparison.Ordinal))
            {
                return "Type not found: Visual Studio project-template placeholder ($safeprojectname$), not a real page.";
            }

            var root = RootElementLocalName(rawXaml);
            return root switch
            {
                "ResourceDictionary" =>
                    "ResourceDictionary is not a designable page (a styles/themes/control-template dictionary has no visual root).",
                "Window" or "WindowEx" or "DesktopAcrylicWindow" =>
                    $"Window root ('{root}') is not a designable page. The preview hosts Pages, UserControls, and Controls.",
                "Application" =>
                    "Application root is not a designable page.",
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Best-effort local name of the first real XAML element (skipping the XML declaration, comments and
    /// whitespace), stripped of any namespace prefix. Used only by <see cref="ClassifyNonDesignableMarkup"/>.
    /// </summary>
    private static string? RootElementLocalName(string rawXaml)
    {
        // Drop comments so a "<Foo>" inside a comment can't be mistaken for the root element.
        var stripped = Regex.Replace(rawXaml, "<!--.*?-->", " ", RegexOptions.Singleline);
        var m = Regex.Match(stripped, @"<\s*(?:[\w.]+:)?(?<name>[\w]+)[\s/>]");
        return m.Success ? m.Groups["name"].Value : null;
    }

    /// <summary>
    /// §51 M1: recover the design-time DataContext the cleaner strips (<c>d:DataContext</c> with
    /// <c>{d:DesignInstance}</c>/<c>{d:DesignData}</c>) and assign it to the freshly-parsed root so classic
    /// <c>{Binding}</c> resolves to sample data. Fully defensive — any failure leaves the DataContext unset.
    /// </summary>
    private static void ApplyDesignTimeData(FrameworkElement fe, string rawXaml)
    {
        try
        {
            var spec = DesignTimeData.ExtractRootSpec(rawXaml);
            if (spec is null)
            {
                return;
            }

            string? baseDir = null;
            try
            {
                if (!string.IsNullOrEmpty(Program.UserDllPath))
                {
                    baseDir = Path.GetDirectoryName(Program.UserDllPath);
                }
            }
            catch
            {
                // ignore — baseDir stays null, DesignData falls back to the process base directory
            }

            DesignTimeData.Apply(fe, spec, baseDir);
        }
        catch (Exception ex)
        {
            App.Log($"DTD: hook failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>BB SD2: apply each nested <c>d:DataContext</c> to its element, found by the name the cleaner gave it.</summary>
    private static void ApplyNestedDesignTimeData(FrameworkElement fe, string rawXaml)
    {
        foreach (var (name, spec) in DesignTimeData.ExtractNestedSpecs(rawXaml))
        {
            try
            {
                if (fe.FindName(name) is FrameworkElement target)
                {
                    DesignTimeData.Apply(target, spec, DesignTimeData.BaseDir);
                }
            }
            catch (Exception ex)
            {
                App.Log($"DTD: nested '{name}' failed: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // Fixed default preview canvas (DIP) used when the parsed root declares no explicit/design size.
    // A Page/UserControl normally derives its size from the window/frame; headless we pick a sensible
    // Desktop preview surface rather than stretching to the client's webview viewport.
    private const double DefaultCanvasWidthDip = 1280;
    private const double DefaultCanvasHeightDip = 800;

    /// <summary>One-time guard so the resolved preview-canvas background brush is logged once, not per render.</summary>
    private static bool _canvasBrushLogged;

    private async Task<RenderResult> RenderElementAsync(FrameworkElement root, double width, double height, double scale, RenderTimings? timings)
    {
        var window = _renderWindow!;

        // ---------------- preview-canvas sizing ----------------
        // The incoming width/height is the webview PANEL size, not a design size: it is only a
        // non-authoritative hint here (the webview rescales the JPEG to fit its panel), so we do NOT
        // stretch the canvas to it. Honor an explicit page size when present (Width/Height, which the
        // cleaner also derives from d:DesignWidth/d:DesignHeight); otherwise render on the fixed
        // default preview canvas so content doesn't float or depend on panel size.
        var (canvasW, canvasH) = ResolveCanvasSize(root);

        // Wrap the parsed root in a themed host canvas: a Light-theme surface painted with a real,
        // opaque page background so a transparent Page/UserControl doesn't capture as black. The user
        // root is a child ON TOP of the canvas, so a page that sets its own Background still wins.
        var host = BuildPreviewCanvas(root, canvasW, canvasH, _currentTheme);

        // ---------------- layout phase ----------------
        long tLayout = Stopwatch.GetTimestamp();

        // Size the window client area to the preview canvas so the host lays out at full size.
        window.AppWindow.Resize(new SizeInt32(
            (int)Math.Ceiling(canvasW * _dpiScale) + 16,
            (int)Math.Ceiling(canvasH * _dpiScale) + 16));

        window.Content = host;

        // Let the tree load, then let layout + a few compositor frames settle.
        await WaitForLoadedAsync(host, timeoutMs: 4000);
        host.UpdateLayout();
        await PumpFramesAsync(4);

        if (timings is not null) timings.LayoutMs = ElapsedMs(tLayout);

        // ---------------- capture phase ----------------
        // Supersample: render the tree at the requested output density (canvas DIP × outputScale) so
        // text and edges stay crisp when the webview displays the frame at its logical DIP size on a
        // HiDPI display. The sized RenderAsync overload re-rasterizes the visual at the target pixel
        // size (true supersample), independent of the render window's own monitor DPI.
        double outputScale = Math.Clamp(scale <= 0 ? 1.0 : scale, MinOutputScale, MaxOutputScale);
        int superW = Math.Max(1, (int)Math.Ceiling(canvasW * outputScale));
        int superH = Math.Max(1, (int)Math.Ceiling(canvasH * outputScale));

        // Capture the HOST (not the user root) so the themed background + Light theme are in-frame.
        long tCapture = Stopwatch.GetTimestamp();
        var (pixels, srcW, srcH) = await CaptureRtbAsync(host, superW, superH, timings);
        if (srcW <= 0 || srcH <= 0)
        {
            return RenderResult.Fail("render", $"RenderTargetBitmap produced an empty {srcW}x{srcH} bitmap.");
        }
        if (timings is not null) timings.CaptureMs = ElapsedMs(tCapture);

        // ---------------- encode phase ----------------
        // Encode losslessly (PNG) at the captured supersampled size — no chroma subsampling or lossy
        // ringing around text/edges, and no downscale here (the webview shows it at the logical DIP
        // size, mapping the dense pixels 1:1 to device pixels).
        int dipW = Math.Max(1, (int)Math.Round(canvasW));
        int dipH = Math.Max(1, (int)Math.Round(canvasH));
        long tEncode = Stopwatch.GetTimestamp();
        var png = await EncodePngAsync(pixels, srcW, srcH);
        if (timings is not null) timings.EncodeMs = ElapsedMs(tEncode);

        // Skip the per-render log on the benchmark path (timings != null) so its file I/O never
        // lands inside a timed region and the ≥40-iteration loop stays quiet.
        if (timings is null)
        {
            App.Log($"    rendered {srcW}x{srcH} px (canvas {dipW}x{dipH} dip, output scale {outputScale:0.##}), {png.Length} bytes PNG");
        }
        return RenderResult.Ok(png, srcW, srcH, dipW, dipH);
    }

    /// <summary>
    /// Chooses the preview-canvas size (DIP). Honors an explicit root <see cref="FrameworkElement.Width"/>/
    /// <see cref="FrameworkElement.Height"/> (the cleaner maps <c>d:DesignWidth</c>/<c>d:DesignHeight</c>
    /// onto these) so a page renders at its own size; each dimension that is unset falls back to the
    /// fixed default canvas. The incoming client viewport is intentionally ignored.
    /// </summary>
    private (double width, double height) ResolveCanvasSize(FrameworkElement root)
    {
        // A device-size preset (SetCanvasSize) sets the window size. A design-only root size (from d:) is cleared
        // so the page stretches to the preset like it would in a resized window; a real Width/Height is how the
        // app behaves at any window size, so it stays and the page sits centered on the preset canvas.
        if (_sizeOverride is { } o && o.w > 0 && o.h > 0)
        {
            var design = LastDesignSizedRoot;
            if (design.Contains("Width")) root.Width = double.NaN;
            if (design.Contains("Height")) root.Height = double.NaN;
            var fixedDims = new List<string>();
            if (!double.IsNaN(root.Width) && root.Width > 0) fixedDims.Add($"Width {root.Width:0.##}");
            if (!double.IsNaN(root.Height) && root.Height > 0) fixedDims.Add($"Height {root.Height:0.##}");
            if (fixedDims.Count > 0)
            {
                App.Log($"    preset {o.w:0.##}x{o.h:0.##}: page keeps its fixed {string.Join(" and ", fixedDims)}");
            }
            return (o.w, o.h);
        }
        double w = (!double.IsNaN(root.Width) && root.Width > 0) ? root.Width : DefaultCanvasWidthDip;
        double h = (!double.IsNaN(root.Height) && root.Height > 0) ? root.Height : DefaultCanvasHeightDip;
        return (w, h);
    }

    /// <summary>
    /// Builds the themed host canvas: a <see cref="Grid"/> forced to <paramref name="theme"/> and filled
    /// with the app page background — <c>ApplicationPageBackgroundThemeBrush</c> resolved for that theme,
    /// with a modern WinUI opaque page brush and finally a neutral as fallbacks. The user root is added as a
    /// child (default Stretch alignment) so it lays out on top of the canvas, centered when it declares an
    /// intrinsic size; a root that sets its own Background paints over it.
    /// </summary>
    private static Grid BuildPreviewCanvas(FrameworkElement root, double width, double height, ElementTheme theme)
    {
        // Build via markup so the {ThemeResource} background resolves against the host's OWN RequestedTheme
        // (rather than the app/OS theme) — Light by default, or the user-chosen preview theme. Try the
        // requested legacy brush first, then the modern WinUI 3 opaque page brush, then a literal neutral.
        string source = "ApplicationPageBackgroundThemeBrush";
        Grid? host = TryBuildThemedCanvas(source, theme);
        bool literalFallback = false;
        if (host is null) { source = "SolidBackgroundFillColorBaseBrush"; host = TryBuildThemedCanvas(source, theme); }
        if (host is null)
        {
            literalFallback = true;
            source = "neutral (literal fallback)";
            host = new Grid
            {
                RequestedTheme = theme,
                Background = BuildLiteralFallbackBrush(theme),
            };
        }

        if (!_canvasBrushLogged)
        {
            _canvasBrushLogged = true;
            App.Log($"Preview-canvas background brush: {source} ({theme} theme).");
        }

        host.RequestedTheme = theme;
        if (literalFallback)
        {
            host.Tag = LiteralFallbackCanvasTag;
        }
        host.Width = width;
        host.Height = height;
        // Anchor the fixed-size canvas top-left. In the image path the window is sized exactly to the
        // canvas so this is a no-op, but in the native path the client resizes the reparented window to
        // fill the tool-window pane; top-left anchoring then yields a natural 1:1 viewport onto the
        // canvas (page origin at the pane's top-left, overflow clipped) rather than a centered crop.
        host.HorizontalAlignment = HorizontalAlignment.Left;
        host.VerticalAlignment = VerticalAlignment.Top;
        host.Children.Add(root);
        // Sample-data chart lines draw in a layer above the page, never inside the app's own elements.
        if (SampleChartFiller.CreateOverlay(root) is { } overlay)
        {
            host.Children.Add(overlay);
        }
        return host;
    }

    /// <summary>
    /// Attempts to build a <paramref name="theme"/>-themed <see cref="Grid"/> whose Background is
    /// <c>{ThemeResource <paramref name="themeBrushKey"/>}</c>. Returns null if the key doesn't resolve
    /// (the caller then tries the next fallback).
    /// </summary>
    private static Grid? TryBuildThemedCanvas(string themeBrushKey, ElementTheme theme)
    {
        try
        {
            var host = (Grid)XamlReader.Load(
                "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                $"RequestedTheme=\"{theme}\" " +
                $"Background=\"{{ThemeResource {themeBrushKey}}}\" />");
            return host.Background is null ? null : host;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The default live-path capture: <see cref="RenderTargetBitmap"/> renders the element at the
    /// window's rasterization (DPI) scale, then <see cref="RenderTargetBitmap.GetPixelsAsync"/> reads
    /// the composed pixels back GPU→CPU. Rendered twice because the first pass on freshly-shown
    /// content can occasionally return empty.
    /// </summary>
    private async Task<(byte[] pixels, int width, int height)> CaptureRtbAsync(FrameworkElement root, int targetW, int targetH, RenderTimings? timings = null)
    {
        var rtb = new RenderTargetBitmap();

        long t = Stopwatch.GetTimestamp();
        await rtb.RenderAsync(root, targetW, targetH);
        if (timings is not null) timings.CaptureRender1Ms = ElapsedMs(t);

        t = Stopwatch.GetTimestamp();
        await PumpFramesAsync(1);
        if (timings is not null) timings.CaptureSettleMs = ElapsedMs(t);

        t = Stopwatch.GetTimestamp();
        await rtb.RenderAsync(root, targetW, targetH);
        if (timings is not null) timings.CaptureRender2Ms = ElapsedMs(t);

        int srcW = rtb.PixelWidth;
        int srcH = rtb.PixelHeight;
        if (srcW <= 0 || srcH <= 0)
        {
            return (Array.Empty<byte>(), srcW, srcH);
        }

        t = Stopwatch.GetTimestamp();
        var pixels = (await rtb.GetPixelsAsync()).ToArray();
        if (timings is not null) timings.CaptureReadbackMs = ElapsedMs(t);
        return (pixels, srcW, srcH);
    }

    /// <summary>High-resolution elapsed milliseconds since a <see cref="Stopwatch.GetTimestamp"/> tick.</summary>
    internal static double ElapsedMs(long startTicks) =>
        (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;

    // ---- S5 Part 2: Windows.Graphics.Capture (WGC) probe support ---------------------------
    // These hooks let the --wgc benchmark (SurfaceBenchmarks builds only) attempt a DXGI/DWM screen-capture
    // path against the SAME warm render window the RTB path uses, and toggle the window state (cloak /
    // on-screen) that WGC composition may require. RTB stays the default live-path capture regardless.

    /// <summary>
    /// The warm render window's top-level HWND — what WGC's <c>CreateForWindow</c> needs, and what the
    /// native reparent path hands to the IDE client. Uses the value cached at creation so it stays valid
    /// even after the client turns the window into a <c>WS_CHILD</c> (which nulls <c>Window.AppWindow</c>).
    /// </summary>
    internal IntPtr RenderWindowHwnd =>
        _renderHwnd != IntPtr.Zero
            ? _renderHwnd
            : (_renderWindow is null ? IntPtr.Zero : Win32Interop.GetWindowFromWindowId(_renderWindow.AppWindow.Id));

#if SURFACE_BENCHMARKS
    /// <summary>Toggle the render window's DWM cloak (Part 2 tests whether WGC can capture it cloaked).</summary>
    internal void SetRenderWindowCloaked(bool cloaked)
    {
        if (_renderWindow is not null) SetCloaked(RenderWindowHwnd, cloaked);
    }

    /// <summary>Move the render window (tests off-screen vs on-screen WGC composition).</summary>
    internal void MoveRenderWindow(int x, int y) =>
        _renderWindow?.AppWindow.Move(new PointInt32(x, y));

    /// <summary>
    /// Parse + host <paramref name="rawXaml"/> in the warm window and settle layout, but — unlike
    /// <see cref="RenderAsync"/> — LEAVE the content mounted so an external capturer (WGC) can compose
    /// and grab it. Returns the mounted root (or null on parse/type failure).
    /// </summary>
    internal async Task<FrameworkElement?> HostContentAsync(string rawXaml, double width, double height)
    {
        if (_renderWindow is null) return null;
        if (width <= 0) width = 800;
        if (height <= 0) height = 600;

        FrameworkElement root;
        try
        {
            var xaml = CleanXaml(rawXaml);
            if (XamlReader.Load(xaml) is not FrameworkElement fe) return null;
            root = fe;
        }
        catch { return null; }

        _renderWindow.AppWindow.Resize(new SizeInt32(
            (int)Math.Ceiling(width * _dpiScale) + 16,
            (int)Math.Ceiling(height * _dpiScale) + 16));
        _renderWindow.Content = root;
        await WaitForLoadedAsync(root, timeoutMs: 4000);
        root.UpdateLayout();
        await PumpFramesAsync(4);
        return root;
    }

    /// <summary>
    /// RTB-capture the currently-hosted <paramref name="root"/> (single settled pass + readback) for
    /// an apples-to-apples comparison against WGC while the SAME content stays mounted. Returns raw
    /// BGRA8 pixels plus the render-pass and GPU→CPU readback sub-timings.
    /// </summary>
    internal async Task<(byte[] pixels, int width, int height, double renderMs, double readbackMs)> CaptureHostedRtbAsync(FrameworkElement root)
    {
        var rtb = new RenderTargetBitmap();
        long t = Stopwatch.GetTimestamp();
        await rtb.RenderAsync(root);
        double renderMs = ElapsedMs(t);
        int w = rtb.PixelWidth, h = rtb.PixelHeight;
        if (w <= 0 || h <= 0) return (Array.Empty<byte>(), w, h, renderMs, 0);
        t = Stopwatch.GetTimestamp();
        var pixels = (await rtb.GetPixelsAsync()).ToArray();
        double readbackMs = ElapsedMs(t);
        return (pixels, w, h, renderMs, readbackMs);
    }

    /// <summary>Encode BGRA8 pixels to JPEG with the same encoder as the live path (WGC/RTB encode parity).</summary>
    internal static Task<byte[]> EncodeJpegPublicAsync(byte[] bgra, int width, int height) =>
        EncodeJpegAsync(bgra, width, height, width, height);

    /// <summary>Unmount whatever is hosted (restore the between-frames idle state).</summary>
    internal void ClearRenderContent()
    {
        _design?.Detach();
        _design = null;
        if (_renderWindow is not null) _renderWindow.Content = null;
    }
#endif

    /// <summary>
    /// Toggle design (select) vs interact mode for the mounted preview surface (plan §41). Design mode
    /// intercepts pointer input so a click selects an element; interact mode passes input to the live
    /// content. Persisted on the host so the next re-host keeps the mode. UI thread only.
    /// </summary>
    internal void SetDesignMode(bool on)
    {
        _designMode = on;
        if (_design is not null)
        {
            _design.DesignMode = on;
        }
    }

    /// <summary>True while one of our own surface flyouts (Zoom, Size, Element Actions) is open. UI thread.</summary>
    internal bool HasOpenSurfaceFlyout => _design?.HasOpenFlyout ?? false;

    /// <summary>
    /// Toggle the layout bounds overlay ("Show Object Boundaries") on the mounted preview surface.
    /// Persisted on the host so the next re-host keeps the overlay state. UI thread only.
    /// </summary>
    internal void SetShowBounds(bool on)
    {
        _showBounds = on;
        if (_design is not null)
        {
            _design.ShowBounds = on;
        }
    }

    private const string LiteralFallbackCanvasTag = "WinUIXamlPreview.LiteralFallbackCanvas";

    private static SolidColorBrush BuildLiteralFallbackBrush(ElementTheme theme)
    {
        bool dark = theme == ElementTheme.Dark
            || (theme == ElementTheme.Default && Application.Current?.RequestedTheme == ApplicationTheme.Dark);
        return new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(0xFF, 0x20, 0x20, 0x20)
            : Microsoft.UI.Colors.WhiteSmoke);
    }

    internal static ElementTheme ParseTheme(string? theme)
    {
        if (string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase))
        {
            return ElementTheme.Dark;
        }
        if (string.Equals(theme, "Default", StringComparison.OrdinalIgnoreCase))
        {
            return ElementTheme.Default;
        }
        return ElementTheme.Light;
    }

    /// <summary>
    /// Update the preview theme in-process. Applies immediately to the mounted native canvas host so
    /// <c>{ThemeResource}</c> brushes and theme dictionaries re-resolve without relaunching the process.
    /// UI thread only.
    /// </summary>
    internal void SetTheme(ElementTheme theme)
    {
        _currentTheme = theme;
        if (_designCanvasHost is not null)
        {
            _designCanvasHost.RequestedTheme = theme;
            if (_designCanvasUsesLiteralFallback)
            {
                _designCanvasHost.Background = BuildLiteralFallbackBrush(theme);
            }
        }
    }

    /// <summary>
    /// Pin the preview canvas to a device-size preset (or <c>null</c> to restore auto — the page's own size /
    /// default canvas). Stored for the next (re)host; the caller re-hosts so the preview surface re-fits the
    /// new board into the pane. UI thread only.
    /// </summary>
    internal void SetCanvasSizeOverride((double w, double h)? size)
    {
        _sizeOverride = size is { } s && s.w > 0 && s.h > 0 ? size : null;
    }

    /// <summary>
    /// Select the element at an authored-tree path in the mounted preview surface (editor caret -> previewer,
    /// plan §41 #2). No-op returning false when no preview surface is mounted or the path doesn't resolve.
    /// UI thread only.
    /// </summary>
    internal bool SelectByPath(string? path) => _design?.SelectByPath(path) ?? false;

    /// <summary>
    /// TEST-ONLY headless pick (bug D3 regression): run the mounted preview surface's pointer-pick logic at
    /// (<paramref name="x"/>, <paramref name="y"/>) in artboard/host DIP coordinates and report the usual
    /// selection. No-op returning false when no preview surface is mounted. UI thread only.
    /// </summary>
    internal bool PickAt(double x, double y) => _design?.PickAt(x, y) ?? false;

    /// <summary>
    /// The custom (non-standard) content-property map for the mounted preview surface's authored tree, keyed by
    /// simple type name (bug D1). Empty when no preview surface is mounted. UI thread only.
    /// </summary>
    internal Dictionary<string, string> CollectContentProps() =>
        _design?.CollectContentProps() ?? new Dictionary<string, string>();

    /// <summary>Apply a live property edit to the element with the given id (Phase C). UI thread only.</summary>
    internal bool SetProperty(int id, string name, string value) => _design?.SetProperty(id, name, value) ?? false;

    private void OnDesignSelectionChanged(DesignSelectionPayload payload) => SelectionChanged?.Invoke(payload);

    private void OnDesignPropsRefreshed(DesignSelectionPayload payload) => PropsRefreshed?.Invoke(payload);

    private void OnDesignViewStateChanged(PreviewSurface.ViewState v) => ViewStateChanged?.Invoke(v);

    private void OnDesignCanvasSizeRequested(double width, double height) => CanvasSizeRequested?.Invoke(width, height);

    private void OnDesignElementActionRequested(string action, string? path) => ElementActionRequested?.Invoke(action, path);

    // ---- Phase B: native HWND reparent (live preview surface) ----------------
    // Instead of RTB→PNG→socket, host the parsed page LIVE in the warm window and hand its HWND to
    // the IDE client, which SetParent()s it into a tool window (zero-copy, real WinUI pixels + input).
    // devenv is .NET-Framework/WPF and cannot load WinUI 3 in-proc, so out-of-proc + reparent is the
    // only native path (mirrors Reactor's cross-process SetParent). The window is sized to the design
    // canvas (surface DPI); the client owns its on-screen placement as a WS_CHILD.

    /// <summary>
    /// Parse + host <paramref name="rawXaml"/> LIVE in the warm window (wrapped in the same themed
    /// Light-theme preview canvas as the image path) and leave it mounted so a client can reparent
    /// <see cref="RenderWindowHwnd"/>. When <paramref name="prepareWindow"/> is true (first entry) the
    /// window is stripped of its border/title bar and un-cloaked; on subsequent live updates it is left
    /// as the client positioned it. No capture/encode — the pixels stay on the GPU-composed window.
    /// </summary>
    internal async Task<LiveResult> HostLiveAsync(string rawXaml, bool prepareWindow, int panePixelW = 0, int panePixelH = 0, PreviewSurface.ViewState? initialView = null)
    {
        if (_renderWindow is null)
        {
            return LiveResult.Fail("render", "RenderHost not initialized.");
        }

        var (root, phase, message, line, column) = TryParseRoot(rawXaml);
        if (root is null)
        {
            // P1: surface a non-designable root (ResourceDictionary/Window/template placeholder) distinctly.
            return phase == NonPagePhase
                ? LiveResult.NonPage(message!)
                : LiveResult.Fail(phase!, message!, line, column);
        }

        var previousCanvasHost = _designCanvasHost;
        var previousLiteralFallback = _designCanvasUsesLiteralFallback;
        PreviewSurface? mountedDesign = null;
        PreviewSurface? replacedDesign = null;
        Grid? mountedStage = null;
        UIElement? mountedRoot = null;
        try
        {
            var window = _renderWindow;
            var (canvasW, canvasH) = ResolveCanvasSize(root);
            var host = BuildPreviewCanvas(root, canvasW, canvasH, _currentTheme);
            _designCanvasHost = host;
            _designCanvasUsesLiteralFallback = ReferenceEquals(host.Tag, LiteralFallbackCanvasTag);

            // Size the window client area to the preview canvas at surface DPI. The client sizes the
            // child to match (pixelWidth/pixelHeight below) so native pixels map 1:1.
            int pixelW = Math.Max(1, (int)Math.Ceiling(canvasW * _dpiScale));
            int pixelH = Math.Max(1, (int)Math.Ceiling(canvasH * _dpiScale));

            if (prepareWindow)
            {
                // First entry (or warm cross-tab adoption of a parked HWND): ensure the window is a normal
                // top-level before touching AppWindow, then size it to the client's pane when known so the
                // design surface fits the canvas to the FINAL viewport here — no visible re-fit jump.
                PrepareRenderWindowForReparent();
                bool havePane = panePixelW > 0 && panePixelH > 0;
                int targetW = havePane ? panePixelW : pixelW;
                int targetH = havePane ? panePixelH : pixelH;
                if (window.AppWindow is { } appWindow)
                {
                    appWindow.Resize(new SizeInt32(targetW, targetH));
                }
                else
                {
                    MoveWindow(RenderWindowHwnd, -32000, -32000, targetW, targetH, false);
                }
            }
            // else: live re-host of an already-reparented window. It is now a WS_CHILD whose geometry is
            // owned by the client/WPF parent — Window.AppWindow is null (Resize would NRE) and a
            // MoveWindow(0,0) here would yank the child to the parent's top-left, fighting WPF's layout.
            // So we touch no geometry: just re-mount content. The client resizes the child itself when the
            // canvas size changed, using the pixelWidth/pixelHeight in the Hwnd reply below.

            // Native path: mount the fixed-size canvas inside the preview surface (plan §41) — a zoom-to-fit
            // Viewbox on a neutral-gray artboard, wrapped with the selection/hover adorner + input overlay.
            // The client resizes the reparented child to fill the tool-window pane (a native HWND can't
            // clip/scroll inside a WPF region — see PreviewControl.xaml), so the Viewbox scales the whole
            // fixed canvas to fit the pane: Uniform + DownOnly = zoom-to-fit that shrinks a too-big page to
            // fit but never upscales past 100%, re-fitting automatically on every pane resize. In design mode
            // the overlay intercepts input for selection; in interact mode it is collapsed so input reaches
            // the live content.
            var design = new PreviewSurface(host, Windows.UI.Color.FromArgb(0xFF, 0x3C, 0x3C, 0x3C), _sizeOverride)
            {
                DesignMode = _designMode,
                ShowBounds = _showBounds,
                DocumentPath = DocumentPath,
            };
            design.SelectionChanged += OnDesignSelectionChanged;
            design.PropsRefreshed += OnDesignPropsRefreshed;
            design.ViewStateChanged += OnDesignViewStateChanged;
            design.CanvasSizeRequested += OnDesignCanvasSizeRequested;
            design.ElementActionRequested += OnDesignElementActionRequested;
            design.FocusRequested += OnDesignFocusRequested;

            // Flicker-free re-host: mount the new surface ON TOP of the previous one (inside a persistent stage
            // grid), invisible, let it lay out + fit/zoom, then reveal it and drop the old one. Replacing
            // window.Content outright showed a blank frame and then the new canvas at 100% before it re-fit.
            // The previous surface's zoom/scroll carries over (a fit-to-pane view stays fit-to-pane).
            var replaced = _design;
            var previous = prepareWindow ? null : replaced;
            if (previous is not null)
            {
                design.InitialView = previous.CaptureViewState();
            }
            else if (initialView is not null)
            {
                design.InitialView = initialView; // same document in a new process (theme swap)
            }
            if (window.Content is not Grid stage || !ReferenceEquals(stage, _liveStage))
            {
                stage = new Grid();
                _liveStage = stage;
                window.Content = stage;
            }
            var newRoot = design.Root;
            bool staged = previous is not null && stage.Children.Count > 0;
            if (staged)
            {
                newRoot.Opacity = 0;
                newRoot.IsHitTestVisible = false;
            }
            else
            {
                stage.Children.Clear();
            }
            stage.Children.Add(newRoot);
            if (replaced is not null)
            {
                replaced.ViewStateChanged -= OnDesignViewStateChanged;
            }
            mountedDesign = design;
            replacedDesign = replaced;
            mountedStage = stage;
            mountedRoot = newRoot;
            _design = design;
            host.UpdateLayout();
            await PumpFramesAsync(4);
            if (replaced is not null)
            {
                DetachDesign(replaced);
            }
            if (staged)
            {
                newRoot.Opacity = 1;
                newRoot.IsHitTestVisible = true;
                for (int i = stage.Children.Count - 1; i >= 0; i--)
                {
                    if (!ReferenceEquals(stage.Children[i], newRoot)) { stage.Children.RemoveAt(i); }
                }
            }

            FidelityNotes.Log(root, App.Log);

            int dipW = Math.Max(1, (int)Math.Round(canvasW));
            int dipH = Math.Max(1, (int)Math.Round(canvasH));
            IntPtr hwnd = RenderWindowHwnd;
            App.Log($"    hosting live {dipW}x{dipH} dip ({pixelW}x{pixelH} px) in hwnd 0x{hwnd.ToInt64():X} (dpiScale {_dpiScale:0.##})");
            return LiveResult.Ok(hwnd, dipW, dipH, pixelW, pixelH, _dpiScale);
        }
        catch (Exception ex)
        {
            if (mountedDesign is not null)
            {
                try { DetachDesign(mountedDesign); } catch { }
                if (mountedStage is not null && mountedRoot is not null)
                {
                    try { mountedStage.Children.Remove(mountedRoot); } catch { }
                }
                if (ReferenceEquals(_design, mountedDesign))
                {
                    _design = replacedDesign;
                    _designCanvasHost = previousCanvasHost;
                    _designCanvasUsesLiteralFallback = previousLiteralFallback;
                    if (replacedDesign is not null)
                    {
                        replacedDesign.ViewStateChanged += OnDesignViewStateChanged;
                    }
                }
            }
            App.Log($"HostLive error: {ex}");
            return LiveResult.Fail("render", Flatten(ex));
        }
    }

    private void DetachDesign(PreviewSurface? surface)
    {
        if (surface is null) return;
        surface.SelectionChanged -= OnDesignSelectionChanged;
        surface.PropsRefreshed -= OnDesignPropsRefreshed;
        surface.ViewStateChanged -= OnDesignViewStateChanged;
        surface.CanvasSizeRequested -= OnDesignCanvasSizeRequested;
        surface.ElementActionRequested -= OnDesignElementActionRequested;
        surface.FocusRequested -= OnDesignFocusRequested;
        surface.Detach();
    }

    /// <summary>
    /// Make the warm render window ready to be reparented into a foreign (IDE) HWND: strip the title
    /// bar + border (so only the preview canvas shows) and un-cloak it so DWM composes its pixels. The
    /// client then <c>SetParent()</c>s <see cref="RenderWindowHwnd"/> and applies <c>WS_CHILD</c>.
    /// </summary>
    internal void PrepareRenderWindowForReparent()
    {
        if (_renderWindow is null) return;
        // A parked warm surface adopted by another tab still has WS_CHILD set from its previous host;
        // strip WS_CHILD before touching AppWindow (which returns null while WS_CHILD is set).
        DetachFromParent();
        if (_renderWindow.AppWindow?.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false;
            p.IsMaximizable = false;
            p.IsMinimizable = false;
        }
        // Un-cloak so DWM composes the window's pixels once the client makes it a WS_CHILD — but do NOT
        // bring it on-screen here. It stays parked off-screen (-32000) as a borderless top-level; the
        // client's SetParent + MoveWindow(0,0) pulls it straight into the tool window. Moving it to the
        // desktop origin first (as we used to) made a borderless window flash at the top-left corner for
        // the cross-process round-trip before the reparent landed.
        SetCloaked(RenderWindowHwnd, false);
    }

    /// <summary>Re-cloak + park the render window off-screen and clear its content (leave native mode).</summary>
    internal void RestoreRenderWindowOffscreen()
    {
        if (_renderWindow is null) return;
        DetachDesign(_design);
        _design = null;
        _designCanvasHost = null;
        _liveStage = null;
        _renderWindow.Content = null;
        SetCloaked(RenderWindowHwnd, true);
        // Re-detach from any foreign parent and drop WS_CHILD so this is a valid top-level window again
        // (AppWindow only works on top-level windows). The client normally SetParent(null)s on teardown,
        // but ordering isn't guaranteed, so do it here defensively before touching AppWindow.
        DetachFromParent();
        try
        {
            _renderWindow.AppWindow.Move(new PointInt32(-32000, -32000));
        }
        catch (Exception ex)
        {
            App.Log($"RestoreRenderWindowOffscreen: AppWindow.Move skipped ({ex.GetType().Name}); parking via Win32.");
            MoveWindow(RenderWindowHwnd, -32000, -32000, 800, 600, false);
        }
    }

    /// <summary>Ensure the render window is a normal top-level again: detach from any parent and strip
    /// <c>WS_CHILD</c> so <c>Window.AppWindow</c> resolves. Safe/no-op if it was never reparented.</summary>
    private void DetachFromParent()
    {
        IntPtr hwnd = RenderWindowHwnd;
        if (hwnd == IntPtr.Zero) return;
        if (GetParent(hwnd) != IntPtr.Zero)
        {
            SetParent(hwnd, IntPtr.Zero);
        }
        long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
        if ((style & WS_CHILD) != 0)
        {
            style &= ~WS_CHILD;
            SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        }
    }

    /// <summary>
    /// Encode BGRA8 pixels to PNG (lossless) — the live-path encoder. No chroma subsampling or lossy
    /// ringing, so text and control edges stay clean. Pixels are already at the target size, so there
    /// is no resample here.
    /// </summary>
    private static async Task<byte[]> EncodePngAsync(byte[] bgraPixels, int width, int height)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            (uint)width,
            (uint)height,
            96,
            96,
            bgraPixels);

        await encoder.FlushAsync();

        var size = (uint)stream.Size;
        using var input = stream.GetInputStreamAt(0);
        using var reader = new DataReader(input);
        await reader.LoadAsync(size);
        var outBytes = new byte[size];
        reader.ReadBytes(outBytes);
        return outBytes;
    }

#if SURFACE_BENCHMARKS
    private static async Task<byte[]> EncodeJpegAsync(byte[] bgraPixels, int srcW, int srcH, int outW, int outH)
    {
        var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            (uint)srcW,
            (uint)srcH,
            96,
            96,
            bgraPixels);

        if (outW != srcW || outH != srcH)
        {
            encoder.BitmapTransform.ScaledWidth = (uint)outW;
            encoder.BitmapTransform.ScaledHeight = (uint)outH;
            encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        await encoder.FlushAsync();

        var size = (uint)stream.Size;
        var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync(size);
        var outBytes = new byte[size];
        reader.ReadBytes(outBytes);
        return outBytes;
    }
#endif

    private static async Task WaitForLoadedAsync(FrameworkElement element, int timeoutMs)
    {
        if (element.IsLoaded)
        {
            return;
        }

        var tcs = new TaskCompletionSource();
        RoutedEventHandler? handler = null;
        handler = (_, _) =>
        {
            element.Loaded -= handler;
            tcs.TrySetResult();
        };
        element.Loaded += handler;

        // Safety net: never let a missed Loaded event wedge the server on one request.
        var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (completed != tcs.Task)
        {
            element.Loaded -= handler;
            App.Log("    (Loaded event timed out; capturing anyway)");
        }
    }

    /// <summary>
    /// Yields through low-priority dispatcher callbacks (with a small real delay) so pending
    /// layout and compositor work completes before capture.
    /// </summary>
    private async Task PumpFramesAsync(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            var tcs = new TaskCompletionSource();
            if (!_dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () => tcs.TrySetResult()))
            {
                tcs.TrySetResult();
            }

            // Yield through a Low-priority turn when idle, but cap the wait: pages with continuous
            // animations/charts or active pointer/resize traffic can starve Low-priority callbacks
            // indefinitely and freeze live re-hosts.
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(50));
            if (completed == tcs.Task)
            {
                await Task.Delay(16); // ~1 frame @ 60Hz
            }
        }
    }

    // ---- exception categorisation --------------------------------------------

    private static bool IsParseException(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is XamlParseException || e is System.Xml.XmlException)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Watches first-chance exceptions on the loading thread for the duration of one <c>XamlReader.Load</c>
    /// and remembers the custom element whose constructor was on the stack. WinUI replaces a constructor
    /// throw with an opaque native error, so this is how the safety net learns which control to retire.
    /// The OUTERMOST user <see cref="DependencyObject"/> constructor wins: that is the element the markup
    /// declared (a nested throw inside a UserControl's own XAML still retires the UserControl). The last
    /// such throw wins so a control that throws and catches internally is superseded by the fatal one.
    /// </summary>
    private sealed class CtorThrowWatch : IDisposable
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;
        private bool _active = true;

        public CtorThrowWatch() => AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;

        public string? Offender { get; private set; }

        /// <summary>BB-015: "ExceptionType: message" of the throw that named <see cref="Offender"/>.</summary>
        public string? OffenderMessage { get; private set; }

        public void Dispose()
        {
            if (!_active) return;
            _active = false;
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChance;
        }

        private void OnFirstChance(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            if (!_active || Environment.CurrentManagedThreadId != _thread) return;
            try
            {
                string? outer = null;
                foreach (var frame in new StackTrace(false).GetFrames())
                {
                    if (frame.GetMethod() is System.Reflection.ConstructorInfo { IsStatic: false } ctor &&
                        ctor.DeclaringType is { } t && IsUserElement(t))
                    {
                        outer = t.Name;
                    }
                }
                if (outer is not null)
                {
                    Offender = outer;
                    var message = (e.Exception.Message ?? string.Empty).Trim();
                    OffenderMessage = message.Length == 0 ? e.Exception.GetType().Name : $"{e.Exception.GetType().Name}: {message}";
                }
            }
            catch
            {
                // Never let diagnostics disturb the load.
            }
        }

        private static bool IsUserElement(Type t)
        {
            if (!typeof(DependencyObject).IsAssignableFrom(t)) return false;
            var ns = t.Namespace ?? string.Empty;
            return !(ns.StartsWith("Microsoft.UI.", StringComparison.Ordinal) ||
                     ns.StartsWith("Windows.", StringComparison.Ordinal) ||
                     ns.StartsWith("WinRT", StringComparison.Ordinal) ||
                     t.Assembly == typeof(RenderHost).Assembly);
        }
    }

    // A constructor stack frame ("at Namespace.Type..ctor(") pinpoints a control that threw during
    // activation; a "type 'X' was not found" message pinpoints a type that survived Rule 7 but Load
    // could still not resolve. Either is recoverable by placeholdering that type and retrying.
    private static readonly Regex CtorFrameRegex =
        new(@"\bat\s+(?<full>[\w.]+)\.\.ctor\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TypeNotFoundRegex =
        new(@"type '(?<full>[^']+)' was not found",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns the SIMPLE name of a control the Layer 2 safety net can retire — a constructor that threw
    /// (identified by a <c>..ctor</c> stack frame) or a type Rule 7 missed (a "type 'X' was not found"
    /// message) — so the cleaner's force-placeholder set can neutralise it on retry. Returns null when
    /// the failure is not recoverable that way (a pure markup / property error), leaving the normal
    /// parse/activation error path to report it. Inspects the innermost exception first so the actual
    /// throw site wins over the outer <c>XamlReader.Load</c> frames.
    /// </summary>
    private static string? ExtractRecoverableOffender(Exception ex)
    {
        var chain = new List<Exception>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            chain.Add(e);
        }

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            if (chain[i].StackTrace is string st)
            {
                var m = CtorFrameRegex.Match(st);
                if (m.Success)
                {
                    return SimpleName(m.Groups["full"].Value);
                }
            }
        }

        var nf = TypeNotFoundRegex.Match(ex.Message ?? string.Empty);
        return nf.Success ? SimpleName(nf.Groups["full"].Value) : null;

        static string SimpleName(string full)
        {
            int dot = full.LastIndexOf('.');
            return dot >= 0 ? full[(dot + 1)..] : full;
        }
    }

    /// <summary>
    /// The simple name from a "type 'X' was not found" failure when X looks like a WinUI type (bare or
    /// <c>Microsoft.UI.Xaml.*</c>) rather than a prefixed/namespaced custom one. Null otherwise.
    /// </summary>
    private static string? ExtractMissingTypeName(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            var m = TypeNotFoundRegex.Match(e.Message ?? string.Empty);
            if (!m.Success)
            {
                continue;
            }

            var full = m.Groups["full"].Value;
            if (full.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal))
            {
                full = full[(full.LastIndexOf('.') + 1)..];
            }
            return full.Length > 0 && full.IndexOfAny(new[] { ':', '.', '{', ' ' }) < 0 ? full : null;
        }
        return null;
    }

    private static (int? line, int? column) ExtractLineColumn(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is System.Xml.XmlException xe && xe.LineNumber > 0)
            {
                return (xe.LineNumber, xe.LinePosition);
            }

            // WinUI's XamlParseException has no line/position properties, but its message
            // frequently embeds them, e.g. "... [Line: 1 Position: 7]".
            var msg = e.Message ?? string.Empty;
            var m = Regex.Match(msg, @"[Ll]ine\s*[:#]?\s*(\d+).*?[Pp]osition\s*[:#]?\s*(\d+)");
            if (m.Success &&
                int.TryParse(m.Groups[1].Value, out var line) &&
                int.TryParse(m.Groups[2].Value, out var col))
            {
                return (line, col);
            }
        }
        return (null, null);
    }

    private static string Flatten(Exception ex)
    {
        // BB-061: WinUI reports a layout cycle as an empty COMException; name it, and remember it so the fatal
        // UnhandledException that usually follows (with an unrelated message) is attributed to it.
        if (XamlErrorText.IsLayoutCycle(ex))
        {
            App.NoteLayoutCycle();
            return XamlErrorText.LayoutCycleMessage;
        }

        var sb = new StringBuilder();
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (sb.Length > 0)
            {
                sb.Append(" -> ");
            }
            sb.Append(e.GetType().Name).Append(": ").Append(e.Message);
        }
        return sb.ToString();
    }

    private void OnDesignFocusRequested()
    {
        if (_renderHwnd == IntPtr.Zero)
        {
            return;
        }
        // Only grab Win32 focus when embedded as a WS_CHILD inside the IDE; floating/popup windows handle activation themselves.
        long style = GetWindowLongPtr(_renderHwnd, GWL_STYLE).ToInt64();
        if ((style & WS_CHILD) == 0)
        {
            return;
        }
        var current = GetFocus();
        if (current == _renderHwnd || (current != IntPtr.Zero && IsChild(_renderHwnd, current)))
        {
            return;
        }
        SetFocus(_renderHwnd);
    }

    // ---- Win32 / DWM interop -------------------------------------------------

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr hWndParent, IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;

    /// <summary>
    /// <c>IsShownInSwitchers</c> throws on a desktop with no shell/switcher (e.g. a non-interactive desktop used
    /// for headless test runs). <see cref="SetToolWindowStyle"/> already keeps the window out of Alt-Tab, so the
    /// failure is safe to ignore.
    /// </summary>
    private static void HideFromSwitchers(Window window)
    {
        try { window.AppWindow.IsShownInSwitchers = false; }
        catch (Exception ex) { App.Log($"IsShownInSwitchers unavailable: {ex.Message}"); }
    }

    /// <summary>
    /// Force a window off the taskbar and Alt-Tab for good: add <c>WS_EX_TOOLWINDOW</c> and strip
    /// <c>WS_EX_APPWINDOW</c>. Belt-and-suspenders alongside <c>AppWindow.IsShownInSwitchers = false</c> —
    /// a cloaked top-level (our always-alive anchor, and the render window before it's reparented) can
    /// otherwise still own a taskbar button. A tool window never appears there.
    /// </summary>
    private static void SetToolWindowStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        ex |= WS_EX_TOOLWINDOW;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>
    /// While the IDE pane is dragged bigger, Windows exposes the new strip a frame or two before WinUI re-renders,
    /// and the default (null) class brush shows it as black. Fill it with the preview canvas grey instead so a fast
    /// resize blends in. Class-wide (the anchor shares the class) and harmless: XAML paints over it every frame.
    /// </summary>
    private static void SetResizeFill(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            var brush = CreateSolidBrush(0x003C3C3C); // COLORREF 0x00BBGGRR — the PreviewSurface canvas (#3C3C3C)
            if (brush == IntPtr.Zero) return;
            SetClassLongPtr(hwnd, GCLP_HBRBACKGROUND, brush);
            long ex = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            App.Log($"Render window resize fill set (noRedirectionBitmap={(ex & WS_EX_NOREDIRECTIONBITMAP) != 0}).");
        }
        catch (Exception ex) { App.Log($"Render window resize fill skipped: {ex.Message}"); }
    }

    private const int GCLP_HBRBACKGROUND = -10;
    private const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000L;

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint colorRef);

    [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW", SetLastError = true)]
    private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_CLOAK = 13;

    private static void SetCloaked(IntPtr hwnd, bool cloaked)
    {
        int value = cloaked ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_CLOAK, ref value, sizeof(int));
    }
}

/// <summary>
/// Per-stage wall-clock timings (milliseconds) for one render, plus the encoded frame size in
/// bytes. Populated by <see cref="RenderHost.RenderAsync"/> only when a caller supplies an
/// instance (the <c>--benchmark</c> path, compiled only with <c>-p:SurfaceBenchmarks=true</c>); the live
/// server path passes null and pays no
/// measurement overhead beyond a handful of <see cref="Stopwatch.GetTimestamp"/> reads.
/// </summary>
internal sealed class RenderTimings
{
    /// <summary><see cref="XamlCleaner.Clean"/> — design-time markup cleanup.</summary>
    public double CleanMs { get; set; }
    /// <summary><see cref="XamlReader.Load"/> — runtime XAML parse + object activation.</summary>
    public double ParseMs { get; set; }
    /// <summary>Hosting in the warm window + waiting for first render (Loaded / UpdateLayout / dispatcher pumps).</summary>
    public double LayoutMs { get; set; }
    /// <summary><see cref="RenderTargetBitmap.RenderAsync"/> + GPU→CPU pixel readback (<see cref="RenderTargetBitmap.GetPixelsAsync"/>).</summary>
    public double CaptureMs { get; set; }
    /// <summary>Capture sub-stage: first <see cref="RenderTargetBitmap.RenderAsync"/> pass (freshly-shown content).</summary>
    public double CaptureRender1Ms { get; set; }
    /// <summary>Capture sub-stage: one dispatcher/compositor settle pump between the two render passes.</summary>
    public double CaptureSettleMs { get; set; }
    /// <summary>Capture sub-stage: second <see cref="RenderTargetBitmap.RenderAsync"/> pass.</summary>
    public double CaptureRender2Ms { get; set; }
    /// <summary>Capture sub-stage: GPU→CPU pixel readback (<see cref="RenderTargetBitmap.GetPixelsAsync"/>).</summary>
    public double CaptureReadbackMs { get; set; }
    /// <summary>PNG <see cref="BitmapEncoder"/> set-pixels + flush.</summary>
    public double EncodeMs { get; set; }
    /// <summary>End-to-end: clean → encoded bytes ready.</summary>
    public double TotalMs { get; set; }
    /// <summary>Size of the encoded PNG frame in bytes.</summary>
    public int FrameBytes { get; set; }
}

/// <summary>
/// Outcome of a render request: either a JPEG frame or a categorised failure. Value type,
/// immutable, safe to hand back across the dispatcher boundary to the socket writer.
/// </summary>
internal readonly struct RenderResult
{
    public bool Success { get; private init; }
    public byte[]? Image { get; private init; }
    public int Width { get; private init; }
    public int Height { get; private init; }
    public int DipWidth { get; private init; }
    public int DipHeight { get; private init; }
    public string? Phase { get; private init; }
    public string? Message { get; private init; }
    public int? Line { get; private init; }
    public int? Column { get; private init; }

    /// <summary>
    /// P1: true when the failure is a structurally non-designable root (ResourceDictionary/Window/template
    /// placeholder) rather than a broken preview — the caller/oracle can present it as "not a page", not an
    /// error. Always paired with <c>Phase == RenderHost.NonPagePhase</c> and a human-readable Message.
    /// </summary>
    public bool NotDesignable { get; private init; }

    public static RenderResult Ok(byte[] image, int width, int height, int dipWidth, int dipHeight) => new()
    {
        Success = true,
        Image = image,
        Width = width,
        Height = height,
        DipWidth = dipWidth,
        DipHeight = dipHeight,
    };

    public static RenderResult Fail(string phase, string message, int? line = null, int? column = null) => new()
    {
        Success = false,
        Phase = phase,
        Message = message,
        Line = line,
        Column = column,
    };

    public static RenderResult NonPage(string reason) => new()
    {
        Success = false,
        Phase = RenderHost.NonPagePhase,
        Message = reason,
        NotDesignable = true,
    };
}

/// <summary>
/// Outcome of a native live-host request (<see cref="RenderHost.HostLiveAsync"/>): either the HWND of
/// the warm window now hosting the live preview canvas (for the client to reparent) plus its logical
/// (DIP) and device-pixel size, or a categorised failure sharing the render path's phase vocabulary.
/// </summary>
internal readonly struct LiveResult
{
    public bool Success { get; private init; }
    public IntPtr Hwnd { get; private init; }
    public int DipWidth { get; private init; }
    public int DipHeight { get; private init; }
    public int PixelWidth { get; private init; }
    public int PixelHeight { get; private init; }
    public double DpiScale { get; private init; }
    public string? Phase { get; private init; }
    public string? Message { get; private init; }
    public int? Line { get; private init; }
    public int? Column { get; private init; }

    /// <summary>P1: true for a structurally non-designable root (see <see cref="RenderResult.NotDesignable"/>).</summary>
    public bool NotDesignable { get; private init; }

    public static LiveResult Ok(IntPtr hwnd, int dipWidth, int dipHeight, int pixelWidth, int pixelHeight, double dpiScale) => new()
    {
        Success = true,
        Hwnd = hwnd,
        DipWidth = dipWidth,
        DipHeight = dipHeight,
        PixelWidth = pixelWidth,
        PixelHeight = pixelHeight,
        DpiScale = dpiScale,
    };

    public static LiveResult Fail(string phase, string message, int? line = null, int? column = null) => new()
    {
        Success = false,
        Phase = phase,
        Message = message,
        Line = line,
        Column = column,
    };

    public static LiveResult NonPage(string reason) => new()
    {
        Success = false,
        Phase = RenderHost.NonPagePhase,
        Message = reason,
        NotDesignable = true,
    };
}

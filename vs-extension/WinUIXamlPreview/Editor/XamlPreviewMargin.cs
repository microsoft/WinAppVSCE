#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using WinUIXamlPreview.Logging;
using WinUIXamlPreview.Protocol;
using WinUIXamlPreview.UI;

namespace WinUIXamlPreview.Editor
{
    // The live WinUI preview rides INSIDE the XAML code tab as an editor margin — the low-risk route to a
    // "native VS Design" feel. It attaches to VS's built-in XAML editor via MEF and adds nothing to the
    // text buffer, so the XAML language service / IntelliSense are untouched by construction.
    //
    // Five providers cover the four split dock containers (Right / Left / Bottom / Top) plus a full-tab slot
    // at the top of the Bottom container (which spans all 3 columns of WpfTextViewHost). Each returns a slot of
    // the SAME per-view preview, cached so a single Surface.exe backs each tab even if CreateMargin is re-entered
    // (e.g. Open With). The panel lives in the active slot; all other slots are empty and collapsed. Moving
    // between slots (Dock, Swap Panes, Full Preview) never reopens the document (BB-001).

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name("WinUIXamlPreviewMargin.Right")]
    [Order(After = PredefinedMarginNames.VerticalScrollBar)]
    [MarginContainer(PredefinedMarginNames.Right)]
    [ContentType("XAML")]
    [ContentType("XML")] // a .xaml outside any project opens in the XML editor
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class XamlPreviewRightMarginProvider : IWpfTextViewMarginProvider
    {
        private readonly ITextDocumentFactoryService _docFactory;
        private readonly IVsEditorAdaptersFactoryService _editorAdapters;

        [ImportingConstructor]
        public XamlPreviewRightMarginProvider(ITextDocumentFactoryService docFactory, IVsEditorAdaptersFactoryService editorAdapters)
        {
            _docFactory = docFactory;
            _editorAdapters = editorAdapters;
        }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
            => XamlPreviewMargin.TryCreate(wpfTextViewHost, _docFactory, XamlPreviewMargin.MarginSlotKind.Right, _editorAdapters);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name("WinUIXamlPreviewMargin.Left")]
    [Order(Before = PredefinedMarginNames.LeftSelection)]
    [Order(Before = PredefinedMarginNames.Glyph)]
    [MarginContainer(PredefinedMarginNames.Left)]
    [ContentType("XAML")]
    [ContentType("XML")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class XamlPreviewLeftMarginProvider : IWpfTextViewMarginProvider
    {
        private readonly ITextDocumentFactoryService _docFactory;
        private readonly IVsEditorAdaptersFactoryService _editorAdapters;

        [ImportingConstructor]
        public XamlPreviewLeftMarginProvider(ITextDocumentFactoryService docFactory, IVsEditorAdaptersFactoryService editorAdapters)
        {
            _docFactory = docFactory;
            _editorAdapters = editorAdapters;
        }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
            => XamlPreviewMargin.TryCreate(wpfTextViewHost, _docFactory, XamlPreviewMargin.MarginSlotKind.Left, _editorAdapters);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name("WinUIXamlPreviewMargin.Bottom")]
    [Order(After = PredefinedMarginNames.HorizontalScrollBar)]
    [MarginContainer(PredefinedMarginNames.Bottom)]
    [ContentType("XAML")]
    [ContentType("XML")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class XamlPreviewBottomMarginProvider : IWpfTextViewMarginProvider
    {
        private readonly ITextDocumentFactoryService _docFactory;
        private readonly IVsEditorAdaptersFactoryService _editorAdapters;

        [ImportingConstructor]
        public XamlPreviewBottomMarginProvider(ITextDocumentFactoryService docFactory, IVsEditorAdaptersFactoryService editorAdapters)
        {
            _docFactory = docFactory;
            _editorAdapters = editorAdapters;
        }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
            => XamlPreviewMargin.TryCreate(wpfTextViewHost, _docFactory, XamlPreviewMargin.MarginSlotKind.Bottom, _editorAdapters);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name("WinUIXamlPreviewMargin.Top")]
    [Order(Before = PredefinedMarginNames.OuterTextViewTopBoundaryMargin)]
    [MarginContainer(PredefinedMarginNames.Top)]
    [ContentType("XAML")]
    [ContentType("XML")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class XamlPreviewTopMarginProvider : IWpfTextViewMarginProvider
    {
        private readonly ITextDocumentFactoryService _docFactory;
        private readonly IVsEditorAdaptersFactoryService _editorAdapters;

        [ImportingConstructor]
        public XamlPreviewTopMarginProvider(ITextDocumentFactoryService docFactory, IVsEditorAdaptersFactoryService editorAdapters)
        {
            _docFactory = docFactory;
            _editorAdapters = editorAdapters;
        }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
            => XamlPreviewMargin.TryCreate(wpfTextViewHost, _docFactory, XamlPreviewMargin.MarginSlotKind.Top, _editorAdapters);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name("WinUIXamlPreviewMargin.Full")]
    [Order(Before = PredefinedMarginNames.HorizontalScrollBarContainer)]
    [Order(Before = PredefinedMarginNames.HorizontalScrollBar)]
    [Order(Before = PredefinedMarginNames.BottomControl)]
    [MarginContainer(PredefinedMarginNames.Bottom)]
    [ContentType("XAML")]
    [ContentType("XML")]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class XamlPreviewFullMarginProvider : IWpfTextViewMarginProvider
    {
        private readonly ITextDocumentFactoryService _docFactory;
        private readonly IVsEditorAdaptersFactoryService _editorAdapters;

        [ImportingConstructor]
        public XamlPreviewFullMarginProvider(ITextDocumentFactoryService docFactory, IVsEditorAdaptersFactoryService editorAdapters)
        {
            _docFactory = docFactory;
            _editorAdapters = editorAdapters;
        }

        public IWpfTextViewMargin? CreateMargin(IWpfTextViewHost wpfTextViewHost, IWpfTextViewMargin marginContainer)
            => XamlPreviewMargin.TryCreate(wpfTextViewHost, _docFactory, XamlPreviewMargin.MarginSlotKind.Full, _editorAdapters);
    }

    /// <summary>
    /// The docked panel that hosts a <see cref="PreviewControl"/> pinned to this tab's .xaml file, with a
    /// draggable resize grip, a themed in-tab toolbar, split dock / swap panes, and in-tab Full Preview.
    /// </summary>
    internal sealed partial class XamlPreviewMargin : IDisposable
    {
        internal enum MarginSlotKind
        {
            Right,
            Bottom,
            Left,
            Top,
            Full,
        }

        public const string MarginName = "WinUIXamlPreviewMargin";

        // DifferenceViewerRoles.DiffTextViewRole, without referencing the differencing assembly.
        private const string DiffTextViewRole = "DIFF";

        private readonly IWpfTextViewHost _textViewHost;
        private readonly IWpfTextView _textView;
        private readonly FrameworkElement? _hostControl;
        private PreviewLocation _location;
        private bool _fullPreview;
        private MarginSlotKind? _hostedSlot;
        private readonly Dictionary<MarginSlotKind, MarginSlot> _slots = new Dictionary<MarginSlotKind, MarginSlot>();
        private readonly Grid _root;
        private readonly PreviewControl _preview;
        private readonly DockPanel _content;
        private readonly Border _grip;
        private readonly FrameworkElement _collapsedBar;
        private TextBlock _collapsedLabel = null!;
        private Button _layoutButton = null!;
        private Button _hideButton = null!;
        private PreviewToolbar _toolbar = null!;
        private string? _path;
        private ITextDocument? _textDocument;
        private IVsTextView? _vsTextView;
        private ViewDesignerCommandFilter? _commandFilter;
        private bool _disposed;

        // Two-way selection sync (plan §41 #1/#2). The source map bridges the XAML text and the surface's
        // authored-tree paths; it's rebuilt lazily from the current buffer snapshot when marked dirty (on edit).
        private XamlSourceMap? _sourceMap;
        private bool _sourceMapDirty = true;
        // TX3: a large document's map is built off the UI thread (a 100k-deep file took ~18 s). The version bumps on
        // every change so a stale build is cancelled/ignored; callers waiting on it are kept per kind (latest wins).
        private int _sourceMapVersion;
        private int _sourceMapBuildingVersion = -1;
        private System.Threading.CancellationTokenSource? _sourceMapCts;
        private readonly Dictionary<string, Action<XamlSourceMap>> _sourceMapWaiters = new Dictionary<string, Action<XamlSourceMap>>(StringComparer.Ordinal);
        internal const int SyncSourceMapMaxChars = 32 * 1024;
        // Echo guard: moving the caret in #1 fires PositionChanged (#2) synchronously; this suppresses that
        // re-entrant hop so the two directions can't loop. The async echo (#2 -> surface -> Selected -> #1) is
        // additionally broken by the "caret already inside the element's span" check in #1.
        private readonly CaretSyncGuard _caretSync = new CaretSyncGuard();

        // Live-edit refresh: coalesce a burst of keystrokes into a single re-render (#7). The editor raises
        // ITextBuffer.Changed on the UI thread, so a UI DispatcherTimer is the natural debounce.
        private readonly ITextBuffer? _buffer;
        private readonly System.Windows.Threading.DispatcherTimer _editDebounce;
        private readonly LiveEditGate _liveEdit = new LiveEditGate();

        // Resize-grip drag state (measured against the text view element, which is stable while the
        // margin resizes — using the margin's own coordinate space would feed back on itself).
        private bool _dragging;
        private Point _dragAnchor;
        private double _dragStartSize;

        /// <summary>
        /// Returns this view's slot for <paramref name="slot"/>'s dock container. All containers get a slot;
        /// the preview panel sits in the active one. The preview is cached per text view (one Surface.exe per
        /// tab); never throws into the editor.
        /// </summary>
        public static IWpfTextViewMargin? TryCreate(
            IWpfTextViewHost host,
            ITextDocumentFactoryService docFactory,
            MarginSlotKind slot,
            IVsEditorAdaptersFactoryService? editorAdapters = null)
        {
            try
            {
                // Only attach to WinUI 3 XAML. WPF and UWP share WinUI's default namespace URI, so they can't
                // be told apart from the markup alone — we inspect the owning project. A non-WinUI document gets
                // no margin (and, returning null, no cached surface) so the previewer never shows for WPF/UWP.
                var path = ResolveDocument(host.TextView, docFactory)?.FilePath;
                if (!host.TextView.TextBuffer.ContentType.IsOfType("XAML")
                    && (path == null || !path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
                {
                    return null; // registered for XML only to catch loose .xaml files
                }

                if (!Protocol.ProjectDllLocator.IsWinUiXaml(path, m => Log.Write("WinUI gate: " + m)))
                {
                    return null;
                }

                // P8: the margin can come up minutes before the background-loaded package, so kick identity
                // prewarm here too (deduped per project; the preview open joins the in-flight attempt).
                Protocol.IdentityPrewarm.ForDocument(path, "margin", Log.Write);

                // BB VS5/VS6: one preview per document. Diff/compare views and the lower pane of a split window
                // (no PRIMARYDOCUMENT role) get none, and neither does a second window (Window > New Window) over
                // the same buffer while the first one is open — each would launch its own Surface and re-render
                // every edit.
                var view = host.TextView;
                if (view.Roles.Contains(DiffTextViewRole) || !view.Roles.Contains(PredefinedTextViewRoles.PrimaryDocument))
                {
                    return null;
                }

                var documentBuffer = view.TextDataModel?.DocumentBuffer ?? view.TextBuffer;
                if (documentBuffer.Properties.TryGetProperty(typeof(XamlPreviewMargin), out ITextView owner)
                    && !ReferenceEquals(owner, view) && !owner.IsClosed)
                {
                    return null;
                }

                // Leak-safe singleton: one preview (one surface) per view even under re-entrant CreateMargin.
                var margin = view.Properties.GetOrCreateSingletonProperty(
                    typeof(XamlPreviewMargin),
                    () => new XamlPreviewMargin(host, docFactory, PreviewOptions.Location, editorAdapters));
                documentBuffer.Properties[typeof(XamlPreviewMargin)] = view;
                return margin._slots[slot];
            }
            catch (Exception ex)
            {
                // A margin failure must never take down the editor — log and render no margin.
                Log.Write("XamlPreviewMargin creation failed: " + ex);
                Telemetry.PreviewTelemetry.LogException("CreateMargin", ex);
                return null;
            }
        }

        private XamlPreviewMargin(
            IWpfTextViewHost host,
            ITextDocumentFactoryService docFactory,
            PreviewLocation location,
            IVsEditorAdaptersFactoryService? editorAdapters)
        {
            var textView = host.TextView;
            _textViewHost = host;
            _textView = textView;
            _hostControl = host.HostControl;
            _location = location;
            _preview = new PreviewControl();
            _preview.ReclaimFocus = () => _textView.VisualElement.Focus();

            _root = new Grid();
            _root.SetResourceReference(Panel.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

            // toolbar (top) + preview (fill)
            _content = new DockPanel { LastChildFill = true };
            var toolbar = BuildToolbar();
            DockPanel.SetDock(toolbar, Dock.Top);
            _content.Children.Add(toolbar);
            _content.Children.Add(_preview);

            _grip = BuildGrip();
            _collapsedBar = BuildCollapsedBar();

            _root.Children.Add(_grip);
            _root.Children.Add(_content);
            _root.Children.Add(_collapsedBar);
            // BB-004: Tab cycles through the preview's buttons instead of escaping into the rest of VS;
            // Esc hands focus back to the code.
            KeyboardNavigation.SetTabNavigation(_root, KeyboardNavigationMode.Cycle);
            _root.KeyDown += OnRootKeyDown;
            _textView.GotAggregateFocus += OnTextViewGotFocus;
            s_lastFocused = this;
            AttachViewDesignerCommandFilter(editorAdapters);
            _slots[MarginSlotKind.Right] = new MarginSlot(this, MarginSlotKind.Right);
            _slots[MarginSlotKind.Left] = new MarginSlot(this, MarginSlotKind.Left);
            _slots[MarginSlotKind.Bottom] = new MarginSlot(this, MarginSlotKind.Bottom);
            _slots[MarginSlotKind.Top] = new MarginSlot(this, MarginSlotKind.Top);
            _slots[MarginSlotKind.Full] = new MarginSlot(this, MarginSlotKind.Full);

            // Pin the preview to THIS tab's document so it doesn't chase the active tab.
            _textDocument = ResolveDocument(textView, docFactory);
            _path = _textDocument?.FilePath;
            if (_textDocument != null)
            {
                // Follow a rename/move of this tab's file (Solution Explorer drag, Save As) so the preview
                // doesn't stay pinned to a path that no longer exists.
                _textDocument.FileActionOccurred += OnFileActionOccurred;
            }

            if (!string.IsNullOrEmpty(_path))
            {
                Log.Write($"XamlPreviewMargin[{location}]: pinning to '{_path}'.");
                _preview.PinToDocument(_path!);
            }
            else
            {
                Log.Write($"XamlPreviewMargin[{location}]: could not resolve a document path for this view.");
            }

            // Debounced live-edit refresh (#7): re-render from the unsaved buffer a short beat after typing stops.
            _buffer = textView.TextDataModel?.DocumentBuffer ?? textView.TextBuffer;
            _editDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _editDebounce.Tick += OnEditDebounceTick;
            if (_buffer != null)
            {
                _buffer.Changed += OnBufferChanged;
            }

            // Two-way selection sync (plan §41): previewer selection -> editor caret (#1), editor caret ->
            // previewer selection (#2). Both are best-effort and guarded against echo looping.
            _preview.ElementSelected += OnPreviewerElementSelected;
            _preview.ContentPropMapChanged += OnContentPropMapChanged;
            _preview.ContentRerendered += OnContentRerendered;
            _preview.ErrorLocationClicked += OnErrorLocationClicked;
            try { _textView.Caret.PositionChanged += OnCaretPositionChanged; }
            catch (Exception ex) { Log.Write("Caret sync subscribe failed: " + ex.Message); }

            PreviewPackageState.PopOutChanged += OnPopOutChanged;
            CollapsedChanged += OnCollapsedChanged;
            LocationChanged += OnLocationChanged;
            if (PreviewPackageState.PoppedOut)
            {
                _preview.Suspend();
            }

            if (_hostControl != null)
            {
                _hostControl.SizeChanged += OnHostSizeChanged;
            }
            ApplyLayout();
            Testing.TestHooks.RegisterMargin(this);
        }

        // ---- fit to the editor ---------------------------------------------
        //
        // The persisted size is a preference, not a guarantee: the editor tab can be narrower (docked tool
        // windows, a split screen). A fixed-size margin wider than the tab is clipped by WPF, but the reparented
        // WinUI HWND is not (airspace), so it would paint over neighboring VS panes. Cap the margin to what the
        // tab can fit while keeping some code visible; the stored preference is left untouched.

        internal const double MinEditorWidth = 200;
        internal const double MinEditorHeight = 120;

        private void OnHostSizeChanged(object sender, SizeChangedEventArgs e) => FitToEditor();

        private void FitToEditor()
        {
            if (_disposed || _hostControl == null)
            {
                return;
            }

            if (_fullPreview && !IsHidden)
            {
                var h = _hostControl.ActualHeight;
                if (h > 0)
                {
                    var fullH = FullPreviewHeight(h, MeasureOtherVerticalChrome());
                    _root.MaxWidth = double.PositiveInfinity;
                    _root.MaxHeight = fullH;
                    _root.Height = fullH;
                }
                return;
            }

            if (PreviewSettingsParser.IsSideDock(_location))
            {
                var w = _hostControl.ActualWidth;
                _root.MaxWidth = w > 0 ? MaxMarginSize(w, MinEditorWidth) : double.PositiveInfinity;
            }
            else
            {
                var h = _hostControl.ActualHeight;
                _root.MaxHeight = h > 0 ? MaxMarginSize(h, MinEditorHeight) : double.PositiveInfinity;
            }
        }

        internal static double MaxMarginSize(double available, double minEditor) =>
            Math.Max(CollapsedStripSize, available - minEditor);

        /// <summary>Height for the in-tab Full Preview panel: fills the editor host minus VS's top/bottom chrome
        /// (such as the bottom zoom/scrollbar strip) so the reparented WinUI HWND never overflows the tab.</summary>
        internal static double FullPreviewHeight(double hostHeight, double otherVerticalChrome) =>
            Math.Max(CollapsedStripSize, hostHeight - Math.Max(0, otherVerticalChrome));

        private double MeasureOtherVerticalChrome()
        {
            double other = 0;
            other += MeasureContainerSiblings(
                PredefinedMarginNames.Bottom,
                _slots[MarginSlotKind.Full].VisualElement,
                _slots[MarginSlotKind.Bottom].VisualElement);
            other += MeasureContainerSiblings(
                PredefinedMarginNames.Top,
                _slots[MarginSlotKind.Top].VisualElement);
            return Math.Ceiling(other);
        }

        private double MeasureContainerSiblings(string containerName, params UIElement[] ownSlots)
        {
            try
            {
                // Prefer the direct parent Panel of one of our slots (always the real ContainerMargin StackPanel),
                // falling back to IWpfTextViewHost.GetTextViewMargin.
                Panel? panel = null;
                foreach (var slot in ownSlots)
                {
                    if (VisualTreeHelper.GetParent(slot) is Panel p)
                    {
                        panel = p;
                        break;
                    }
                }
                if (panel == null)
                {
                    panel = _textViewHost.GetTextViewMargin(containerName)?.VisualElement as Panel;
                }
                if (panel == null || panel.Visibility != Visibility.Visible)
                {
                    return 0;
                }

                double sum = 0;
                foreach (UIElement child in panel.Children)
                {
                    if (child.Visibility != Visibility.Visible || Array.IndexOf(ownSlots, child) >= 0)
                    {
                        continue;
                    }
                    var h = child.RenderSize.Height > 0 ? child.RenderSize.Height : child.DesiredSize.Height;
                    if (!double.IsNaN(h) && !double.IsInfinity(h) && h > 0)
                    {
                        sum += h;
                    }
                }
                return sum;
            }
            catch
            {
                return 0;
            }
        }

        // ---- toolbar --------------------------------------------------------
        //
        // The shared preview bar (PreviewToolbar) plus the margin-only trailing group:
        // Layout dropdown (Split Right/Left/Bottom/Top, Swap Panes, Full Preview, Pop Out) and 1-click Hide.

        private FrameworkElement BuildToolbar()
        {
            _toolbar = new PreviewToolbar(_preview, tb =>
            {
                _layoutButton = tb.MakeMenuButton(LayoutMoniker(), LayoutLabel(), LayoutTooltip(), "PreviewLayoutButton", MakeLayoutMenu());
                _hideButton = tb.MakeButton(HideMoniker(), "Hide", "Hide preview (Shift+F7)", OnHideClick, "PreviewHideButton");
                return new List<PreviewToolbar.ToolbarItem>
                {
                    new PreviewToolbar.ToolbarItem(
                        _layoutButton,
                        2, () => tb.MakeOverflowSubmenu(LayoutMoniker(), "Layout", MakeLayoutMenu(), "PreviewOverflowLayout")),
                    new PreviewToolbar.ToolbarItem(
                        _hideButton,
                        0, null),
                };
            });
            return _toolbar.Element;
        }

        private ImageMoniker HideMoniker() => _location switch
        {
            PreviewLocation.Left => KnownMonikers.CollapseLeft,
            PreviewLocation.Top => KnownMonikers.CollapseUp,
            PreviewLocation.Bottom => KnownMonikers.ExpandDown,
            _ => KnownMonikers.ExpandRight,
        };

        private ImageMoniker LayoutMoniker() => _fullPreview
            ? KnownMonikers.FullScreen
            : PreviewSettingsParser.IsSideDock(_location)
                ? KnownMonikers.SplitScreenVertically
                : KnownMonikers.SplitScreenHorizontally;

        private string LayoutLabel() => _fullPreview ? "Full Preview" : $"Split {_location}";

        private string LayoutTooltip() => _fullPreview
            ? "Layout: Full Preview"
            : $"Layout: Split {_location}";

        private ContextMenu MakeLayoutMenu()
        {
            var menu = PreviewToolbar.ThemeMenu(new ContextMenu());
            menu.Items.Add(MakeLayoutOption(KnownMonikers.SplitScreenVertically, "Split Right", "PreviewLayoutRight",
                !_fullPreview && _location == PreviewLocation.Right,
                (s, e) => ChangeLocation(PreviewLocation.Right, "LayoutRight")));
            menu.Items.Add(MakeLayoutOption(KnownMonikers.SplitScreenVertically, "Split Left", "PreviewLayoutLeft",
                !_fullPreview && _location == PreviewLocation.Left,
                (s, e) => ChangeLocation(PreviewLocation.Left, "LayoutLeft")));
            menu.Items.Add(MakeLayoutOption(KnownMonikers.SplitScreenHorizontally, "Split Bottom", "PreviewLayoutBottom",
                !_fullPreview && _location == PreviewLocation.Bottom,
                (s, e) => ChangeLocation(PreviewLocation.Bottom, "LayoutBottom")));
            menu.Items.Add(MakeLayoutOption(KnownMonikers.SplitScreenHorizontally, "Split Top", "PreviewLayoutTop",
                !_fullPreview && _location == PreviewLocation.Top,
                (s, e) => ChangeLocation(PreviewLocation.Top, "LayoutTop")));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeLayoutOption(
                PreviewSettingsParser.IsSideDock(_location) ? KnownMonikers.FlipHorizontal : KnownMonikers.FlipVertical,
                "Swap Panes", "PreviewSwapPanesButton", isChecked: false, OnSwapPanesClick));
            menu.Items.Add(MakeLayoutOption(
                _fullPreview ? KnownMonikers.ExitFullScreen : KnownMonikers.FullScreen,
                "Full Preview", "PreviewFullPreviewToggle", isChecked: _fullPreview, OnToggleFullPreviewClick));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeLayoutOption(KnownMonikers.NewWindow, "Tool Window", "PreviewWindowButton",
                isChecked: false, OnPopOutClick));
            return menu;
        }

        internal static MenuItem MakeLayoutOption(ImageMoniker moniker, string header, string automationId, bool isChecked, RoutedEventHandler onClick)
        {
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = false,
                IsChecked = isChecked,
                Icon = isChecked ? null : new CrispImage { Moniker = moniker, Width = 16, Height = 16 },
            };
            item.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.CommandBarTextActiveBrushKey);
            AutomationProperties.SetName(item, header);
            AutomationProperties.SetAutomationId(item, automationId);
            item.Click += onClick;
            return item;
        }

        /// <summary>
        /// Docks the preview back into the XAML editor in <paramref name="location"/> when chosen from the
        /// popped-out tool window's Layout menu. Persists the location, syncs open margins, un-hides the active
        /// document if needed so the split appears immediately, and closes the tool window so the active margin
        /// adopts the live surface.
        /// </summary>
        internal static void DockInEditor(PreviewLocation location)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                PreviewOptions.Location = location;
                var activePath = PreviewPackageState.GetActiveXamlPath();
                if (!string.IsNullOrEmpty(activePath))
                {
                    PreviewOptions.SetFileHidden(activePath, false);
                }
                if (PreviewOptions.Collapsed)
                {
                    PreviewOptions.Collapsed = false;
                }
                Log.Write($"Preview layout (from tool window) -> {location}.");
                LocationChanged?.Invoke(null);
                PreviewPackageState.RequestCloseToolWindow?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Write("Dock-in-editor failed: " + ex);
                Telemetry.PreviewTelemetry.LogException("DockInEditor", ex);
            }
        }

        private void OnPopOutClick(object sender, RoutedEventArgs e)
        {
            // Move, not copy: opening the window flips PreviewPackageState.PoppedOut, which collapses every margin
            // to its strip and releases its surface (OnPopOutChanged) until the window is closed.
            try { PreviewPackageState.RequestShowToolWindow?.Invoke(); }
            catch (Exception ex) { Log.Write("Pop-out failed: " + ex); }
        }

        private void OnPopOutChanged()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (PreviewPackageState.PoppedOut)
                {
                    _preview.Suspend();
                }

                // Closing the window resumes the preview unless it's hidden (ApplyCollapsedState decides).
                ApplyCollapsedState();
            }
            catch (Exception ex) { Log.Write("Pop-out state change failed: " + ex); }
        }

        private bool _locallyCollapsed;

        // Hidden for this file (per-file persisted or session-local for untitled docs), by the legacy global
        // flag (PreviewOptions.Collapsed), or because the preview moved to the tool window.
        private bool IsHidden => _locallyCollapsed || PreviewOptions.IsFileHidden(_path) || PreviewOptions.Collapsed || PreviewPackageState.PoppedOut;

        // ---- collapse / expand (per-file hide, #6) -------------------------
        //
        // Collapsed, the margin shrinks to a thin strip on its docked edge so the editor reclaims the space;
        // clicking the strip restores it. Hiding is scoped to this file (and persisted per path) so hiding a
        // ResourceDictionary or a single page never collapses previews on other open tabs.

        private void OnHideClick(object sender, RoutedEventArgs e)
        {
            _fullPreview = false;
            _locallyCollapsed = true;
            try
            {
                PreviewOptions.SetFileHidden(_path, true);
                ApplyCollapsedState();
            }
            catch (Exception ex) { Log.Write("Per-file collapse failed: " + ex); }
        }

        private void OnShowClick(object sender, RoutedEventArgs e)
        {
            _locallyCollapsed = false;
            try { PreviewOptions.SetFileHidden(_path, false); }
            catch (Exception ex) { Log.Write("Per-file expand persist failed: " + ex); }

            if (PreviewPackageState.PoppedOut)
            {
                // Bring the preview back into the editor: close the window (which un-pops every margin).
                try { PreviewPackageState.RequestCloseToolWindow?.Invoke(); }
                catch (Exception ex) { Log.Write("Close preview window failed: " + ex); }
            }

            if (PreviewOptions.Collapsed)
            {
                SetCollapsed(false);
                return;
            }

            try { ApplyCollapsedState(); }
            catch (Exception ex) { Log.Write("Per-file expand failed: " + ex); }
        }

        private void SetCollapsed(bool collapsed)
        {
            try
            {
                PreviewOptions.Collapsed = collapsed;
                ApplyCollapsedState();
            }
            catch (Exception ex) { Log.Write("Toggle collapse failed: " + ex); }

            try { CollapsedChanged?.Invoke(this); }
            catch (Exception ex) { Log.Write("CollapsedChanged handler failed: " + ex); }
        }

        private static event Action<XamlPreviewMargin>? CollapsedChanged;

        private void OnCollapsedChanged(XamlPreviewMargin source)
        {
            if (_disposed || ReferenceEquals(source, this))
            {
                return;
            }

            try { ApplyCollapsedState(); }
            catch (Exception ex) { Log.Write("Collapse sync failed: " + ex); }
        }

        private void ApplyCollapsedState(bool syncSlot = true)
        {
            if (syncSlot && _hostedSlot != ActiveSlot())
            {
                ApplyLayout();
                return;
            }

            var collapsed = IsHidden;
            var full = _fullPreview && !collapsed;

            _content.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            _grip.Visibility = (collapsed || full) ? Visibility.Collapsed : Visibility.Visible;
            _collapsedBar.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;

            if (full)
            {
                FitToEditor();
            }
            else if (PreviewSettingsParser.IsSideDock(_location))
            {
                _root.Width = collapsed ? CollapsedStripSize : PreviewOptions.RightWidth;
            }
            else
            {
                _root.Height = collapsed ? CollapsedStripSize : PreviewOptions.BottomHeight;
            }

            // Re-render on expand if edits arrived while hidden (we skip live-edit renders while collapsed). A
            // preview resumed from Hide renders the current buffer anyway, so it needs no extra reload.
            if (collapsed)
            {
                // BB-063: a hidden preview releases its surface (parked briefly, so a quick Show re-adopts it).
                if (!PreviewPackageState.PoppedOut)
                {
                    _preview.Suspend(hidden: true);
                }
            }
            else
            {
                var resumed = _preview.Resume();
                if (_liveEdit.OnExpanded() && !resumed)
                {
                    try { _preview.Reload(); } catch (Exception ex) { Log.Write("Reload-on-expand failed: " + ex); }
                }
            }
        }

        private const double CollapsedStripSize = 26;

        // ---- keyboard access (BB-004) ---------------------------------------
        //
        // The margin sits beside the editor, outside VS's Tab order, so it's reached through the
        // "Focus WinUI XAML Preview Toolbar" command (no default key binding; users can bind one).

        private static XamlPreviewMargin? s_lastFocused;

        private void OnTextViewGotFocus(object sender, EventArgs e) => s_lastFocused = this;

        /// <summary>Moves keyboard focus into the most recently focused editor's preview toolbar.</summary>
        internal static bool FocusActiveToolbar() => ActiveMargin?.FocusToolbar() ?? false;

        /// <summary>Shows or hides the in-editor preview for the active WinUI XAML editor (Shift+F7).</summary>
        internal static bool ToggleActivePreview() => ActiveMargin?.ToggleHidden() ?? false;

        internal static bool HasActiveMargin => ActiveMargin != null && !PreviewPackageState.PoppedOut;

        internal static bool HasActiveXamlMargin => ActiveMargin != null;

        // BB VS9: the last-focused margin only counts while its document is still the active one (not a .cs tab).
        private static XamlPreviewMargin? ActiveMargin
        {
            get
            {
                var margin = s_lastFocused;
                if (margin == null || margin._disposed || margin._textView.IsClosed || string.IsNullOrEmpty(margin._path) || !margin._path!.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                return string.Equals(PreviewPackageState.GetActiveXamlPath(), margin._path, StringComparison.OrdinalIgnoreCase)
                    ? margin
                    : null;
            }
        }

        internal bool ToggleHidden()
        {
            if (_disposed)
            {
                return false;
            }

            if (IsHidden)
            {
                OnShowClick(this, new RoutedEventArgs());
            }
            else
            {
                OnHideClick(this, new RoutedEventArgs());
                if (_root.IsKeyboardFocusWithin)
                {
                    _textView.VisualElement.Focus();
                }
            }

            return true;
        }

        internal bool FocusToolbar()
        {
            if (_disposed || PreviewPackageState.PoppedOut || !_root.IsVisible)
            {
                return false;
            }

            if (IsHidden)
            {
                return _collapsedBar.Focus();
            }

            return _content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        private void OnRootKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = _textView.VisualElement.Focus();
            }
            else if (e.Key == Key.F7 && Keyboard.Modifiers == ModifierKeys.Shift)
            {
                e.Handled = ToggleHidden();
            }
        }

        // Intercepts VS's View.ViewDesigner (Shift+F7) ONLY inside verified WinUI 3 .xaml editors, so
        // Shift+F7 toggles Show/Hide preview without touching F7 (View Code), .xaml.cs -> .xaml Shift+F7,
        // or WPF XAML designers.
        private void AttachViewDesignerCommandFilter(IVsEditorAdaptersFactoryService? editorAdapters, bool allowDefer = true)
        {
            if (_disposed || _commandFilter != null || editorAdapters == null)
            {
                return;
            }

            try
            {
                var vsView = editorAdapters.GetViewAdapter(_textView);
                if (vsView == null)
                {
                    if (allowDefer)
                    {
                        _root.Dispatcher.BeginInvoke(
                            System.Windows.Threading.DispatcherPriority.Loaded,
                            new Action(() => AttachViewDesignerCommandFilter(editorAdapters, allowDefer: false)));
                    }
                    return;
                }

                var filter = new ViewDesignerCommandFilter(this);
                if (ErrorHandler.Succeeded(vsView.AddCommandFilter(filter, out var next)))
                {
                    filter.SetNext(next);
                    _vsTextView = vsView;
                    _commandFilter = filter;
                }
            }
            catch (Exception ex)
            {
                Log.Write("ViewDesigner command filter attach failed: " + ex.Message);
            }
        }

        private void DetachViewDesignerCommandFilter()
        {
            var vsView = _vsTextView;
            var filter = _commandFilter;
            _vsTextView = null;
            _commandFilter = null;
            if (vsView != null && filter != null)
            {
                try { vsView.RemoveCommandFilter(filter); }
                catch (Exception ex) { Log.Write("ViewDesigner command filter detach failed: " + ex.Message); }
            }
        }

        private sealed class ViewDesignerCommandFilter : IOleCommandTarget
        {
            private const int OleCmdErrNotSupported = unchecked((int)0x80040100);
            private readonly XamlPreviewMargin _margin;
            private IOleCommandTarget? _next;

            public ViewDesignerCommandFilter(XamlPreviewMargin margin) => _margin = margin;

            public void SetNext(IOleCommandTarget? next) => _next = next;

            public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
            {
                if (!_margin._disposed
                    && pguidCmdGroup == VSConstants.GUID_VSStandardCommandSet97
                    && prgCmds != null
                    && cCmds > 0)
                {
                    bool matched = false;
                    bool hasOther = false;
                    for (int i = 0; i < cCmds; i++)
                    {
                        if (prgCmds[i].cmdID == (uint)VSConstants.VSStd97CmdID.ViewForm)
                        {
                            matched = true;
                        }
                        else
                        {
                            hasOther = true;
                        }
                    }

                    if (matched)
                    {
                        if (hasOther && _next != null)
                        {
                            _next.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText);
                        }

                        for (int i = 0; i < cCmds; i++)
                        {
                            if (prgCmds[i].cmdID == (uint)VSConstants.VSStd97CmdID.ViewForm)
                            {
                                prgCmds[i].cmdf = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);
                            }
                        }

                        return VSConstants.S_OK;
                    }
                }

                return _next != null
                    ? _next.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText)
                    : OleCmdErrNotSupported;
            }

            public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
            {
                if (!_margin._disposed
                    && pguidCmdGroup == VSConstants.GUID_VSStandardCommandSet97
                    && nCmdID == (uint)VSConstants.VSStd97CmdID.ViewForm)
                {
                    _margin.ToggleHidden();
                    return VSConstants.S_OK;
                }

                return _next != null
                    ? _next.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut)
                    : OleCmdErrNotSupported;
            }
        }

        private static Style? _collapsedBarButtonStyle;
        private static Style CollapsedBarButtonStyle => _collapsedBarButtonStyle ??= BuildCollapsedBarButtonStyle();

        // Theme-aware template for the collapsed strip so hover/pressed use VS command-bar brushes
        // instead of WPF's default light-blue Aero2 button chrome.
        private static Style BuildCollapsedBarButtonStyle()
        {
            var style = new Style(typeof(Button));
            style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.CommandShelfBackgroundGradientBrushKey)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(UIElement.SnapsToDevicePixelsProperty, true));

            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border), "Bd");
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            template.VisualTree = border;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.CommandBarHoverBrushKey), "Bd"));
            template.Triggers.Add(hover);

            var keyboardFocus = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            keyboardFocus.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.CommandBarHoverBrushKey), "Bd"));
            template.Triggers.Add(keyboardFocus);

            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.CommandBarMouseDownBackgroundBeginBrushKey), "Bd"));
            template.Triggers.Add(pressed);

            style.Setters.Add(new Setter(Control.TemplateProperty, template));
            return style;
        }

        private FrameworkElement BuildCollapsedBar()
        {
            // A single stretch button along the docked edge: the whole strip is the "reopen" affordance.
            var label = new TextBlock
            {
                Text = "WinUI Preview",
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _collapsedLabel = label;

            var button = PreviewChrome.KeyboardOnlyFocus(new Button
            {
                Style = CollapsedBarButtonStyle,
                Content = label,
                ToolTip = "Show WinUI Preview (Shift+F7)",
                Cursor = Cursors.Hand,
                Padding = new Thickness(2),
            });
            AutomationProperties.SetAutomationId(button, "PreviewShowButton");
            AutomationProperties.SetName(button, "Show the WinUI preview");
            button.Click += OnShowClick;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.VerticalAlignment = VerticalAlignment.Stretch;
            return button;
        }

        // ---- debounced live-edit refresh (#7) ------------------------------

        private void OnBufferChanged(object sender, TextContentChangedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }

            // The text changed, so the cached path<->span map is stale; rebuild it lazily on next use.
            MarkSourceMapDirty();

            // Don't spend renders on a hidden preview; it refreshes once when it's reopened.
            if (!_liveEdit.OnTextChanged(IsHidden))
            {
                return;
            }

            _editDebounce.Stop();
            _editDebounce.Start();
        }

        private void OnEditDebounceTick(object sender, EventArgs e)
        {
            _editDebounce.Stop();
            if (!_liveEdit.OnDebounceElapsed(IsHidden, _disposed))
            {
                return;
            }

            try { _preview.Reload(); }
            catch (Exception ex) { Log.Write("Live-edit reload failed: " + ex); }
        }

        // ---- two-way selection sync (plan §41 #1/#2) ------------------------

        /// <summary>Bug D1 — the surface reported a new custom content-property map; the source map must rebuild
        /// so path resolution recurses into explicit property elements (e.g. ControlExample.Example).</summary>
        private void OnContentPropMapChanged()
        {
            MarkSourceMapDirty();
        }

        private void MarkSourceMapDirty()
        {
            _sourceMapDirty = true;
            unchecked { _sourceMapVersion++; }
        }

        /// <summary>
        /// Runs <paramref name="use"/> with an up-to-date path&lt;-&gt;span map. A small document's map is rebuilt
        /// inline; a large one's on a background thread (TX3), and <paramref name="use"/> then runs on the UI thread
        /// when it's ready (only the latest request per <paramref name="kind"/>; a newer edit cancels the build).
        /// Keeps the last good map when the (mid-edit) text isn't well-formed, so sync degrades to slightly-stale
        /// offsets rather than breaking.
        /// </summary>
        private void WithSourceMap(string kind, Action<XamlSourceMap> use)
        {
            if (!_sourceMapDirty && _sourceMap != null)
            {
                use(_sourceMap);
                return;
            }

            var snapshot = _buffer?.CurrentSnapshot ?? _textView.TextSnapshot;
            if (snapshot == null || snapshot.Length <= SyncSourceMapMaxChars)
            {
                try
                {
                    var built = XamlSourceMap.Build(snapshot?.GetText(), _preview.ContentPropMap);
                    if (built != null && built.HasContent)
                    {
                        _sourceMap = built;
                        _sourceMapDirty = false;
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Source map rebuild failed: " + ex.Message);
                }

                if (_sourceMap != null)
                {
                    use(_sourceMap);
                }

                return;
            }

            _sourceMapWaiters[kind] = use;
            if (_sourceMapBuildingVersion == _sourceMapVersion)
            {
                return; // this text is already being mapped
            }

            _sourceMapCts?.Cancel();
            _sourceMapCts?.Dispose();
            var cts = new System.Threading.CancellationTokenSource();
            _sourceMapCts = cts;
            var version = _sourceMapVersion;
            _sourceMapBuildingVersion = version;
            var contentProps = _preview.ContentPropMap;
            var token = cts.Token;
            _ = ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                XamlSourceMap? built = null;
                Exception? error = null;
                try
                {
                    built = await System.Threading.Tasks.Task.Run(
                        () => XamlSourceMap.Build(snapshot.GetText(), contentProps, token), token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                OnSourceMapBuilt(version, built, error);
            });
        }

        private void OnSourceMapBuilt(int version, XamlSourceMap? built, Exception? error)
        {
            if (_disposed || version != _sourceMapBuildingVersion)
            {
                return; // superseded; the newer build delivers to the waiters
            }

            _sourceMapBuildingVersion = -1;
            if (error != null)
            {
                Log.Write("Source map rebuild failed: " + error.Message);
            }

            if (built != null && built.HasContent)
            {
                _sourceMap = built;
                _sourceMapDirty = version != _sourceMapVersion;
            }

            var waiters = _sourceMapWaiters.Values.ToList();
            _sourceMapWaiters.Clear();
            var map = _sourceMap;
            if (map == null)
            {
                return;
            }

            foreach (var use in waiters)
            {
                try { use(map); }
                catch (Exception ex) { Log.Write("Source map consumer failed: " + ex.Message); }
            }
        }

        /// <summary>Error banner / status card clicked with a 1-based XAML line and column: jump the editor there.</summary>
        private void OnErrorLocationClicked(int line1Based, int column1Based)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                var snapshot = _textView.TextSnapshot;
                var (lineIdx, colIdx) = CaretSyncGuard.ClampLineColumn(
                    snapshot.LineCount, line1Based, column1Based, i => snapshot.GetLineFromLineNumber(i).Length);
                var line = snapshot.GetLineFromLineNumber(lineIdx);
                var target = new SnapshotPoint(snapshot, line.Start.Position + colIdx);

                using (_caretSync.BeginCaretMove())
                {
                    _textView.Selection.Clear();
                    _textView.Caret.MoveTo(target);
                    RevealTagStart(target);
                }

                _textView.VisualElement.Focus();
            }
            catch (Exception ex)
            {
                Log.Write("Error banner jump failed: " + ex.Message);
            }
        }

        /// <summary>#1 — the previewer selected an element; move the editor caret to its source span.</summary>
        private void OnPreviewerElementSelected(SelectedMsg sel)
        {
            if (_disposed || !_caretSync.AcceptsPreviewerSelection(sel?.Path))
            {
                return;
            }

            WithSourceMap("selected", map => RevealSelection(sel!, map));
        }

        private void RevealSelection(SelectedMsg sel, XamlSourceMap map)
        {
            if (_disposed || !map.TryGetSpan(sel.Path, out int start, out int end))
            {
                return;
            }

            try
            {
                var snapshot = _textView.TextSnapshot;
                (start, end) = CaretSyncGuard.Clamp(start, end, snapshot.Length);

                // If the caret is already inside this element, the selection originated from the caret (#2's
                // echo) — leave it be so the two directions don't fight over the caret.
                int caret = _textView.Caret.Position.BufferPosition.Position;
                if (_caretSync.IsEchoOfCaret(sel.Path!, caret, start, end, map.PathForOffset(caret)))
                {
                    return;
                }

                using (_caretSync.BeginCaretMove())
                {
                    // Highlight the full element span (from opening '<' through its closing tag), caret at its start.
                    var selSpan = new SnapshotSpan(snapshot, start, Math.Max(0, end - start));
                    _textView.Selection.Select(selSpan, isReversed: true);
                    _textView.Caret.MoveTo(new SnapshotPoint(snapshot, start));
                    RevealTagStart(new SnapshotPoint(snapshot, start));
                    _caretSync.CaretMovedTo(sel.Path!);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Previewer->editor caret sync failed: " + ex.Message);
            }
        }

        // Scroll the selected element near the top of the editor viewport (leaving a 2-line top margin)
        // without dragging sideways to fit a long attribute list: when the start column fits in the viewport
        // from the left edge, snap back to it.
        private void RevealTagStart(SnapshotPoint start)
        {
            _textView.ViewScroller.EnsureSpanVisible(new SnapshotSpan(start, 0), EnsureSpanVisibleOptions.MinimumScroll);
            int lineNumber = start.GetContainingLine().LineNumber;
            double topMargin = CaretSyncGuard.TopRevealMargin(_textView.LineHeight, _textView.ViewportHeight, lineNumber);
            _textView.DisplayTextLineContainingBufferPosition(start, topMargin, ViewRelativePosition.Top);
            try
            {
                var line = _textView.GetTextViewLineContainingBufferPosition(start);
                var bounds = line.GetCharacterBounds(start);
                if (bounds.Left < _textView.ViewportWidth)
                {
                    _textView.ViewportLeft = 0;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Previewer->editor horizontal reveal failed: " + ex.Message);
            }
        }

        /// <summary>#2 — the preview re-rendered under a selection; re-select the element at the caret in the new tree.</summary>
        private void OnContentRerendered()
        {
            if (_disposed || !_caretSync.TracksCaret(PreviewOptions.DesignMode))
            {
                return;
            }

            WithSourceMap("rerendered", map =>
            {
                if (_disposed || !_caretSync.TracksCaret(PreviewOptions.DesignMode))
                {
                    return;
                }

                try
                {
                    var path = map.PathForOffset(_textView.Caret.Position.BufferPosition.Position);
                    if (path == null)
                    {
                        return;
                    }

                    _caretSync.CaretMovedTo(path);
                    _preview.SelectByPath(path);
                }
                catch (Exception ex)
                {
                    Log.Write("Re-render reselection failed: " + ex.Message);
                }
            });
        }

        /// <summary>#2 — the editor caret moved; select the innermost enclosing element in the previewer.</summary>
        private void OnCaretPositionChanged(object sender, CaretPositionChangedEventArgs e)
        {
            if (_disposed || !_caretSync.TracksCaret(PreviewOptions.DesignMode))
            {
                return;
            }

            // When the map is ready this runs now, at e.NewPosition; after a background build, at the caret's
            // position by then.
            WithSourceMap("caret", map =>
            {
                if (_disposed || !_caretSync.TracksCaret(PreviewOptions.DesignMode))
                {
                    return;
                }

                try
                {
                    int caret = _textView.Caret.Position.BufferPosition.Position;
                    string? path = _caretSync.OnCaretMoved(map.PathForOffset(caret), PreviewOptions.DesignMode);
                    if (path == null)
                    {
                        return; // outside any element, or the caret is still in the same element
                    }

                    _preview.SelectByPath(path);
                }
                catch (Exception ex)
                {
                    Log.Write("Editor->previewer selection sync failed: " + ex.Message);
                }
            });
        }

        private void OnSwapPanesClick(object sender, RoutedEventArgs e)
        {
            ChangeLocation(PreviewSettingsParser.SwapLocation(_location), "SwapPanes");
        }

        private void ChangeLocation(PreviewLocation target, string telemetryKey)
        {
            try
            {
                var wasFull = _fullPreview;
                _fullPreview = false;
                PreviewOptions.Location = target;
                Log.Write($"Preview layout -> {target}.");
                if (_location == target && wasFull)
                {
                    ApplyLayout();
                }
                else
                {
                    SetLocation(target);
                }
            }
            catch (Exception ex)
            {
                Log.Write($"{telemetryKey} failed: " + ex);
                Telemetry.PreviewTelemetry.LogException(telemetryKey, ex);
            }

            try { LocationChanged?.Invoke(this); }
            catch (Exception ex) { Log.Write("LocationChanged handler failed: " + ex); }
        }

        private void OnToggleFullPreviewClick(object sender, RoutedEventArgs e)
        {
            try
            {
                _fullPreview = !_fullPreview;
                Log.Write($"Preview full-tab mode -> {(_fullPreview ? "On" : "Off")}.");
                ApplyLayout();
                if (_fullPreview)
                {
                    // Re-fit once layout finishes so sibling bottom-chrome height is measured cleanly.
                    _root.Dispatcher.BeginInvoke(new Action(FitToEditor), System.Windows.Threading.DispatcherPriority.Loaded);
                }
            }
            catch (Exception ex)
            {
                Log.Write("Full Preview toggle failed: " + ex);
                Telemetry.PreviewTelemetry.LogException("FullPreviewToggle", ex);
            }
        }

        private static event Action<XamlPreviewMargin?>? LocationChanged;

        private void OnLocationChanged(XamlPreviewMargin? source)
        {
            if (_disposed || ReferenceEquals(source, this))
            {
                return;
            }

            try
            {
                if (source == null)
                {
                    var wasFull = _fullPreview;
                    _fullPreview = false;
                    if (!PreviewOptions.IsFileHidden(_path))
                    {
                        _locallyCollapsed = false;
                    }
                    if (_location == PreviewOptions.Location && wasFull)
                    {
                        ApplyLayout();
                        return;
                    }
                }
                SetLocation(PreviewOptions.Location);
            }
            catch (Exception ex) { Log.Write("Dock sync failed: " + ex); }
        }

        private void SetLocation(PreviewLocation location)
        {
            if (_disposed || _location == location)
            {
                return;
            }

            _location = location;
            ApplyLayout();
        }

        private static MarginSlotKind ToSlot(PreviewLocation location) => location switch
        {
            PreviewLocation.Bottom => MarginSlotKind.Bottom,
            PreviewLocation.Left => MarginSlotKind.Left,
            PreviewLocation.Top => MarginSlotKind.Top,
            _ => MarginSlotKind.Right,
        };

        private MarginSlotKind ActiveSlot() => (_fullPreview && !IsHidden) ? MarginSlotKind.Full : ToSlot(_location);

        // Lays the panel out for ActiveSlot() and moves it into that dock container's slot. Moving it unloads and
        // reloads the PreviewControl, which parks and re-adopts its live surface (no relaunch, no reopen).
        private void ApplyLayout()
        {
            var activeSlot = ActiveSlot();
            var side = PreviewSettingsParser.IsSideDock(_location);

            _root.ColumnDefinitions.Clear();
            _root.RowDefinitions.Clear();
            _root.Width = double.NaN;
            _root.Height = double.NaN;
            _root.MaxWidth = double.PositiveInfinity;
            _root.MaxHeight = double.PositiveInfinity;
            foreach (UIElement child in _root.Children)
            {
                Grid.SetRow(child, 0);
                Grid.SetColumn(child, 0);
                Grid.SetRowSpan(child, 1);
                Grid.SetColumnSpan(child, 1);
            }

            if (activeSlot == MarginSlotKind.Full)
            {
                _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            else if (activeSlot == MarginSlotKind.Right)
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Grid.SetColumn(_grip, 0);
                Grid.SetColumn(_content, 1);
                Grid.SetColumnSpan(_collapsedBar, 2);
            }
            else if (activeSlot == MarginSlotKind.Left)
            {
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(_content, 0);
                Grid.SetColumn(_grip, 1);
                Grid.SetColumnSpan(_collapsedBar, 2);
            }
            else if (activeSlot == MarginSlotKind.Bottom)
            {
                _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(_grip, 0);
                Grid.SetRow(_content, 1);
                Grid.SetRowSpan(_collapsedBar, 2);
            }
            else // Top
            {
                _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetRow(_content, 0);
                Grid.SetRow(_grip, 1);
                Grid.SetRowSpan(_collapsedBar, 2);
            }

            // Grip on the inner edge: a vertical bar for Right/Left, a horizontal one for Bottom/Top.
            _grip.Cursor = side ? Cursors.SizeWE : Cursors.SizeNS;
            _grip.Width = side ? 6 : double.NaN;
            _grip.Height = side ? double.NaN : 6;

            // Rotate the strip label so it reads bottom-to-top in the narrow vertical strip.
            _collapsedLabel.LayoutTransform = side ? new RotateTransform(-90) : Transform.Identity;

            _toolbar.SetMenuButton(_layoutButton, LayoutMoniker(), LayoutLabel(), LayoutTooltip(), MakeLayoutMenu());
            _toolbar.SetButton(_hideButton, HideMoniker(), "Hide", "Hide preview");

            // Detach from the old slot before attaching to the new one: a WPF element can have only one parent.
            foreach (var slot in _slots.Values)
            {
                if (slot.Kind != activeSlot)
                {
                    slot.Host(null);
                }
            }

            _hostedSlot = activeSlot;
            foreach (var slot in _slots.Values)
            {
                if (slot.Kind == activeSlot)
                {
                    slot.Host(_root);
                }
            }

            ApplyCollapsedState(syncSlot: false);
            FitToEditor();
        }

        /// <summary>
        /// The margin VS sees in one dock container. Each container gets one per view; only the active slot
        /// holds the preview panel, the others are empty and collapsed.
        /// </summary>
        private sealed class MarginSlot : IWpfTextViewMargin
        {
            private readonly XamlPreviewMargin _owner;
            private readonly Border _host = new Border { Visibility = Visibility.Collapsed };

            public MarginSlot(XamlPreviewMargin owner, MarginSlotKind kind)
            {
                _owner = owner;
                Kind = kind;
            }

            public MarginSlotKind Kind { get; }

            public void Host(FrameworkElement? panel)
            {
                if (ReferenceEquals(_host.Child, panel))
                {
                    return;
                }

                _host.Child = panel;
                _host.Visibility = panel != null ? Visibility.Visible : Visibility.Collapsed;
            }

            public FrameworkElement VisualElement => _host;

            public double MarginSize => _host.Child == null ? 0
                : (Kind == MarginSlotKind.Right || Kind == MarginSlotKind.Left) ? _host.ActualWidth : _host.ActualHeight;

            public bool Enabled => true;

            public ITextViewMargin? GetTextViewMargin(string marginName) =>
                string.Equals(marginName, MarginName, StringComparison.OrdinalIgnoreCase) && _host.Child != null ? this : null;

            // VS disposes every margin of a view together when the view closes.
            public void Dispose() => _owner.Dispose();
        }

        // ---- resize grip ----------------------------------------------------

        private Border BuildGrip()
        {
            var grip = new Border();

            // A theme-colored, hit-testable splitter bar on the inner edge of the panel (sized by ApplyLayout).
            grip.SetResourceReference(Border.BackgroundProperty, EnvironmentColors.EnvironmentBackgroundBrushKey);
            grip.MouseLeftButtonDown += OnGripDown;
            grip.MouseMove += OnGripMove;
            grip.MouseLeftButtonUp += OnGripUp;
            grip.LostMouseCapture += OnGripLostCapture;
            return grip;
        }

        private IInputElement DragCoordinateSpace => (IInputElement?)_hostControl ?? _textView.VisualElement;

        private void OnGripDown(object sender, MouseButtonEventArgs e)
        {
            if (_fullPreview)
            {
                return;
            }

            _dragging = true;
            _dragAnchor = e.GetPosition(DragCoordinateSpace);
            _dragStartSize = PreviewSettingsParser.IsSideDock(_location) ? _root.ActualWidth : _root.ActualHeight;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
        }

        private void OnGripMove(object sender, MouseEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed)
            {
                // BB VS8: the button was released where we never saw it (focus/capture lost mid-drag).
                EndDrag((UIElement)sender);
                return;
            }

            var p = e.GetPosition(DragCoordinateSpace);
            if (_location == PreviewLocation.Right)
            {
                // Grip on the LEFT edge: dragging left (negative dx) grows the panel.
                var dx = p.X - _dragAnchor.X;
                _root.Width = Math.Round(Math.Min(_root.MaxWidth, PreviewOptions.Clamp(_dragStartSize - dx, PreviewOptions.MinWidth, PreviewOptions.MaxWidth)));
            }
            else if (_location == PreviewLocation.Left)
            {
                // Grip on the RIGHT edge: dragging right (positive dx) grows the panel.
                var dx = p.X - _dragAnchor.X;
                _root.Width = Math.Round(Math.Min(_root.MaxWidth, PreviewOptions.Clamp(_dragStartSize + dx, PreviewOptions.MinWidth, PreviewOptions.MaxWidth)));
            }
            else if (_location == PreviewLocation.Bottom)
            {
                // Grip on the TOP edge: dragging up (negative dy) grows the panel.
                var dy = p.Y - _dragAnchor.Y;
                _root.Height = Math.Round(Math.Min(_root.MaxHeight, PreviewOptions.Clamp(_dragStartSize - dy, PreviewOptions.MinHeight, PreviewOptions.MaxHeight)));
            }
            else // Top
            {
                // Grip on the BOTTOM edge: dragging down (positive dy) grows the panel.
                var dy = p.Y - _dragAnchor.Y;
                _root.Height = Math.Round(Math.Min(_root.MaxHeight, PreviewOptions.Clamp(_dragStartSize + dy, PreviewOptions.MinHeight, PreviewOptions.MaxHeight)));
            }
        }

        private void OnGripUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }

            EndDrag((UIElement)sender);
            e.Handled = true;
        }

        // BB VS8: Alt+Tab (or any capture steal) mid-drag ends the drag and keeps the size reached so far.
        private void OnGripLostCapture(object sender, MouseEventArgs e) => EndDrag((UIElement)sender);

        private void EndDrag(UIElement grip)
        {
            if (!_dragging)
            {
                return;
            }

            _dragging = false;
            if (grip.IsMouseCaptured)
            {
                grip.ReleaseMouseCapture(); // re-enters OnGripLostCapture, which is a no-op now
            }

            if (PreviewSettingsParser.IsSideDock(_location))
            {
                PreviewOptions.RightWidth = _root.Width;
            }
            else
            {
                PreviewOptions.BottomHeight = _root.Height;
            }
        }

        // ---- IWpfTextViewMargin --------------------------------------------

        private static ITextDocument? ResolveDocument(IWpfTextView textView, ITextDocumentFactoryService docFactory)
        {
            try
            {
                var buffer = textView.TextDataModel?.DocumentBuffer ?? textView.TextBuffer;
                if (buffer != null && docFactory.TryGetTextDocument(buffer, out ITextDocument doc))
                {
                    return doc;
                }
            }
            catch
            {
                // fall through — return null
            }

            return null;
        }

        private void OnFileActionOccurred(object sender, TextDocumentFileActionEventArgs e)
        {
            if (_disposed || (e.FileActionType & FileActionTypes.DocumentRenamed) == 0)
            {
                return;
            }

            var oldPath = _path;
            var newPath = e.FilePath;
            if (string.IsNullOrEmpty(newPath) || string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (PreviewOptions.IsFileHidden(oldPath))
            {
                PreviewOptions.SetFileHidden(oldPath, false);
                PreviewOptions.SetFileHidden(newPath, true);
            }

            _path = newPath;
            Log.Write($"XamlPreviewMargin: document renamed '{oldPath}' -> '{newPath}'.");
            _preview.OnDocumentRenamed(oldPath, newPath);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _sourceMapCts?.Cancel();
                _sourceMapCts?.Dispose();
                _sourceMapCts = null;
                _sourceMapWaiters.Clear();
            }
            catch (Exception ex) { Log.Write("Margin teardown (source map) failed: " + ex.Message); }
            Testing.TestHooks.UnregisterMargin(this);
            if (ReferenceEquals(s_lastFocused, this))
            {
                s_lastFocused = null;
            }
            DetachViewDesignerCommandFilter();
            _textView.GotAggregateFocus -= OnTextViewGotFocus;
            _root.KeyDown -= OnRootKeyDown;
            PreviewPackageState.PopOutChanged -= OnPopOutChanged;
            CollapsedChanged -= OnCollapsedChanged;
            LocationChanged -= OnLocationChanged;
            try
            {
                // A recreated margin set for this view must get a fresh preview, not this disposed one.
                _textView.Properties.RemoveProperty(typeof(XamlPreviewMargin));
                if (_buffer != null && _buffer.Properties.TryGetProperty(typeof(XamlPreviewMargin), out ITextView owner)
                    && ReferenceEquals(owner, _textView))
                {
                    _buffer.Properties.RemoveProperty(typeof(XamlPreviewMargin));
                }
                foreach (var slot in _slots.Values)
                {
                    slot.Host(null);
                }
            }
            catch (Exception ex) { Log.Write("Margin teardown (slots) failed: " + ex); }

            if (_hostControl != null)
            {
                _hostControl.SizeChanged -= OnHostSizeChanged;
            }
            try
            {
                _editDebounce.Stop();
                _editDebounce.Tick -= OnEditDebounceTick;
                if (_buffer != null)
                {
                    _buffer.Changed -= OnBufferChanged;
                }

                if (_textDocument != null)
                {
                    _textDocument.FileActionOccurred -= OnFileActionOccurred;
                }
            }
            catch (Exception ex) { Log.Write("Margin teardown (edit debounce) failed: " + ex); }

            try
            {
                _preview.ElementSelected -= OnPreviewerElementSelected;
                _preview.ContentPropMapChanged -= OnContentPropMapChanged;
                _preview.ContentRerendered -= OnContentRerendered;
                _preview.ErrorLocationClicked -= OnErrorLocationClicked;
                _preview.ReclaimFocus = null;
                _textView.Caret.PositionChanged -= OnCaretPositionChanged;
            }
            catch (Exception ex) { Log.Write("Margin teardown (selection sync) failed: " + ex); }

            (_preview as IDisposable)?.Dispose();
        }
    }
}

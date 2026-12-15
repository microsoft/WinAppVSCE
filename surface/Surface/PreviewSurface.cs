using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;

namespace Surface;

/// <summary>The data the surface hands the client when an element is picked in the preview surface.</summary>
internal sealed class DesignSelectionPayload
{
    public int Id;
    public string TypeName = "";
    public string? Name;
    public double X;
    public double Y;
    public double W;
    public double H;
    public double ActualW;
    public double ActualH;

    /// <summary>
    /// The authored-tree index path (e.g. <c>"0.1.0"</c>) of the selected element, relative to the content
    /// host: a sequence of child indices through <see cref="PreviewSurface.AuthoredChildren"/>. The client
    /// computes the identical path from the XAML source so selection maps to a text span (plan §41 #1/#2).
    /// Null when the element has no resolvable authored path.
    /// </summary>
    public string? Path;

    public List<DesignPropInfo> Props = new();
}

/// <summary>
/// The design-time interaction layer that wraps the hosted user content. It is a plain visual sandwich —
/// no VS/designer code — built from public WinUI APIs:
/// <list type="bullet">
///   <item>a gray "artboard" holding the user content inside a zoom-to-fit <see cref="Viewbox"/>;</item>
///   <item>a non-hit-testable <see cref="Canvas"/> adorner layer that draws the selection/hover chrome;</item>
///   <item>a transparent input overlay that — in <b>design mode</b> — eats pointer input so the app can't
///     be interacted with, and turns a click into a <see cref="VisualTreeHelper.FindElementsInHostCoordinates"/>
///     hit-test that selects the topmost user element.</item>
/// </list>
/// In <b>interact mode</b> the overlay is collapsed, so input flows to the live content (the original
/// behavior). Selection results are raised via <see cref="SelectionChanged"/>; the adorner is drawn in the
/// surface's own window (same compositor as the content) so it is always pixel-aligned with no airspace seam.
/// </summary>
internal sealed class PreviewSurface
{
    // Visual-Studio-designer selection blue.
    private static readonly Color AccentColor = Color.FromArgb(0xFF, 0x00, 0x78, 0xD4);
    private static readonly Color HoverColor = Color.FromArgb(0xFF, 0x60, 0xA0, 0xE0);

    private readonly Grid _artboard;
    private readonly Canvas _adornerCanvas;
    private readonly Border _inputOverlay;
    private readonly Canvas _chromeCanvas; // click-through previewer chrome (selection tag) above the input overlay
    private readonly Border _selectionTag; // accent chip at the selection's top-left: type + name + dims
    private readonly TextBlock _tagType;
    private readonly TextBlock _tagName;
    private readonly TextBlock _tagSize;
    private readonly TextBlock? _tagHidden;
    private readonly Button _actionsButton;
    private bool _selectedHidden;
    private readonly Flyout _zoomFlyout;
    private readonly Flyout _sizeFlyout;
    private readonly Flyout _actionsFlyout;
    private EventHandler<object>? _zoomFlyoutClosed;
    private EventHandler<object>? _sizeFlyoutClosed;
    private readonly FrameworkElement _contentHost; // the preview canvas — the hit-test subtree

    private readonly Rectangle _selectRect;
    private readonly Border _hoverOutline;

    private readonly Dictionary<FrameworkElement, int> _elToId = new();
    private readonly Dictionary<int, WeakReference<FrameworkElement>> _idToEl = new();
    private int _nextId = 1;

    private FrameworkElement? _selected;
    // The deepest authored element under the cursor for the current click sequence. Re-clicking the SAME spot
    // (leaf unchanged) walks the selection one level UP instead of re-picking the leaf — see PickForClick.
    private FrameworkElement? _walkLeaf;
    private bool _designMode = true;
    private bool _showBounds;

    // ---- artboard grid backdrop + zoom/pan (previewer polish) ----
    private readonly ScrollViewer _scroll;
    private readonly Border _board;         // the "page": fixed-size preview canvas, floated on the grid
    private readonly Microsoft.UI.Xaml.Shapes.Path _gridPath;        // faint grid backdrop that fills the artboard
    private readonly Microsoft.UI.Xaml.Shapes.Path _boundsPath;      // optional layout container boundary hairlines
    private readonly RectangleGeometry _boundsClip = new();
    private (int Count, long Hash, double ViewW, double ViewH)? _lastBoundsSignature;
    private readonly Border _zoomBar;       // in-surface zoom control (bottom-left corner)
    private TextBlock? _zoomLabel;
    private readonly double _canvasW;
    private readonly double _canvasH;
    private readonly (double w, double h)? _sizeOverride;
    private bool _fitMode = true;           // default: zoom-to-fit the pane, re-fitting on resize
    private bool _applyingFit;              // guards ViewChanged from clearing fit mode during a fit
    private bool _zoomInitialized;
    private bool _detached;
    private const double MinZoom = 0.10;
    private const double MaxZoom = 8.0;
    private const double GridSpacing = 24.0; // artboard grid square size (DIP)

    /// <summary>Raised (on the UI thread) when the user selects an element in design mode.</summary>
    public event Action<DesignSelectionPayload>? SelectionChanged;

    /// <summary>
    /// Raised (on the UI thread) after a live property edit (<see cref="SetProperty"/>) re-reads the selected
    /// element. Carries the same payload as <see cref="SelectionChanged"/> but is meant to refresh ONLY the
    /// property panel — the server maps it to an <c>ElementProps</c> send, not a <c>Selected</c>, so a property
    /// edit never nudges the editor caret (plan §41 #1).
    /// </summary>
    public event Action<DesignSelectionPayload>? PropsRefreshed;

    /// <summary>Raised (on the UI thread) when the user picks a canvas size preset, custom size, or orientation flip from the bottom-left pill. (0, 0) = Auto.</summary>
    public event Action<double, double>? CanvasSizeRequested;

    /// <summary>Raised (on the UI thread) when the user invokes an element action from the selection chip or right-click menu ("properties" or "openXaml").</summary>
    public event Action<string, string?>? ElementActionRequested;

    /// <summary>Full path of the previewed XAML document, used to resolve custom control XAML files in the element actions menu.</summary>
    public string? DocumentPath { get; set; }

    /// <summary>Raised on any pointer press inside the preview artboard so the host can transfer Win32 focus.</summary>
    public event Action? FocusRequested;

    public PreviewSurface(FrameworkElement contentHost, Color letterbox, (double w, double h)? sizeOverride = null)
    {
        _contentHost = contentHost;
        _sizeOverride = sizeOverride is { } s && s.w > 0 && s.h > 0 ? sizeOverride : null;

        _canvasW = (!double.IsNaN(contentHost.Width) && contentHost.Width > 0) ? contentHost.Width : 400;
        _canvasH = (!double.IsNaN(contentHost.Height) && contentHost.Height > 0) ? contentHost.Height : 300;

        // The "page": the fixed-size preview canvas floated on the artboard with a hairline edge, so it reads
        // as a sheet resting on the grid backdrop (Blend/WPF-designer feel). Zoom scales this board.
        _board = new Border
        {
            Width = _canvasW,
            Height = _canvasH,
            Child = contentHost,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0x00, 0x00, 0x00)),
            BorderThickness = new Thickness(1),
        };

        // Zoomable/scrollable viewport onto the board. The selection overlays stay OUTSIDE this ScrollViewer
        // (full-artboard siblings), so TransformToVisual / FindElementsInHostCoordinates keep the adorner and
        // hit-testing pixel-accurate at any zoom — we only reflow the chrome when the view changes.
        _scroll = new ScrollViewer
        {
            ZoomMode = ZoomMode.Enabled,
            MinZoomFactor = (float)MinZoom,
            MaxZoomFactor = (float)MaxZoom,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Enabled,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Content = _board,
        };

        // Faint grid backdrop that fills the artboard — geometry grows lazily in coarse steps and is clipped
        // to the live artboard bounds so continuous pane/window resizes never rebuild or re-tessellate the path.
        _gridPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Clip = _gridClip,
        };

        _adornerCanvas = new Canvas { IsHitTestVisible = false };

        _boundsPath = new Microsoft.UI.Xaml.Shapes.Path
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x88, 0x2B, 0x9C, 0xFF)),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 2 },
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Clip = _boundsClip,
        };
        _adornerCanvas.Children.Add(_boundsPath);

        _hoverOutline = new Border
        {
            BorderBrush = new SolidColorBrush(HoverColor),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _adornerCanvas.Children.Add(_hoverOutline);

        _selectRect = new Rectangle
        {
            Stroke = new SolidColorBrush(AccentColor),
            StrokeThickness = 1.5,
            Fill = new SolidColorBrush(Color.FromArgb(0x18, 0x00, 0x78, 0xD4)),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        _adornerCanvas.Children.Add(_selectRect);

        _inputOverlay = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        _inputOverlay.PointerPressed += OnPointerPressed;
        _inputOverlay.PointerMoved += OnPointerMoved;
        _inputOverlay.PointerExited += (_, _) => _hoverOutline.Visibility = Visibility.Collapsed;
        _inputOverlay.PointerReleased += EndPan;
        _inputOverlay.PointerCaptureLost += (_, _) => _panStart = null;

        var flyoutStyle = BuildOpaqueFlyoutPresenterStyle();
        _zoomFlyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top, FlyoutPresenterStyle = flyoutStyle };
        _sizeFlyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top, FlyoutPresenterStyle = flyoutStyle };

        // Selection tag: a compact click-through accent chip at the selection's top-left showing the element
        // TYPE, (if set) x:Name, and DIP dimensions (W×H). Properties live in the VS Properties tool window.
        _tagType = new TextBlock
        {
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _tagName = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 160,
        };
        _tagSize = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Opacity = 0.78,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        var tagPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        tagPanel.Children.Add(_tagType);
        tagPanel.Children.Add(_tagName);
        tagPanel.Children.Add(_tagSize);
        _tagHidden = new TextBlock
        {
            Text = "· not visible",
            FontSize = 11,
            FontStyle = Windows.UI.Text.FontStyle.Italic,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            Opacity = 0.85,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        _tagType.IsHitTestVisible = false;
        _tagName.IsHitTestVisible = false;
        _tagSize.IsHitTestVisible = false;
        tagPanel.Children.Add(_tagHidden);

        _actionsButton = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE712",
                FontSize = 11,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            },
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4, 1, 4, 1),
            Margin = new Thickness(2, 0, -2, 0),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
            IsTabStop = false,
        };
        AutomationProperties.SetName(_actionsButton, "Element actions");
        AutomationProperties.SetAutomationId(_actionsButton, "DesignActionsButton");
        ToolTipService.SetToolTip(_actionsButton, "Element actions");
        _actionsButton.PointerEntered += (_, _) => _actionsButton.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
        _actionsButton.PointerExited += (_, _) => _actionsButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _actionsButton.Click += (_, _) =>
        {
            FocusRequested?.Invoke();
            ShowElementActionsFlyout(_actionsButton, null);
        };
        tagPanel.Children.Add(_actionsButton);

        _actionsFlyout = new Flyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = BuildOpaqueFlyoutPresenterStyle(),
        };

        _selectionTag = new Border
        {
            Background = new SolidColorBrush(AccentColor),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1, 6, 1),
            Child = tagPanel,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = true,
        };
        _selectionTag.PointerPressed += (_, e) => e.Handled = true;

        _chromeCanvas = new Canvas { IsHitTestVisible = true };
        _chromeCanvas.Children.Add(_selectionTag);

        _artboard = new Grid { Background = new SolidColorBrush(letterbox) };
        _artboard.Children.Add(_gridPath);       // faint grid backdrop (bottom)
        _artboard.Children.Add(_scroll);         // the zoomable page/content
        _artboard.Children.Add(_adornerCanvas);  // selection chrome (screen space, constant thickness)
        _artboard.Children.Add(_inputOverlay);   // design-mode input eater (full artboard)
        _artboard.Children.Add(_chromeCanvas);   // selection tag
        _zoomBar = BuildZoomBar();
        _artboard.Children.Add(_zoomBar);        // zoom control (bottom-left corner)

        _artboard.SizeChanged += OnArtboardSizeChanged;
        _scroll.ViewChanged += OnScrollViewChanged;
        _scroll.LayoutUpdated += OnScrollLayoutUpdated; // extent/layout changes (zoom, resize, banner, new content)
        _scroll.Loaded += (_, _) => { if (!_zoomInitialized) { InitializeZoom(); } };
        _inputOverlay.PointerWheelChanged += OnOverlayWheel;
        _artboard.PointerWheelChanged += OnOverlayWheel;
        // In Interact mode, WinUI's ScrollViewer intercepts Shift+Wheel as vertical scroll instead of
        // panning horizontally. Handle Shift+Wheel on _board before _scroll consumes it.
        _board.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnInteractShiftWheel), false);
        // Clicking anywhere on the preview artboard (Select mode, Interact mode, or bottom pill) transfers
        // Win32 keyboard focus to the preview HWND so Space+drag and keyboard shortcuts work immediately.
        _artboard.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => FocusRequested?.Invoke()), true);
        // Any user scroll ends a pending BB-069 restore so it never fights the user.
        _scroll.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => CancelRestore()), true);
        _scroll.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => CancelRestore()), true);
        _scroll.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, _) => CancelRestore()), true);
        // BB SF5: a TeachingTip/Popup authored open draws in the window's popup layer — at 100%, outside the zoomed
        // board, and over the input overlay. Popups open asynchronously, so re-check after each layout pass.
        _contentHost.LayoutUpdated += OnContentHostLayoutUpdated;

        ApplyMode();
    }

    private void OnScrollLayoutUpdated(object? sender, object e)
    {
        if (_detached) { return; }
        UpdateOverlayInset();
        ReflowSelectionChrome();
        ReflowBoundsOverlay();
    }

    private void OnContentHostLayoutUpdated(object? sender, object e)
    {
        if (!_fitPending) { SuppressContentPopups(); }
    }

    /// <summary>True while one of this surface's own flyouts is open so Escape cancels/dismisses it instead of jumping to VS.</summary>
    internal bool HasOpenFlyout => _zoomFlyout.IsOpen || _sizeFlyout.IsOpen || _actionsFlyout.IsOpen;

    /// <summary>Unsubscribes global LayoutUpdated hooks and closes any open surface flyouts when unmounted.</summary>
    internal void Detach()
    {
        if (_detached) { return; }
        _detached = true;
        _fitPending = false;
        WatchSelectedSize(null);
        if (_viewStateTimer != null)
        {
            _viewStateTimer.Stop();
            _viewStateTimer.Tick -= OnViewStateTimerTick;
            _viewStateTimer = null;
        }
        _scroll.LayoutUpdated -= OnScrollLayoutUpdated;
        _contentHost.LayoutUpdated -= OnContentHostLayoutUpdated;
        _artboard.SizeChanged -= OnArtboardSizeChanged;
        _scroll.ViewChanged -= OnScrollViewChanged;
        if (_zoomFlyoutClosed != null) { _zoomFlyout.Closed -= _zoomFlyoutClosed; _zoomFlyoutClosed = null; }
        if (_sizeFlyoutClosed != null) { _sizeFlyout.Closed -= _sizeFlyoutClosed; _sizeFlyoutClosed = null; }
        try { _zoomFlyout.Hide(); } catch { }
        try { _sizeFlyout.Hide(); } catch { }
        try { _actionsFlyout.Hide(); } catch { }
        _boundsPath.Data = null;
        _lastBoundsSignature = null;
    }

    // ---- content popups (BB SF5) ---------------------------------------------------

    private const string SurfaceFlyoutTag = "WinUIXamlPreview.SurfaceFlyout";

    private readonly List<(Microsoft.UI.Xaml.Controls.Primitives.Popup Popup, UIElement Child, Visibility Visibility, bool LightDismiss)> _hiddenPopups = new();

    private bool IsOwnSurfaceFlyout(UIElement child)
    {
        if (child is not FlyoutPresenter fp)
        {
            return false;
        }

        if (Equals(fp.Tag, SurfaceFlyoutTag))
        {
            return true;
        }

        if (fp.Content is FrameworkElement fe && Equals(fe.Tag, SurfaceFlyoutTag))
        {
            return true;
        }

        return fp.Content is not null &&
            (ReferenceEquals(fp.Content, _zoomFlyout.Content) ||
             ReferenceEquals(fp.Content, _sizeFlyout.Content));
    }

    /// <summary>In Design mode, hides the page's own open popups (TeachingTip, an open Popup) so they can't eat
    /// selection clicks or draw outside the artboard. Interact mode restores them (<see cref="RestoreContentPopups"/>).</summary>
    private void SuppressContentPopups()
    {
        if (_detached || !_designMode || !_contentHost.IsLoaded || _contentHost.XamlRoot is not { } xamlRoot)
        {
            return;
        }

        try
        {
            foreach (var p in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                if (p.Child is not { } child || child is ToolTip ||
                    IsOwnSurfaceFlyout(child) ||
                    _hiddenPopups.Exists(h => ReferenceEquals(h.Popup, p)))
                {
                    continue;
                }

                _hiddenPopups.Add((p, child, child.Visibility, p.IsLightDismissEnabled));
                p.IsLightDismissEnabled = false;
                child.Visibility = Visibility.Collapsed;
                App.Log($"SF5: hid open content popup ({child.GetType().Name}) in Design mode.");
            }
        }
        catch (Exception ex)
        {
            App.Log("SF5: popup suppression failed: " + ex.Message);
        }
    }

    private void RestoreContentPopups()
    {
        foreach (var h in _hiddenPopups)
        {
            try
            {
                h.Child.Visibility = h.Visibility;
                h.Popup.IsLightDismissEnabled = h.LightDismiss;
            }
            catch
            {
                // The popup's owner may be gone; nothing to restore.
            }
        }
        _hiddenPopups.Clear();
    }

    /// <summary>The root visual to mount as the render window's content.</summary>
    public Grid Root => _artboard;

    // ---- artboard grid backdrop + zoom control ----------------------------------

    private Border BuildZoomBar()
    {
        var p = IdeChrome;
        _zoomLabel = new TextBlock
        {
            Text = "100%",
            FontSize = 11,
            Foreground = new SolidColorBrush(p.Text),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        var outBtn = MakeZoomButton("\uE738", "Zoom out (Ctrl+scroll)", "PreviewZoomOut");
        outBtn.Click += (_, _) => ChangeZoom(_scroll.ZoomFactor / 1.25, null, keepFit: false);
        var inBtn = MakeZoomButton("\uE710", "Zoom in (Ctrl+scroll)", "PreviewZoomIn");
        inBtn.Click += (_, _) => ChangeZoom(_scroll.ZoomFactor * 1.25, null, keepFit: false);
        var fitBtn = MakeZoomButton("\uE9A6", "Zoom to fit", "PreviewZoomFit");
        fitBtn.Click += (_, _) => ApplyFit();

        var labelBtn = new Button
        {
            Content = _zoomLabel,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 2, 5, 2),
            MinWidth = 40,
            MinHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AttachChromeHover(labelBtn);
        ToolTipService.SetToolTip(labelBtn, "Zoom level");
        AutomationProperties.SetName(labelBtn, "Zoom level");
        AutomationProperties.SetAutomationId(labelBtn, "PreviewZoomLabel");
        labelBtn.Click += (_, _) => ShowZoomFlyout(labelBtn);

        var dividerBrush = new SolidColorBrush(p.Border);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(outBtn);
        panel.Children.Add(labelBtn);
        panel.Children.Add(inBtn);
        panel.Children.Add(new Border { Width = 1, Height = 14, Margin = new Thickness(4, 0, 4, 0), Background = dividerBrush });
        panel.Children.Add(fitBtn);

        var dimsText = ZoomMath.FormatDimensions(_canvasW, _canvasH);
        if (!string.IsNullOrEmpty(dimsText))
        {
            panel.Children.Add(new Border { Width = 1, Height = 14, Margin = new Thickness(4, 0, 4, 0), Background = dividerBrush });

            var sizePanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            sizePanel.Children.Add(new TextBlock
            {
                Text = dimsText,
                FontSize = 11,
                Foreground = new SolidColorBrush(p.Text),
                VerticalAlignment = VerticalAlignment.Center,
            });
            sizePanel.Children.Add(new FontIcon
            {
                Glyph = "\uE70D",
                FontSize = 8,
                Foreground = new SolidColorBrush(p.Muted),
                VerticalAlignment = VerticalAlignment.Center,
            });

            var sizeBtn = new Button
            {
                Content = sizePanel,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 2, 5, 2),
                MinWidth = 0,
                MinHeight = 22,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AttachChromeHover(sizeBtn);
            ToolTipService.SetToolTip(sizeBtn, $"Canvas size: {CanvasSizeDescription()}");
            AutomationProperties.SetName(sizeBtn, $"Canvas size {dimsText}");
            AutomationProperties.SetAutomationId(sizeBtn, "PreviewCanvasDimensions");
            sizeBtn.Click += (_, _) => ShowSizeFlyout(sizeBtn);
            panel.Children.Add(sizeBtn);

            if (CanFlipCanvasOrientation())
            {
                var flipBtn = MakeZoomButton("\uE7AD", FlipCanvasTooltip(), "PreviewCanvasFlip");
                flipBtn.Click += (_, _) => CanvasSizeRequested?.Invoke(_canvasH, _canvasW);
                panel.Children.Add(flipBtn);
            }
        }

        // Solid opaque VS-matched surface so bright artboard controls never bleed through the pill.
        return new Border
        {
            RequestedTheme = FlyoutElementTheme,
            Child = panel,
            Background = new SolidColorBrush(p.Surface),
            BorderBrush = new SolidColorBrush(p.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(3, 2, 3, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 0, 8),
        };
    }

    private static readonly (string Name, double W, double H)[] CanvasSizePresets =
    {
        ("Auto",    0,    0),
        ("Narrow",  360,  640),
        ("Tablet",  768,  1024),
        ("Desktop", 1280, 800),
        ("Full HD", 1920, 1080),
    };

    private bool CanFlipCanvasOrientation() =>
        _canvasW > 0 && _canvasH > 0 && Math.Abs(_canvasW - _canvasH) > 0.5;

    private string FlipCanvasLabel()
    {
        var target = _canvasW > _canvasH ? "Portrait" : "Landscape";
        return $"Flip to {target} ({Math.Round(_canvasH):0}\u00d7{Math.Round(_canvasW):0})";
    }

    private string FlipCanvasTooltip() => FlipCanvasLabel();

    private string CanvasSizeDescription()
    {
        var dims = ZoomMath.FormatDimensions(_canvasW, _canvasH);
        if (_sizeOverride is null)
        {
            return $"Auto ({dims} DIP)";
        }

        foreach (var p in CanvasSizePresets)
        {
            if (p.W > 0 && Math.Abs(p.W - _sizeOverride.Value.w) < 0.5 && Math.Abs(p.H - _sizeOverride.Value.h) < 0.5)
            {
                return $"{p.Name} ({dims} DIP)";
            }
        }

        return $"Custom ({dims} DIP)";
    }

    // Embedded WS_CHILD HWNDs cannot compose WinUI 3's default acrylic FlyoutPresenter background,
    // which turns Flyouts transparent. Paint an explicit solid VS-matched background + border on both
    // the presenter and inner wrapper, and force RequestedTheme to match the host IDE (not the Windows
    // OS theme, since Surface.exe runs with SURFACE_THEME=Default).
    private readonly record struct IdeChromePalette(
        bool IsDark, Color Surface, Color Border, Color Input, Color Text, Color Muted, Color Hover, Color Accent);

    private static readonly IdeChromePalette IdeChrome = LoadIdeChromePalette();

    private static ElementTheme FlyoutElementTheme => IdeChrome.IsDark ? ElementTheme.Dark : ElementTheme.Light;

    private static IdeChromePalette LoadIdeChromePalette()
    {
        bool isDark = Application.Current?.RequestedTheme == ApplicationTheme.Dark;
        string? raw = Environment.GetEnvironmentVariable("SURFACE_IDE_CHROME");
        var map = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(raw))
        {
            foreach (string part in raw.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Equals("dark", StringComparison.OrdinalIgnoreCase)) { isDark = true; continue; }
                if (part.Equals("light", StringComparison.OrdinalIgnoreCase)) { isDark = false; continue; }
                int eq = part.IndexOf('=');
                if (eq > 0 && TryParseHexColor(part[(eq + 1)..], out Color c))
                {
                    map[part[..eq]] = c;
                }
            }
        }

        Color Get(string key, Color darkFallback, Color lightFallback) =>
            map.TryGetValue(key, out Color c) ? c : (isDark ? darkFallback : lightFallback);

        return new IdeChromePalette(
            IsDark: isDark,
            Surface: Get("bg", Color.FromArgb(0xFF, 0x25, 0x25, 0x26), Color.FromArgb(0xFF, 0xF5, 0xF5, 0xF5)),
            Border: Get("border", Color.FromArgb(0xFF, 0x3F, 0x3F, 0x46), Color.FromArgb(0xFF, 0xCC, 0xCC, 0xCC)),
            Input: Get("input", Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E), Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            Text: Get("text", Color.FromArgb(0xFF, 0xF1, 0xF1, 0xF1), Color.FromArgb(0xFF, 0x1E, 0x1E, 0x1E)),
            Muted: Get("muted", Color.FromArgb(0xFF, 0x9E, 0x9E, 0x9E), Color.FromArgb(0xFF, 0x6E, 0x6E, 0x6E)),
            Hover: Get("hover", Color.FromArgb(0xFF, 0x3E, 0x3E, 0x40), Color.FromArgb(0xFF, 0xE5, 0xE5, 0xE5)),
            Accent: Get("accent", Color.FromArgb(0xFF, 0x00, 0x7A, 0xCC), Color.FromArgb(0xFF, 0x00, 0x5F, 0xB8)));
    }

    private static bool TryParseHexColor(string hex, out Color color)
    {
        color = default;
        if (string.IsNullOrEmpty(hex) || hex[0] != '#' || hex.Length != 7)
        {
            return false;
        }
        if (byte.TryParse(hex.AsSpan(1, 2), System.Globalization.NumberStyles.HexNumber, null, out byte r) &&
            byte.TryParse(hex.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber, null, out byte g) &&
            byte.TryParse(hex.AsSpan(5, 2), System.Globalization.NumberStyles.HexNumber, null, out byte b))
        {
            color = Color.FromArgb(0xFF, r, g, b);
            return true;
        }
        return false;
    }

    private static Style BuildOpaqueFlyoutPresenterStyle()
    {
        var p = IdeChrome;
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.TagProperty, SurfaceFlyoutTag));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, FlyoutElementTheme));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(p.Surface)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new SolidColorBrush(p.Border)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(4)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        return style;
    }

    private static Border WrapOpaqueFlyoutBody(UIElement child, double padding = 6) => new()
    {
        Tag = SurfaceFlyoutTag,
        RequestedTheme = FlyoutElementTheme,
        Child = child,
        Background = new SolidColorBrush(IdeChrome.Surface),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(padding),
    };

    private static void AttachChromeHover(Button button, Brush? resting = null)
    {
        var idle = resting ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = new SolidColorBrush(IdeChrome.Hover);
        button.PointerEntered += (_, _) => { if (button.IsEnabled) { button.Background = hover; } };
        button.PointerExited += (_, _) => button.Background = idle;
    }

    private static TextBox MakeFlyoutInput(string text, string placeholder, string name, string automationId, double width = double.NaN)
    {
        var p = IdeChrome;
        var tb = new TextBox
        {
            RequestedTheme = FlyoutElementTheme,
            Text = text,
            PlaceholderText = placeholder,
            FontSize = 12,
            MinWidth = 0,
            MinHeight = 24,
            Height = 24,
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(3),
            IsSpellCheckEnabled = false,
            Background = new SolidColorBrush(p.Input),
            Foreground = new SolidColorBrush(p.Text),
            BorderBrush = new SolidColorBrush(p.Border),
        };
        if (!double.IsNaN(width))
        {
            tb.Width = width;
        }
        // Collapse WinUI's built-in "DeleteButton" (×) inside narrow numeric inputs so values like
        // "1024" never clip to "024".
        tb.Loaded += OnFlyoutInputLoaded;
        AutomationProperties.SetName(tb, name);
        AutomationProperties.SetAutomationId(tb, automationId);
        return tb;
    }

    private static void OnFlyoutInputLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not DependencyObject root) { return; }
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (cur is Button b && b.Name == "DeleteButton")
            {
                b.Visibility = Visibility.Collapsed;
                b.IsTabStop = false;
                return;
            }
            int count = VisualTreeHelper.GetChildrenCount(cur);
            for (int i = 0; i < count; i++)
            {
                queue.Enqueue(VisualTreeHelper.GetChild(cur, i));
            }
        }
    }

    private static readonly double[] ZoomPresets = { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0, 4.0 };

    private void ShowZoomFlyout(FrameworkElement anchor)
    {
        var p = IdeChrome;
        var body = new StackPanel { Spacing = 1, MinWidth = 140 };

        var inputRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var initialText = $"{Math.Round(_scroll.ZoomFactor * 100):0}";
        var input = MakeFlyoutInput(
            initialText,
            "Zoom %",
            "Custom zoom percentage",
            "PreviewZoomCustomInput");
        bool commitHandled = false;

        bool TryCommitZoom()
        {
            if (!ZoomMath.TryParseZoomPercent(input.Text, MinZoom, MaxZoom, out double factor))
            {
                return false;
            }
            commitHandled = true;
            ChangeZoom(factor, null, keepFit: false);
            return true;
        }

        body.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                commitHandled = true;
                _zoomFlyout.Hide();
                e.Handled = true;
            }
        };
        input.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                if (TryCommitZoom())
                {
                    _zoomFlyout.Hide();
                }
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                commitHandled = true;
                _zoomFlyout.Hide();
                e.Handled = true;
            }
        };
        Grid.SetColumn(input, 0);

        var pct = new TextBlock
        {
            Text = "%",
            FontSize = 11,
            Foreground = new SolidColorBrush(p.Muted),
            Margin = new Thickness(5, 0, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(pct, 1);

        inputRow.Children.Add(input);
        inputRow.Children.Add(pct);
        body.Children.Add(inputRow);

        body.Children.Add(MakeFlyoutOptionButton("Fit to view", null, isCurrent: _fitMode, enabled: true, onClick: () =>
        {
            commitHandled = true;
            ApplyFit();
            _zoomFlyout.Hide();
        }));

        bool canFitSelection = _designMode && _selected != null && !_selectedHidden;
        body.Children.Add(MakeFlyoutOptionButton("Fit selection", null, isCurrent: false, enabled: canFitSelection, onClick: () =>
        {
            commitHandled = true;
            FitSelection();
            _zoomFlyout.Hide();
        }));

        body.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(2, 3, 2, 3),
            Background = new SolidColorBrush(p.Border),
            Opacity = 0.65,
        });

        double currentZoom = _scroll.ZoomFactor;
        foreach (double preset in ZoomPresets)
        {
            double z = preset;
            bool isCurrent = !_fitMode && Math.Abs(currentZoom - z) < 0.01;
            body.Children.Add(MakeFlyoutOptionButton($"{Math.Round(z * 100):0}%", null, isCurrent, enabled: true, onClick: () =>
            {
                commitHandled = true;
                Point? pt = Math.Abs(z - 1.0) < 0.001 ? new Point(0, 0) : null;
                ChangeZoom(z, pt, keepFit: false);
                _zoomFlyout.Hide();
            }));
        }

        if (_zoomFlyoutClosed != null)
        {
            _zoomFlyout.Closed -= _zoomFlyoutClosed;
            _zoomFlyoutClosed = null;
        }
        _zoomFlyoutClosed = (_, _) =>
        {
            if (_zoomFlyoutClosed != null)
            {
                _zoomFlyout.Closed -= _zoomFlyoutClosed;
                _zoomFlyoutClosed = null;
            }
            if (!commitHandled && !string.Equals(input.Text.Trim(), initialText, StringComparison.Ordinal))
            {
                TryCommitZoom();
            }
        };
        _zoomFlyout.Closed += _zoomFlyoutClosed;

        _zoomFlyout.Content = WrapOpaqueFlyoutBody(body);
        _zoomFlyout.ShowAt(anchor);
        input.Focus(FocusState.Programmatic);
        input.SelectAll();
    }

    private void ShowSizeFlyout(FrameworkElement anchor)
    {
        var p = IdeChrome;
        var body = new StackPanel { Spacing = 1, MinWidth = 176 };

        var inputRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var initialW = $"{Math.Round(_canvasW):0}";
        var initialH = $"{Math.Round(_canvasH):0}";
        var wInput = MakeFlyoutInput(initialW, "W", "Canvas width (DIP)", "PreviewCanvasWidthInput");
        var hInput = MakeFlyoutInput(initialH, "H", "Canvas height (DIP)", "PreviewCanvasHeightInput");
        bool commitHandled = false;

        bool TryCommitSize(bool hideFlyout)
        {
            if (!ZoomMath.TryParseCanvasDimension(wInput.Text, out double w) ||
                !ZoomMath.TryParseCanvasDimension(hInput.Text, out double h))
            {
                return false;
            }
            commitHandled = true;
            if (hideFlyout)
            {
                _sizeFlyout.Hide();
            }
            CanvasSizeRequested?.Invoke(w, h);
            return true;
        }

        body.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                commitHandled = true;
                _sizeFlyout.Hide();
                e.Handled = true;
            }
        };

        KeyEventHandler onKey = (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                TryCommitSize(hideFlyout: true);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Escape)
            {
                commitHandled = true;
                _sizeFlyout.Hide();
                e.Handled = true;
            }
        };
        wInput.KeyDown += onKey;
        hInput.KeyDown += onKey;

        var times = new TextBlock
        {
            Text = "\u00d7",
            FontSize = 11,
            Foreground = new SolidColorBrush(p.Muted),
            Margin = new Thickness(6, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(wInput, 0);
        Grid.SetColumn(times, 1);
        Grid.SetColumn(hInput, 2);
        inputRow.Children.Add(wInput);
        inputRow.Children.Add(times);
        inputRow.Children.Add(hInput);
        body.Children.Add(inputRow);

        body.Children.Add(new Border
        {
            Height = 1,
            Margin = new Thickness(2, 3, 2, 3),
            Background = new SolidColorBrush(p.Border),
            Opacity = 0.65,
        });

        foreach (var preset in CanvasSizePresets)
        {
            bool isAuto = preset.W <= 0 || preset.H <= 0;
            bool isCurrent = isAuto
                ? _sizeOverride is null
                : _sizeOverride is { } o && Math.Abs(o.w - preset.W) < 0.5 && Math.Abs(o.h - preset.H) < 0.5;
            string? detail = isAuto ? null : $"{preset.W:0}\u00d7{preset.H:0}";
            double pw = preset.W, ph = preset.H;
            body.Children.Add(MakeFlyoutOptionButton(preset.Name, detail, isCurrent, enabled: true, onClick: () =>
            {
                commitHandled = true;
                _sizeFlyout.Hide();
                CanvasSizeRequested?.Invoke(pw, ph);
            }));
        }

        if (_sizeFlyoutClosed != null)
        {
            _sizeFlyout.Closed -= _sizeFlyoutClosed;
            _sizeFlyoutClosed = null;
        }
        _sizeFlyoutClosed = (_, _) =>
        {
            if (_sizeFlyoutClosed != null)
            {
                _sizeFlyout.Closed -= _sizeFlyoutClosed;
                _sizeFlyoutClosed = null;
            }
            bool dirty = !string.Equals(wInput.Text.Trim(), initialW, StringComparison.Ordinal) ||
                         !string.Equals(hInput.Text.Trim(), initialH, StringComparison.Ordinal);
            if (!commitHandled && dirty)
            {
                TryCommitSize(hideFlyout: false);
            }
        };
        _sizeFlyout.Closed += _sizeFlyoutClosed;

        _sizeFlyout.Content = WrapOpaqueFlyoutBody(body);
        _sizeFlyout.ShowAt(anchor);
        wInput.Focus(FocusState.Programmatic);
        wInput.SelectAll();
    }

    private void ShowElementActionsFlyout(FrameworkElement anchor, Point? position)
    {
        if (!_designMode || _selected is not { } target)
        {
            return;
        }

        var p = IdeChrome;
        var body = new StackPanel { Spacing = 1, MinWidth = 148 };
        bool hasTopActions = false;

        var targetType = target.GetType();
        var controlXaml = CustomControlXamlLocator.Find(DocumentPath, targetType.FullName, targetType.Name);
        if (!string.IsNullOrEmpty(controlXaml))
        {
            var pathToOpen = controlXaml!;
            var fileName = System.IO.Path.GetFileName(pathToOpen);
            body.Children.Add(MakeFlyoutOptionButton($"Open {fileName}", null, isCurrent: false, enabled: true, onClick: () =>
            {
                _actionsFlyout.Hide();
                ElementActionRequested?.Invoke("openXaml", pathToOpen);
            }, reserveCheckColumn: false));
            hasTopActions = true;
        }
        else
        {
            foreach (var (fileName, pathToOpen) in FindItemTemplateControlXamls(target))
            {
                var capturedPath = pathToOpen;
                body.Children.Add(MakeFlyoutOptionButton($"Open {fileName}", "ItemTemplate", isCurrent: false, enabled: true, onClick: () =>
                {
                    _actionsFlyout.Hide();
                    ElementActionRequested?.Invoke("openXaml", capturedPath);
                }, reserveCheckColumn: false));
                hasTopActions = true;
            }
        }

        var parent = AuthoredParentOf(target);
        if (parent != null)
        {
            var parentElement = parent;
            body.Children.Add(MakeFlyoutOptionButton("Select Parent", parentElement.GetType().Name, isCurrent: false, enabled: true, onClick: () =>
            {
                _actionsFlyout.Hide();
                SelectElement(parentElement);
            }, reserveCheckColumn: false));
            hasTopActions = true;
        }

        if (hasTopActions)
        {
            body.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(4, 3, 4, 3),
                Background = new SolidColorBrush(p.Border),
                Opacity = 0.65,
            });
        }

        body.Children.Add(MakeFlyoutOptionButton("Properties", null, isCurrent: false, enabled: true, onClick: () =>
        {
            _actionsFlyout.Hide();
            ElementActionRequested?.Invoke("properties", null);
        }, reserveCheckColumn: false));

        _actionsFlyout.FlyoutPresenterStyle = BuildOpaqueFlyoutPresenterStyle();
        _actionsFlyout.Content = WrapOpaqueFlyoutBody(body, padding: 4);
        if (position is { } pt)
        {
            _actionsFlyout.ShowAt(anchor, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = pt });
        }
        else
        {
            _actionsFlyout.ShowAt(anchor);
        }
    }

    private FrameworkElement? AuthoredParentOf(FrameworkElement element)
    {
        AuthoredSet();
        return _authoredParent.TryGetValue(element, out var parent) &&
               parent is FrameworkElement fe &&
               !ReferenceEquals(fe, _contentHost)
            ? fe
            : null;
    }

    private void SelectElement(FrameworkElement element)
    {
        _selected = element;
        _walkLeaf = null;
        _hoverOutline.Visibility = Visibility.Collapsed;
        SelectAndReport(element);
    }

    private static Button MakeFlyoutOptionButton(
        string label,
        string? detail,
        bool isCurrent,
        bool enabled,
        Action onClick,
        bool reserveCheckColumn = true)
    {
        var p = IdeChrome;
        var row = new Grid { ColumnSpacing = 12 };
        int nameCol = 0;
        if (reserveCheckColumn)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            nameCol = 1;
        }
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!string.IsNullOrEmpty(detail))
        {
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        if (reserveCheckColumn && isCurrent)
        {
            var check = new FontIcon
            {
                Glyph = "\uE73E",
                FontSize = 10,
                Foreground = new SolidColorBrush(p.Text),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(check, 0);
            row.Children.Add(check);
        }

        var nameBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(enabled ? p.Text : p.Muted),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(nameBlock, nameCol);
        row.Children.Add(nameBlock);

        if (!string.IsNullOrEmpty(detail))
        {
            var detailBlock = new TextBlock
            {
                Text = detail,
                FontSize = 11,
                Foreground = new SolidColorBrush(p.Muted),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            Grid.SetColumn(detailBlock, nameCol + 1);
            row.Children.Add(detailBlock);
        }

        var b = new Button
        {
            RequestedTheme = FlyoutElementTheme,
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = reserveCheckColumn ? new Thickness(6, 3, 6, 3) : new Thickness(8, 3, 8, 3),
            MinHeight = 24,
            IsEnabled = enabled,
        };
        AttachChromeHover(b);
        AutomationProperties.SetName(b, string.IsNullOrEmpty(detail) ? label : $"{label} {detail}");
        b.Click += (_, _) => onClick();
        return b;
    }

    private void FitSelection()
    {
        if (_selected == null || _selectedHidden) { return; }
        try
        {
            var pt = _selected.TransformToVisual(_board).TransformPoint(new Point(0, 0));
            double w = _selected.ActualWidth, h = _selected.ActualHeight;
            if (w <= 0 || h <= 0) { return; }

            double vw = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _artboard.ActualWidth;
            double vh = _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : _artboard.ActualHeight;
            var (zoom, offX, offY) = ZoomMath.FitRectView(pt.X, pt.Y, w, h, vw, vh, _canvasW, _canvasH, MinZoom, MaxZoom);

            CancelRestore();
            _fitMode = false;
            _fitTargetZoom = double.NaN;
            _scroll.ChangeView(offX, offY, (float)zoom, true);
            UpdateZoomLabel(zoom);
        }
        catch (Exception ex) { App.Log("FitSelection failed: " + ex.Message); }
    }

    private Button MakeZoomButton(string glyph, string tooltip, string automationId)
    {
        var b = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 11 },
            Foreground = new SolidColorBrush(IdeChrome.Text),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(5, 2, 5, 2),
            MinWidth = 22,
            MinHeight = 22,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AttachChromeHover(b);
        ToolTipService.SetToolTip(b, tooltip);
        AutomationProperties.SetName(b, tooltip);
        AutomationProperties.SetAutomationId(b, automationId);
        return b;
    }

    private readonly RectangleGeometry _gridClip = new();
    private double _gridBuiltW;
    private double _gridBuiltH;
    private bool _fitPending;
    private DispatcherTimer? _viewStateTimer;
    private ViewState? _lastSentViewState;

    private void OnArtboardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        RebuildGrid(e.NewSize.Width, e.NewSize.Height);
        if (_hoverOutline.Visibility != Visibility.Collapsed)
        {
            _hoverOutline.Visibility = Visibility.Collapsed;
        }
        if (!_zoomInitialized) { InitializeZoom(); }
        else if (_fitMode) { ScheduleApplyFit(); }
        else { ContinueRestore(); }
        ReflowSelectionChrome();
    }

    // Coalesce fit-zoom updates onto a Low-priority queue tick so bursts of WM_SIZE events during fast
    // splitter/window drags collapse to one ScrollViewer.ChangeView per rendered frame instead of queuing up.
    private void ScheduleApplyFit()
    {
        if (_fitPending) { return; }
        var dq = _artboard.DispatcherQueue;
        if (dq == null)
        {
            ApplyFit();
            return;
        }

        _fitPending = true;
        if (!dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _fitPending = false;
            if (_detached || !_fitMode) { return; }
            ApplyFit();
            SuppressContentPopups();
        }))
        {
            _fitPending = false;
            ApplyFit();
        }
    }

    private void ScheduleViewStateChanged()
    {
        if (ViewStateChanged == null) { return; }
        if (_viewStateTimer == null)
        {
            _viewStateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _viewStateTimer.Tick += OnViewStateTimerTick;
        }
        _viewStateTimer.Stop();
        _viewStateTimer.Start();
    }

    private void OnViewStateTimerTick(object? sender, object e)
    {
        _viewStateTimer?.Stop();
        if (_detached || !_zoomInitialized) { return; }
        var state = CaptureViewState();
        if (_lastSentViewState is { } prev &&
            prev.Fit == state.Fit &&
            Math.Abs(prev.Zoom - state.Zoom) < 0.001 &&
            Math.Abs(prev.OffsetX - state.OffsetX) < 0.5 &&
            Math.Abs(prev.OffsetY - state.OffsetY) < 0.5)
        {
            return;
        }
        _lastSentViewState = state;
        ViewStateChanged?.Invoke(state);
    }

    /// <summary>Zoom/scroll snapshot carried from one preview surface to the next across a live re-host.</summary>
    public readonly record struct ViewState(bool Fit, double Zoom, double OffsetX, double OffsetY);

    /// <summary>The view to start in (from the previous surface). Null = zoom-to-fit.</summary>
    internal ViewState? InitialView { get; set; }

    internal ViewState CaptureViewState() =>
        !_zoomInitialized && InitialView is { } pending
            ? pending // not laid out yet (e.g. a quick re-host right after a restore): pass the restore along
            : _pendingRestore is { } r && DateTime.UtcNow <= r.Until
                ? new(false, r.Zoom, r.X, r.Y) // still growing into the restored offset: don't save the clamp
                : new(_fitMode || !_zoomInitialized, _scroll.ZoomFactor, _scroll.HorizontalOffset, _scroll.VerticalOffset);

    /// <summary>
    /// BB-069: the restored offset is clamped while the re-hosted page is still smaller than before (it renders
    /// after the first layout), so an in-place edit kept the zoom but jumped to the top. The target is re-applied
    /// as the extent grows, until it is reached, the user scrolls, or a short window passes.
    /// </summary>
    private (double X, double Y, float Zoom, DateTime Until)? _pendingRestore;

    private void ContinueRestore()
    {
        if (_pendingRestore is not { } p)
        {
            return;
        }
        double x = _scroll.HorizontalOffset, y = _scroll.VerticalOffset;
        if (DateTime.UtcNow > p.Until || (Math.Abs(x - p.X) <= 1 && Math.Abs(y - p.Y) <= 1))
        {
            _pendingRestore = null;
            return;
        }
        double maxX = Math.Max(0, _scroll.ExtentWidth - _scroll.ViewportWidth);
        double maxY = Math.Max(0, _scroll.ExtentHeight - _scroll.ViewportHeight);
        double nx = Math.Min(p.X, maxX), ny = Math.Min(p.Y, maxY);
        if (nx > x + 1 || ny > y + 1)
        {
            _scroll.ChangeView(nx, ny, null, true);
        }
    }

    private void CancelRestore() => _pendingRestore = null;

    private void InitializeZoom()
    {
        if (InitialView is { Fit: false } v && v.Zoom > 0)
        {
            double vw = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _artboard.ActualWidth;
            if (vw <= 0) { return; }
            _zoomInitialized = true;
            _fitMode = false;
            App.Log($"Restoring view: zoom {v.Zoom:0.###} offset {v.OffsetX:0},{v.OffsetY:0}");
            _scroll.ChangeView(v.OffsetX, v.OffsetY, (float)Math.Max(MinZoom, Math.Min(MaxZoom, v.Zoom)), true);
            _pendingRestore = (v.OffsetX, v.OffsetY, (float)v.Zoom, DateTime.UtcNow.AddSeconds(3));
            UpdateZoomLabel(v.Zoom);
            return;
        }
        ApplyFit();
    }

    private void OnScrollViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        // Only a user zoom (pinch) leaves fit mode. ChangeView may raise ViewChanged after ApplyFit has returned, and
        // during a pane resize (BB-012) the event reports the zoom of an earlier fit while the viewport has already
        // changed — neither is the user zooming, and the artboard's SizeChanged re-fits to the final size.
        double vw = _scroll.ViewportWidth, vh = _scroll.ViewportHeight;
        bool resized = vw != _lastViewportWidth || vh != _lastViewportHeight;
        _lastViewportWidth = vw;
        _lastViewportHeight = vh;
        if (_fitMode && !_applyingFit && !resized && !IsFitZoom(_scroll.ZoomFactor)) { _fitMode = false; }
        UpdateZoomLabel(_scroll.ZoomFactor);
        UpdateOverlayInset();
        ReflowSelectionChrome();
        ReflowBoundsOverlay();
        if (!e.IsIntermediate) { ContinueRestore(); }
        if (!e.IsIntermediate && _zoomInitialized) { ScheduleViewStateChanged(); }
    }

    private double _lastViewportWidth;
    private double _lastViewportHeight;
    private double _fitTargetZoom = double.NaN;

    /// <summary>Raised (UI thread) when the user's zoom/scroll settles, so the client can restore it on a new surface.</summary>
    public event Action<ViewState>? ViewStateChanged;

    private double ComputeFitZoom()
    {
        double vw = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _artboard.ActualWidth;
        double vh = _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : _artboard.ActualHeight;
        if (vw <= 0 || vh <= 0 || _canvasW <= 0 || _canvasH <= 0) { return double.NaN; }
        double fit = Math.Min(vw / _canvasW, vh / _canvasH) * 0.94;
        return Math.Max(MinZoom, Math.Min(fit, 1.0));
    }

    private bool IsFitZoom(double zoom) =>
        Math.Abs(zoom - ComputeFitZoom()) < 0.002 || Math.Abs(zoom - _fitTargetZoom) < 0.002;

    private void RebuildGrid(double w, double h)
    {
        if (w <= 0 || h <= 0)
        {
            _gridClip.Rect = new Rect(0, 0, 0, 0);
            return;
        }

        _gridClip.Rect = new Rect(0, 0, w, h);
        if (w <= _gridBuiltW && h <= _gridBuiltH && _gridPath.Data != null)
        {
            return;
        }

        const double step = 512.0;
        double targetW = Math.Max(1536.0, Math.Ceiling(w / step) * step);
        double targetH = Math.Max(1024.0, Math.Ceiling(h / step) * step);
        var gg = new GeometryGroup();
        for (double x = 0; x <= targetW; x += GridSpacing)
            gg.Children.Add(new LineGeometry { StartPoint = new Point(x, 0), EndPoint = new Point(x, targetH) });
        for (double y = 0; y <= targetH; y += GridSpacing)
            gg.Children.Add(new LineGeometry { StartPoint = new Point(0, y), EndPoint = new Point(targetW, y) });
        _gridBuiltW = targetW;
        _gridBuiltH = targetH;
        _gridPath.Data = gg;
    }

    /// <summary>Zoom-to-fit the pane (never upscales past 100%), staying in fit mode so pane resizes re-fit.</summary>
    private void ApplyFit()
    {
        double fit = ComputeFitZoom();
        if (double.IsNaN(fit)) { return; }
        _zoomInitialized = true;
        ChangeZoom(fit, null, keepFit: true);
    }

    /// <summary>Set the zoom factor, anchoring on <paramref name="centerViewport"/> (or the viewport center).</summary>
    private void ChangeZoom(double factor, Point? centerViewport, bool keepFit)
    {
        CancelRestore();
        factor = Math.Max(MinZoom, Math.Min(MaxZoom, factor));
        double oldZoom = _scroll.ZoomFactor;
        if (oldZoom <= 0) { oldZoom = 1.0; }

        double cx = centerViewport?.X ?? (_scroll.ViewportWidth / 2.0);
        double cy = centerViewport?.Y ?? (_scroll.ViewportHeight / 2.0);
        double newOffsetX = ZoomMath.AnchoredOffset(_scroll.HorizontalOffset, _scroll.ViewportWidth, _canvasW, oldZoom, factor, cx);
        double newOffsetY = ZoomMath.AnchoredOffset(_scroll.VerticalOffset, _scroll.ViewportHeight, _canvasH, oldZoom, factor, cy);

        _fitMode = keepFit;
        _fitTargetZoom = keepFit ? factor : double.NaN;
        if (Math.Abs(factor - oldZoom) < 0.001 &&
            Math.Abs(newOffsetX - _scroll.HorizontalOffset) < 0.5 &&
            Math.Abs(newOffsetY - _scroll.VerticalOffset) < 0.5)
        {
            UpdateZoomLabel(factor);
            return;
        }

        _applyingFit = keepFit;
        _scroll.ChangeView(newOffsetX, newOffsetY, (float)factor, true);
        _applyingFit = false;
        UpdateZoomLabel(factor);
    }

    private void UpdateZoomLabel(double factor)
    {
        if (_zoomLabel == null) { return; }
        var text = $"{Math.Round(factor * 100)}%";
        if (_zoomLabel.Text != text) { _zoomLabel.Text = text; }
    }

    private (FrameworkElement Target, Rect Bounds, bool Hidden, double ChromeW, double ChromeH)? _lastChromeLayout;

    private void ReflowSelectionChrome()
    {
        if (_selected == null || !_designMode) { return; }
        try
        {
            var r = BoundsOf(_selected);
            bool hidden = !_selected.IsLoaded || r.Width <= 0 || r.Height <= 0;
            double cw = _chromeCanvas.ActualWidth, ch = _chromeCanvas.ActualHeight;
            if (_lastChromeLayout is { } prev &&
                ReferenceEquals(prev.Target, _selected) &&
                prev.Hidden == hidden &&
                ZoomMath.SameChromeLayout(
                    prev.Bounds.X, prev.Bounds.Y, prev.Bounds.Width, prev.Bounds.Height, prev.ChromeW, prev.ChromeH,
                    r.X, r.Y, r.Width, r.Height, cw, ch))
            {
                return;
            }

            var bounds = DrawAdorner(r, hidden);
            PositionSelectionTag(bounds);
            _lastChromeLayout = (_selected, bounds, _selectedHidden, cw, ch);
        }
        catch (Exception ex) { App.Log("ReflowSelectionChrome failed: " + ex.Message); }
    }

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_SPACE = 0x20;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool IsAsyncKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    private void OnInteractShiftWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_designMode || e.Handled) { return; }
        var pp = e.GetCurrentPoint(_scroll);
        int delta = pp.Properties.MouseWheelDelta;
        if (delta == 0 || pp.Properties.IsHorizontalMouseWheel) { return; }
        bool ctrl = (e.KeyModifiers & VirtualKeyModifiers.Control) != 0 || IsAsyncKeyDown(VK_CONTROL);
        bool shift = (e.KeyModifiers & VirtualKeyModifiers.Shift) != 0 || IsAsyncKeyDown(VK_SHIFT);
        if (ctrl || !shift || _scroll.ScrollableWidth <= 0) { return; }

        CancelRestore();
        double nextX = Math.Clamp(_scroll.HorizontalOffset - delta, 0, Math.Max(0, _scroll.ScrollableWidth));
        _scroll.ChangeView(nextX, null, null, true);
        e.Handled = true;
    }

    private void OnOverlayWheel(object sender, PointerRoutedEventArgs e)
    {
        if (e.Handled) { return; }
        CancelRestore();
        var pp = e.GetCurrentPoint(_scroll);
        int delta = pp.Properties.MouseWheelDelta;
        if (delta == 0) { return; }
        var mods = e.KeyModifiers;
        // Check GetAsyncKeyState in addition to e.KeyModifiers: wheel events forwarded from VS while
        // the editor still owns Win32 focus may arrive before the surface thread updates thread-local state.
        bool ctrl = (mods & VirtualKeyModifiers.Control) != 0 || IsAsyncKeyDown(VK_CONTROL);
        bool shift = (mods & VirtualKeyModifiers.Shift) != 0 || IsAsyncKeyDown(VK_SHIFT);
        if (ctrl)
        {
            double step = delta > 0 ? 1.15 : 1.0 / 1.15;
            ChangeZoom(_scroll.ZoomFactor * step, pp.Position, keepFit: false);
        }
        else if (pp.Properties.IsHorizontalMouseWheel)
        {
            // Horizontal trackpad/tilt wheel: positive delta scrolls right.
            double nextX = Math.Clamp(_scroll.HorizontalOffset + delta, 0, Math.Max(0, _scroll.ScrollableWidth));
            _scroll.ChangeView(nextX, null, null, true);
        }
        else if (shift || (_scroll.ScrollableHeight <= 0 && _scroll.ScrollableWidth > 0))
        {
            // BB-030: Shift+wheel (or plain wheel with only horizontal overflow) scrolls sideways.
            double nextX = Math.Clamp(_scroll.HorizontalOffset - delta, 0, Math.Max(0, _scroll.ScrollableWidth));
            _scroll.ChangeView(nextX, null, null, true);
        }
        else
        {
            double nextY = Math.Clamp(_scroll.VerticalOffset - delta, 0, Math.Max(0, _scroll.ScrollableHeight));
            _scroll.ChangeView(null, nextY, null, true);
        }
        e.Handled = true;
    }

    /// <summary>Design mode intercepts input for selection; interact mode passes input to the live content.</summary>
    public bool DesignMode
    {
        get => _designMode;
        set
        {
            if (_designMode == value)
            {
                return;
            }

            _designMode = value;
            ApplyMode();
        }
    }

    /// <summary>
    /// Layout bounds overlay ("Show Object Boundaries"): outlines authored layout containers and
    /// Grid row/column tracks in screen space so hairline thickness stays crisp at any zoom.
    /// </summary>
    public bool ShowBounds
    {
        get => _showBounds;
        set
        {
            if (_showBounds == value)
            {
                return;
            }

            _showBounds = value;
            _lastBoundsSignature = null;
            if (_showBounds)
            {
                _authoredSet = null;
            }
            ReflowBoundsOverlay();
        }
    }

    private static bool IsLayoutContainer(FrameworkElement fe) =>
        fe is Panel or Border or ScrollViewer or ItemsRepeater or Viewbox or ContentPresenter;

    private static double SnapHalfPixel(double v) => Math.Floor(v) + 0.5;

    private void ReflowBoundsOverlay()
    {
        if (_detached || !_showBounds)
        {
            if (_boundsPath.Visibility != Visibility.Collapsed || _boundsPath.Data != null)
            {
                _boundsPath.Visibility = Visibility.Collapsed;
                _boundsPath.Data = null;
                _lastBoundsSignature = null;
            }
            return;
        }

        double vw = _adornerCanvas.ActualWidth, vh = _adornerCanvas.ActualHeight;
        if (vw <= 0 || vh <= 0)
        {
            return;
        }

        try
        {
            var rects = new List<Rect>();
            var lines = new List<(Point A, Point B)>();
            var seenRects = new HashSet<(int X, int Y, int W, int H)>();

            foreach (var fe in AuthoredSet())
            {
                if (!IsLayoutContainer(fe) || !fe.IsLoaded || fe.Visibility != Visibility.Visible)
                {
                    continue;
                }
                if (fe.ActualWidth < 1 || fe.ActualHeight < 1)
                {
                    continue;
                }

                var r = BoundsOf(fe);
                if (r.Width < 2 || r.Height < 2)
                {
                    continue;
                }
                if (r.X + r.Width < 0 || r.Y + r.Height < 0 || r.X > vw || r.Y > vh)
                {
                    continue;
                }

                double x1 = SnapHalfPixel(r.X);
                double y1 = SnapHalfPixel(r.Y);
                double x2 = SnapHalfPixel(r.X + r.Width);
                double y2 = SnapHalfPixel(r.Y + r.Height);
                double w = x2 - x1;
                double h = y2 - y1;
                if (w >= 2 && h >= 2 && seenRects.Add(((int)Math.Round(x1), (int)Math.Round(y1), (int)Math.Round(w), (int)Math.Round(h))))
                {
                    rects.Add(new Rect(x1, y1, w, h));
                }

                if (fe is Grid grid && (grid.RowDefinitions.Count > 1 || grid.ColumnDefinitions.Count > 1))
                {
                    try
                    {
                        var gt = grid.TransformToVisual(_adornerCanvas);
                        double innerLeft = grid.BorderThickness.Left + grid.Padding.Left;
                        double innerTop = grid.BorderThickness.Top + grid.Padding.Top;
                        double innerRight = grid.ActualWidth - grid.BorderThickness.Right - grid.Padding.Right;
                        double innerBottom = grid.ActualHeight - grid.BorderThickness.Bottom - grid.Padding.Bottom;

                        if (grid.RowDefinitions.Count > 1 && innerRight > innerLeft + 1)
                        {
                            double y = innerTop;
                            double spacing = grid.RowSpacing;
                            for (int i = 0; i < grid.RowDefinitions.Count - 1; i++)
                            {
                                y += grid.RowDefinitions[i].ActualHeight;
                                double lineY = y + spacing * 0.5;
                                if (lineY > innerTop + 0.5 && lineY < innerBottom - 0.5)
                                {
                                    var p0 = gt.TransformPoint(new Point(innerLeft, lineY));
                                    var p1 = gt.TransformPoint(new Point(innerRight, lineY));
                                    lines.Add((new Point(SnapHalfPixel(p0.X), SnapHalfPixel(p0.Y)),
                                        new Point(SnapHalfPixel(p1.X), SnapHalfPixel(p1.Y))));
                                }
                                y += spacing;
                            }
                        }

                        if (grid.ColumnDefinitions.Count > 1 && innerBottom > innerTop + 1)
                        {
                            double x = innerLeft;
                            double spacing = grid.ColumnSpacing;
                            for (int i = 0; i < grid.ColumnDefinitions.Count - 1; i++)
                            {
                                x += grid.ColumnDefinitions[i].ActualWidth;
                                double lineX = x + spacing * 0.5;
                                if (lineX > innerLeft + 0.5 && lineX < innerRight - 0.5)
                                {
                                    var p0 = gt.TransformPoint(new Point(lineX, innerTop));
                                    var p1 = gt.TransformPoint(new Point(lineX, innerBottom));
                                    lines.Add((new Point(SnapHalfPixel(p0.X), SnapHalfPixel(p0.Y)),
                                        new Point(SnapHalfPixel(p1.X), SnapHalfPixel(p1.Y))));
                                }
                                x += spacing;
                            }
                        }
                    }
                    catch { /* element detached mid-pass */ }
                }
            }

            long hash = 17;
            unchecked
            {
                foreach (var r in rects)
                {
                    hash = hash * 31 + (long)Math.Round(r.X * 2);
                    hash = hash * 31 + (long)Math.Round(r.Y * 2);
                    hash = hash * 31 + (long)Math.Round(r.Width * 2);
                    hash = hash * 31 + (long)Math.Round(r.Height * 2);
                }
                foreach (var (a, b) in lines)
                {
                    hash = hash * 31 + (long)Math.Round(a.X * 2);
                    hash = hash * 31 + (long)Math.Round(a.Y * 2);
                    hash = hash * 31 + (long)Math.Round(b.X * 2);
                    hash = hash * 31 + (long)Math.Round(b.Y * 2);
                }
            }

            var sig = (rects.Count + lines.Count, hash, Math.Round(vw), Math.Round(vh));
            if (_lastBoundsSignature is { } prev && prev == sig && _boundsPath.Visibility == Visibility.Visible)
            {
                return;
            }

            var gg = new GeometryGroup();
            foreach (var r in rects)
            {
                gg.Children.Add(new RectangleGeometry { Rect = r });
            }
            foreach (var (a, b) in lines)
            {
                gg.Children.Add(new LineGeometry { StartPoint = a, EndPoint = b });
            }

            _boundsClip.Rect = new Rect(0, 0, vw, vh);
            _boundsPath.Data = gg;
            _boundsPath.Visibility = Visibility.Visible;
            _lastBoundsSignature = sig;
        }
        catch (Exception ex)
        {
            App.Log("ReflowBoundsOverlay failed: " + ex.Message);
        }
    }

    /// <summary>Resolve a previously-selected element by its id (for Phase C/D property edits). May be null.</summary>
    public FrameworkElement? Resolve(int id) =>
        _idToEl.TryGetValue(id, out var wr) && wr.TryGetTarget(out var fe) ? fe : null;

    private void ApplyMode()
    {
        if (_designMode)
        {
            // Refresh cached authored tree on re-entry to Select mode so items realized while scrolling
            // in Interact mode (ItemsRepeater/ListView) become immediately selectable.
            _authoredSet = null;
        }

        _inputOverlay.Visibility = _designMode ? Visibility.Visible : Visibility.Collapsed;
        _inputOverlay.IsHitTestVisible = _designMode;
        _chromeCanvas.Visibility = _designMode ? Visibility.Visible : Visibility.Collapsed;
        if (_designMode)
        {
            SuppressContentPopups();
        }
        else
        {
            RestoreContentPopups();
        }
        if (!_designMode)
        {
            ClearAdorner();
            _hoverOutline.Visibility = Visibility.Collapsed;
            _selected = null;
            _walkLeaf = null;
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_designMode)
        {
            return;
        }

        e.Handled = true; // consume the click so it never reaches the live content
        var cp = e.GetCurrentPoint(_artboard);
        if (cp.Properties.IsRightButtonPressed)
        {
            var chain = AuthoredChain(cp.Position);
            if (chain.Count == 0)
            {
                return;
            }

            if (_selected == null || !chain.Contains(_selected))
            {
                ApplyPick(cp.Position);
            }

            if (_selected != null)
            {
                ShowElementActionsFlyout(_inputOverlay, e.GetCurrentPoint(_inputOverlay).Position);
            }
            return;
        }

        if (cp.Properties.IsMiddleButtonPressed || (cp.Properties.IsLeftButtonPressed && IsSpaceHeld()))
        {
            BeginPan(e, cp.Position);
            return;
        }

        // A left press on empty canvas (nothing authored under it) pans, like the letterbox in other designers.
        if (!ApplyPick(cp.Position) && cp.Properties.IsLeftButtonPressed)
        {
            BeginPan(e, cp.Position);
        }
    }

    private static bool IsSpaceHeld() =>
        IsAsyncKeyDown(VK_SPACE) ||
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Space)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    // ---- drag-pan (BB-030) ---------------------------------------------------
    // Middle-drag anywhere, or left-drag from empty canvas, scrolls the zoomed view. The scroll offsets are in
    // viewport pixels, so a pointer delta maps 1:1 to an offset delta at any zoom.

    private Point? _panStart;
    private double _panFromX, _panFromY;

    private bool CanPan => _scroll.ScrollableWidth > 0 || _scroll.ScrollableHeight > 0;

    private void BeginPan(PointerRoutedEventArgs e, Point at)
    {
        if (!CanPan || !_inputOverlay.CapturePointer(e.Pointer))
        {
            return;
        }
        CancelRestore();
        _panStart = at;
        _panFromX = _scroll.HorizontalOffset;
        _panFromY = _scroll.VerticalOffset;
        _hoverOutline.Visibility = Visibility.Collapsed;
    }

    private void EndPan(object sender, PointerRoutedEventArgs e)
    {
        if (_panStart is null)
        {
            return;
        }
        _panStart = null;
        _inputOverlay.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    /// <summary>Keeps the overlay off the ScrollViewer's scrollbar strips so they stay reachable (BB-030).</summary>
    private void UpdateOverlayInset()
    {
        const double bar = 16;
        var inset = new Thickness(0, 0, _scroll.ScrollableHeight > 0 ? bar : 0, _scroll.ScrollableWidth > 0 ? bar : 0);
        if (_inputOverlay.Margin != inset)
        {
            _inputOverlay.Margin = inset;
        }
    }

    /// <summary>
    /// TEST-ONLY headless pick hook (bug D3 regression): run the exact pointer-pick + selection-report path a
    /// design-mode click runs, for the point (<paramref name="x"/>, <paramref name="y"/>) in artboard/host DIP
    /// coordinates. Lets a test assert point -> element without synthesizing real pointer input; the production
    /// VS client never sends the corresponding <c>PickAt</c> message. Returns true when an element was selected.
    /// </summary>
    internal bool PickAt(double x, double y) => ApplyPick(new Point(x, y));

    /// <summary>
    /// Shared body of a design-mode pick at <paramref name="pt"/> (artboard/host DIP space): pick the element,
    /// update selection + adorner, and raise <see cref="SelectionChanged"/>; or clear the selection when nothing
    /// authored is under the point. Returns true when an element was selected. Called by the pointer handler and
    /// by <see cref="PickAt"/> so both produce byte-identical selection state.
    /// </summary>
    private bool ApplyPick(Point pt)
    {
        var hit = PickForClick(pt);
        if (hit is null)
        {
            _selected = null;
            ClearAdorner();
            return false;
        }

        _selected = hit;
        _hoverOutline.Visibility = Visibility.Collapsed;
        SelectAndReport(hit);
        return true;
    }

    /// <summary>
    /// Draw the adorner for <paramref name="hit"/>, build its selection payload (including the authored-tree
    /// <see cref="DesignSelectionPayload.Path"/>), position the selection tag, and raise
    /// <see cref="SelectionChanged"/>. Shared by pointer-pick and <see cref="SelectByPath"/> so both produce
    /// identical selection state. Assumes <c>_selected</c> is already set to <paramref name="hit"/>.
    /// </summary>
    private void SelectAndReport(FrameworkElement hit)
    {
        WatchSelectedSize(hit);
        var bounds = DrawAdorner(hit);

        try
        {
            var payload = BuildPayload(hit, bounds);
            UpdateSelectionTag(payload);
            PositionSelectionTag(bounds);
            SelectionChanged?.Invoke(payload);
        }
        catch (Exception ex)
        {
            App.Log("PreviewSurface selection callback failed: " + ex.Message);
        }
    }

    // BB-013: the selected element can resize without a re-render (canvas Size preset, window resize) — re-emit its
    // properties so ActualWidth/ActualHeight in the panel don't go stale. Debounced to one refresh per layout burst.
    private FrameworkElement? _sizeWatched;
    private bool _sizeRefreshQueued;

    private void WatchSelectedSize(FrameworkElement? fe)
    {
        if (ReferenceEquals(fe, _sizeWatched))
        {
            return;
        }

        if (_sizeWatched != null)
        {
            _sizeWatched.SizeChanged -= OnSelectedSizeChanged;
        }

        _sizeWatched = fe;
        if (fe != null)
        {
            fe.SizeChanged += OnSelectedSizeChanged;
        }
    }

    private void OnSelectedSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_detached || _sizeRefreshQueued || !ReferenceEquals(sender, _selected))
        {
            return;
        }

        var dq = ((FrameworkElement)sender).DispatcherQueue;
        if (dq is null)
        {
            return;
        }

        _sizeRefreshQueued = true;
        if (!dq.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _sizeRefreshQueued = false;
            var fe = _selected;
            if (_detached || fe is null || !_designMode || !ReferenceEquals(fe, _sizeWatched))
            {
                return;
            }

            try
            {
                var bounds = DrawAdorner(fe);
                var payload = BuildPayload(fe, bounds);
                UpdateSelectionTag(payload);
                PositionSelectionTag(bounds);
                PropsRefreshed?.Invoke(payload);
            }
            catch (Exception ex)
            {
                App.Log("Selected-size refresh failed: " + ex.Message);
            }
        }))
        {
            _sizeRefreshQueued = false;
        }
    }

    /// <summary>Builds the full selection payload (identity + adorner bounds + authored path + reflected props).</summary>
    private DesignSelectionPayload BuildPayload(FrameworkElement fe, Rect bounds) => new DesignSelectionPayload
    {
        Id = GetOrAssignId(fe),
        TypeName = fe.GetType().Name,
        Name = string.IsNullOrEmpty(fe.Name) ? null : fe.Name,
        X = bounds.X,
        Y = bounds.Y,
        W = bounds.Width,
        H = bounds.Height,
        ActualW = fe.ActualWidth,
        ActualH = fe.ActualHeight,
        Path = PathForElement(fe),
        Props = PreviewInspector.Describe(fe),
    };

    /// <summary>
    /// Phase C: apply a live property edit from the panel. Resolves the element by <paramref name="id"/>,
    /// writes the value through <see cref="PreviewInspector.TrySet"/> (which converts the string to the
    /// property's type), then re-lays-out, redraws the adorner (the element may have resized), and re-emits
    /// the element's properties via <see cref="PropsRefreshed"/> so the panel shows the applied value — or
    /// reverts if the edit didn't convert. The live HWND repaints itself; no frame round-trip. Returns whether
    /// the value was actually applied. UI thread only.
    /// </summary>
    public bool SetProperty(int id, string name, string value)
    {
        if (!_designMode)
        {
            return false;
        }

        var fe = Resolve(id);
        if (fe is null)
        {
            return false;
        }

        bool applied = PreviewInspector.TrySet(fe, name, value ?? "", out var error);
        if (!applied && error != null)
        {
            App.Log($"SetProperty #{id} {name}='{value}' rejected: {error}");
        }

        try
        {
            // Force layout so a size-affecting edit (Width, Margin, …) yields fresh adorner bounds.
            _artboard.UpdateLayout();

            bool isSelected = ReferenceEquals(fe, _selected);
            Rect bounds = isSelected ? DrawAdorner(fe) : BoundsOf(fe);
            var payload = BuildPayload(fe, bounds);
            if (isSelected)
            {
                UpdateSelectionTag(payload);
                PositionSelectionTag(bounds);
            }

            PropsRefreshed?.Invoke(payload);
        }
        catch (Exception ex)
        {
            App.Log("SetProperty re-describe failed: " + ex.Message);
        }

        return applied;
    }

    /// <summary>
    /// Select the element at the given authored-tree <paramref name="path"/> (editor caret -> previewer, #2).
    /// Resolves the path via <see cref="ElementForPath"/>, draws the adorner, and raises
    /// <see cref="SelectionChanged"/> exactly as a pointer pick would. Returns false when the path resolves to
    /// nothing (stale/out-of-range) — the caller leaves the current selection untouched. UI thread only.
    /// </summary>
    public bool SelectByPath(string? path)
    {
        if (!_designMode || string.IsNullOrEmpty(path))
        {
            return false;
        }

        var fe = ElementForPath(path!);
        if (fe is null)
        {
            return false;
        }

        if (ReferenceEquals(fe, _selected))
        {
            // Already selected — nothing to redraw and don't re-echo, but STILL reset the walk anchor (D4):
            // an editor echo of the current selection must not leave a stale _walkLeaf, or the next previewer
            // click on this element would immediately walk UP instead of fresh-picking its leaf.
            _walkLeaf = null;
            return true;
        }

        _selected = fe;
        _walkLeaf = null; // editor-driven selection; the next previewer click starts a fresh leaf pick
        _hoverOutline.Visibility = Visibility.Collapsed;
        SelectAndReport(fe);
        return true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_designMode)
        {
            return;
        }

        var pt = e.GetCurrentPoint(_artboard).Position;
        if (_panStart is { } start)
        {
            _scroll.ChangeView(_panFromX - (pt.X - start.X), _panFromY - (pt.Y - start.Y), null, true);
            e.Handled = true;
            return;
        }

        if (IsSpaceHeld() && CanPan)
        {
            _hoverOutline.Visibility = Visibility.Collapsed;
            return;
        }

        var hit = LeafUnder(pt);
        if (hit is null || ReferenceEquals(hit, _selected))
        {
            _hoverOutline.Visibility = Visibility.Collapsed;
            return;
        }

        var r = BoundsOf(hit);
        Canvas.SetLeft(_hoverOutline, r.X);
        Canvas.SetTop(_hoverOutline, r.Y);
        _hoverOutline.Width = Math.Max(0, r.Width);
        _hoverOutline.Height = Math.Max(0, r.Height);
        _hoverOutline.Visibility = Visibility.Visible;
    }

    // ---- authored-element hit-testing + drill-down (#3) --------------------
    //
    // Previewers select the elements the user *authored in the XAML*, never a control's template internals.
    // We therefore consider only elements in the authored (logical) tree — reconstructed via AuthoredSet() from
    // the public content/children accessors — and ignore anything realized from a ControlTemplate. The first
    // click on a region selects its outermost authored element (the "high-level" element); clicking again drills
    // one level deeper into the child under the cursor, and so on to the leaf — the Blend/WPF-designer
    // progressive-selection model. Clicking a different region resets to that region's high-level element.

    /// <summary>The authored ancestor chain under <paramref name="pt"/>, root-first (content root … deepest).</summary>
    private List<FrameworkElement> AuthoredChain(Point pt)
    {
        var chain = new List<FrameworkElement>();
        var authored = AuthoredSet();

        IEnumerable<UIElement> hits;
        try
        {
            // includeAllElements: true so authored panels that are laid out but not hit-testable — a Panel with
            // no Background, over its own padding/margins — are still returned by bounds (bug D3). The default
            // 2-arg overload returns only hit-testable elements, so a click in a transparent StackPanel/Grid's
            // padding would skip the panel entirely and pick an opaque ancestor (or nothing).
            hits = VisualTreeHelper.FindElementsInHostCoordinates(pt, _contentHost, includeAllElements: true);
        }
        catch
        {
            return chain;
        }

        FrameworkElement? deep = null;
        foreach (var el in hits)
        {
            // Results are front-to-back, so the first authored element is the deepest one under the point.
            // Skip anything not user-visible: includeAllElements would otherwise surface Collapsed/Hidden nodes
            // a real click could never hit, which must not become selectable (anti-regression for the D3 fix).
            if (el is FrameworkElement fe && fe.Visibility == Visibility.Visible && authored.Contains(fe) && !IsPopupHost(fe))
            {
                deep = fe;
                break;
            }
        }

        if (deep is null)
        {
            return chain;
        }

        DependencyObject? node = deep;
        while (node != null && !ReferenceEquals(node, _contentHost))
        {
            if (node is FrameworkElement fe && authored.Contains(fe) && !IsPopupHost(fe))
            {
                chain.Add(fe);
            }

            node = VisualTreeHelper.GetParent(node);
        }

        chain.Reverse(); // root-first
        return chain;
    }

    /// <summary>
    /// BB SF5: elements that take a layout slot in the page but draw nothing there — their visible content lives in
    /// the window's popup layer (TeachingTip, Popup) or only appears when shown (an inline ContentDialog). With
    /// includeAllElements the hit test still returns them by bounds, so a full-cell TeachingTip would win every click
    /// over the controls under it. They stay selectable from the editor (SelectByPath), just never by clicking.
    /// </summary>
    private static bool IsPopupHost(FrameworkElement fe) =>
        fe is TeachingTip or Microsoft.UI.Xaml.Controls.Primitives.Popup or ContentDialog;

    // The authored (logical) element set — every element reachable through AuthoredChildren from the content
    // host. A control's template internals are never returned by AuthoredChildren, so they're excluded by
    // construction. Built once per host mount (the preview surface is recreated on every re-render) and cached.
    // This same authored tree powers source mapping (#1/#2).
    private HashSet<FrameworkElement>? _authoredSet;

    // Authored child -> authored parent (or _contentHost), recorded while building the set. Paths are derived
    // from this rather than the visual tree, so elements that aren't realized (closed ComboBox items, an
    // unselected tab's content) still report the same path the client's XML walk computes.
    private readonly Dictionary<FrameworkElement, DependencyObject> _authoredParent = new();

    // Additional realized ItemTemplate roots (items 1..N of an ItemsRepeater/ItemsControl) -> the authored
    // child index of the canonical item 0 slot, so clicking any repeated tile maps to the same <DataTemplate>
    // XAML path while outlining the tile the user actually clicked.
    private readonly Dictionary<FrameworkElement, int> _templateSiblingIndex = new();

    private HashSet<FrameworkElement> AuthoredSet()
    {
        if (_authoredSet != null)
        {
            return _authoredSet;
        }

        var set = new HashSet<FrameworkElement>();
        _authoredParent.Clear();
        _templateSiblingIndex.Clear();
        bool hasUnrealizedTemplate = false;
        var stack = new Stack<DependencyObject>();
        stack.Push(_contentHost);
        while (stack.Count > 0)
        {
            var parent = stack.Pop();
            List<FrameworkElement>? templateRoots = null;
            FrameworkElement? canonicalTemplateRoot = null;
            int canonicalTemplateIdx = -1;
            if (!ReferenceEquals(parent, _contentHost) && HasItemTemplate(parent))
            {
                templateRoots = GetRealizedItemTemplateRoots(parent);
                if (templateRoots.Count > 0)
                {
                    canonicalTemplateRoot = templateRoots[0];
                }
                else
                {
                    hasUnrealizedTemplate = true;
                }
            }

            int index = 0;
            foreach (var child in AuthoredChildren(parent))
            {
                if (ReferenceEquals(child, canonicalTemplateRoot))
                {
                    canonicalTemplateIdx = index;
                }

                if (set.Add(child))
                {
                    _authoredParent[child] = parent;
                    stack.Push(child);
                }

                index++;
            }

            if (templateRoots is { Count: > 1 } && canonicalTemplateIdx >= 0)
            {
                for (int r = 1; r < templateRoots.Count; r++)
                {
                    var cloneRoot = templateRoots[r];
                    if (set.Add(cloneRoot))
                    {
                        _authoredParent[cloneRoot] = parent;
                        _templateSiblingIndex[cloneRoot] = canonicalTemplateIdx;
                        stack.Push(cloneRoot);
                    }
                }
            }
        }

        if (!hasUnrealizedTemplate)
        {
            _authoredSet = set;
        }
        return set;
    }

    // WinUI (unlike WPF) doesn't expose FrameworkElement.TemplatedParent, so "authored" can't be tested by
    // asking an element whether it came from a template. Instead we reconstruct the authored (logical) tree
    // top-down through each type's XAML CONTENT PROPERTY — the same property the markup compiler assigns a
    // direct child element to. We read it by reflection off the public [ContentProperty] attribute (Panel ->
    // Children, Border/Viewbox -> Child, ContentControl/UserControl/ContentPresenter -> Content, ItemsControl
    // -> Items, and CUSTOM controls -> whatever they declare, e.g. WinUI Gallery's ControlExample -> Example).
    // This is what makes a nested custom control's authored child (the CalendarView the user wrote inside a
    // ControlExample) resolve identically on the client's XML source-map and here — so selection paths match.
    //
    // The one carve-out: a nested UserControl whose content property is "Content" holds its OWN compiled
    // template there (authored in that control's .xaml, not in this page), so we treat it as an opaque leaf.
    // The design ROOT (the page being edited) is the deliberate exception — its Content IS the authored body.
    private FrameworkElement? _rootContent;
    private static readonly Dictionary<Type, string?> _contentPropCache = new();

    /// <summary>The design root — the single authored child of the content host (the page being edited).</summary>
    private FrameworkElement? RootContent()
    {
        if (_rootContent == null)
        {
            foreach (var c in AuthoredChildren(_contentHost))
            {
                _rootContent = c;
                break;
            }
        }

        return _rootContent;
    }

    /// <summary>The XAML content-property name declared by <paramref name="t"/> (or a base type), or null. Cached.</summary>
    private static string? ContentPropertyName(Type t)
    {
        if (_contentPropCache.TryGetValue(t, out var cached))
        {
            return cached;
        }

        string? name = null;
        for (Type? cur = t; cur != null && name == null; cur = cur.BaseType)
        {
            // Match by name rather than by type: some controls that came from WinUI 2 (TabView) still carry the
            // legacy Windows.UI.Xaml.Markup.ContentPropertyAttribute in the projection, not the Microsoft.UI one.
            foreach (var data in cur.GetCustomAttributesData())
            {
                if (data.AttributeType.Name != nameof(ContentPropertyAttribute))
                {
                    continue;
                }

                foreach (var arg in data.NamedArguments)
                {
                    if (arg.MemberName == nameof(ContentPropertyAttribute.Name))
                    {
                        name = arg.TypedValue.Value as string;
                    }
                }

                break;
            }
        }

        _contentPropCache[t] = name;
        return name;
    }

    /// <summary>The authored child elements of <paramref name="obj"/> in document order, via its content property.</summary>
    private IEnumerable<FrameworkElement> AuthoredChildren(DependencyObject obj)
    {
        string? cp = ContentPropertyName(obj.GetType());

        // A nested UserControl's "Content" is its private compiled template — opaque. (The root page is the
        // exception: its Content is the authored page body.) Custom controls that expose authored content via a
        // DIFFERENT property (ControlExample.Example) fall through and are walked normally.
        //
        // D5: the !ReferenceEquals(obj, _contentHost) clause MUST precede the RootContent() call. RootContent()
        // is computed lazily by enumerating AuthoredChildren(_contentHost); if the content host itself were a
        // "Content"-property control (a UserControl/ContentControl instead of today's Grid), evaluating
        // RootContent() here — before _rootContent is cached — would re-enter AuthoredChildren(_contentHost) and
        // stack-overflow on the first pick. Short-circuiting on the host is also semantically correct: we always
        // walk the host's Content to FIND the root, and the host is never a "nested opaque UserControl". Zero
        // behavior change for a Grid host (its content property is "Children", so this branch is already skipped).
        if (cp == "Content" && obj is UserControl && !ReferenceEquals(obj, _contentHost) && !ReferenceEquals(obj, RootContent()))
        {
            yield break;
        }

        // A cleaner placeholder stands in for a control that couldn't load; its label isn't authored content.
        if (obj is Border { Tag: string tag } && tag == XamlCleaner.PlaceholderTag)
        {
            yield break;
        }

        if (cp != null && cp != "ItemTemplate")
        {
            foreach (var fe in PropertyChildren(obj, cp))
            {
                yield return fe;
            }
        }

        if (ReferenceEquals(obj, _contentHost))
        {
            yield break;
        }

        // BB-021: selectable non-content slots, appended after content children in a fixed order the client's
        // XamlSourceMap.ExtraChildProps mirrors. A Flyout is flattened: its content/items become the owner's children.
        // TX3: a Flyout's own Flyout chain is followed in a loop (not by recursion), so a very deep authored chain
        // can't overflow the stack; "Flyout" is last in ExtraChildProps, so the order is unchanged.
        foreach (var fe in NonFlyoutSlots(obj, cp))
        {
            yield return fe;
        }

        var seen = new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance) { obj };
        DependencyObject owner = obj;
        while (cp != "Flyout" &&
               ReadProperty(owner, "Flyout") is Microsoft.UI.Xaml.Controls.Primitives.FlyoutBase flyout && seen.Add(flyout))
        {
            cp = ContentPropertyName(flyout.GetType());
            if (cp != null)
            {
                foreach (var fe in PropertyChildren(flyout, cp))
                {
                    yield return fe;
                }
            }

            foreach (var fe in NonFlyoutSlots(flyout, cp))
            {
                yield return fe;
            }

            owner = flyout;
        }

        if (TryGetCanonicalItemTemplateRoot(obj) is { } templateRoot)
        {
            yield return templateRoot;
        }
    }

    private IEnumerable<FrameworkElement> NonFlyoutSlots(DependencyObject obj, string? cp)
    {
        foreach (var extra in ExtraChildProps)
        {
            if (extra == cp || extra == "Flyout" || extra == "ItemTemplate")
            {
                continue;
            }

            foreach (var fe in PropertyChildren(obj, extra))
            {
                yield return fe;
            }
        }
    }

    // Must match XamlSourceMap.ExtraChildProps exactly (names and order).
    private static readonly string[] ExtraChildProps =
        { "SecondaryCommands", "MenuItems", "FooterMenuItems", "ActionButton", "Flyout", "ItemTemplate" };

    private static bool HasItemTemplate(DependencyObject obj) =>
        (obj is ItemsRepeater r && r.ItemTemplate is not null) ||
        (obj is ItemsControl ic && (ic.ItemTemplate is not null || ic.ItemTemplateSelector is not null) && !HasAuthoredFrameworkElementItems(ic));

    private static bool HasAuthoredFrameworkElementItems(ItemsControl ic)
    {
        foreach (var item in ic.Items)
        {
            if (item is FrameworkElement)
            {
                return true;
            }
        }

        return false;
    }

    private static FrameworkElement? TryGetCanonicalItemTemplateRoot(DependencyObject obj)
    {
        var roots = GetRealizedItemTemplateRoots(obj);
        return roots.Count > 0 ? roots[0] : null;
    }

    /// <summary>
    /// Realized <c>ItemTemplate</c> roots for an <see cref="ItemsRepeater"/> or data-driven
    /// <see cref="ItemsControl"/> (ordered by item index, canonical item 0 first).
    /// </summary>
    private static List<FrameworkElement> GetRealizedItemTemplateRoots(DependencyObject obj)
    {
        var roots = new List<FrameworkElement>();
        if (obj is ItemsRepeater repeater)
        {
            if (repeater.ItemTemplate is null)
            {
                return roots;
            }

            var indexed = new List<(int Index, FrameworkElement Root)>();
            int count = VisualTreeHelper.GetChildrenCount(repeater);
            for (int i = 0; i < count; i++)
            {
                if (VisualTreeHelper.GetChild(repeater, i) is FrameworkElement fe)
                {
                    int idx = repeater.GetElementIndex(fe);
                    if (idx >= 0)
                    {
                        indexed.Add((idx, fe));
                    }
                }
            }

            indexed.Sort((a, b) => a.Index.CompareTo(b.Index));
            foreach (var (_, fe) in indexed)
            {
                roots.Add(fe);
            }

            if (roots.Count == 0 && repeater.TryGetElement(0) is FrameworkElement first)
            {
                roots.Add(first);
            }

            return roots;
        }

        if (obj is ItemsControl ic && (ic.ItemTemplate is not null || ic.ItemTemplateSelector is not null))
        {
            if (HasAuthoredFrameworkElementItems(ic))
            {
                return roots;
            }

            int count = Math.Min(ic.Items.Count, 64);
            for (int i = 0; i < count; i++)
            {
                DependencyObject? container;
                try { container = ic.ContainerFromIndex(i); }
                catch { break; }

                FrameworkElement? root = container switch
                {
                    ContentControl cc => cc.ContentTemplateRoot as FrameworkElement,
                    ContentPresenter cp when VisualTreeHelper.GetChildrenCount(cp) > 0 =>
                        VisualTreeHelper.GetChild(cp, 0) as FrameworkElement,
                    _ => null,
                };

                if (root != null)
                {
                    roots.Add(root);
                }
            }
        }

        return roots;
    }

    /// <summary>
    /// Discovers project custom-control XAML files inside a selected repeater/list's canonical realized
    /// <c>ItemTemplate</c> so the Element Actions menu can offer a direct shortcut to open them.
    /// </summary>
    private List<(string FileName, string Path)> FindItemTemplateControlXamls(FrameworkElement container)
    {
        var found = new List<(string FileName, string Path)>();
        var root = TryGetCanonicalItemTemplateRoot(container);
        if (root is null)
        {
            return found;
        }

        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<FrameworkElement>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<FrameworkElement>();
        stack.Push(root);
        while (stack.Count > 0 && found.Count < 3)
        {
            var el = stack.Pop();
            if (!visited.Add(el))
            {
                continue;
            }

            var t = el.GetType();
            var xaml = CustomControlXamlLocator.Find(DocumentPath, t.FullName, t.Name);
            if (!string.IsNullOrEmpty(xaml) && seenPaths.Add(xaml!))
            {
                found.Add((System.IO.Path.GetFileName(xaml!), xaml!));
            }

            foreach (var child in AuthoredChildren(el))
            {
                stack.Push(child);
            }
        }

        return found;
    }

    private static readonly Dictionary<(Type, string), PropertyInfo?> _propInfoCache = new();

    private static object? ReadProperty(DependencyObject obj, string name)
    {
        var key = (obj.GetType(), name);
        if (!_propInfoCache.TryGetValue(key, out var pi))
        {
            try
            {
                pi = obj.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            }
            catch (AmbiguousMatchException)
            {
                pi = null;
            }

            _propInfoCache[key] = pi;
        }

        if (pi is null)
        {
            return null;
        }

        try
        {
            return pi.GetValue(obj);
        }
        catch (Exception ex)
        {
            App.Log($"AuthoredChildren: reading {obj.GetType().Name}.{name} failed: {ex.Message}");
            return null;
        }
    }

    private IEnumerable<FrameworkElement> PropertyChildren(DependencyObject obj, string prop)
    {
        object? value = ReadProperty(obj, prop);
        if (value is FrameworkElement single)
        {
            yield return single;
            yield break;
        }

        if (value is IEnumerable seq && value is not string)
        {
            foreach (var item in seq)
            {
                // The sample-data chart layer sits beside the page in the content host; it isn't authored.
                if (item is FrameworkElement fe && !(fe.Tag is string t && t == SampleChartFiller.OverlayTag))
                {
                    yield return fe;
                }
            }
        }
    }

    /// <summary>
    /// The set of runtime types in the authored subtree that declare a NON-standard XAML content property —
    /// keyed by the type's simple name (<c>type.Name</c>), value = the content-property name. Only entries
    /// whose content property is non-null and NOT one of the four names the client already handles
    /// ({Children, Content, Child, Items}) are included; e.g. WinUI Gallery's <c>ControlExample</c> -&gt;
    /// <c>{ "ControlExample": "Example" }</c>. The client uses this to recurse into explicit property elements
    /// (<c>&lt;controls:ControlExample.Example&gt;…&lt;/&gt;</c>) so its XAML source-map path matches the
    /// surface's live path (bug D1). Walks the SAME authored tree used for paths. UI thread only.
    /// </summary>
    public Dictionary<string, string> CollectContentProps()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var start = RootContent();
        if (start is null)
        {
            return map;
        }

        var visited = new HashSet<FrameworkElement>();
        var stack = new Stack<FrameworkElement>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            var el = stack.Pop();
            if (!visited.Add(el))
            {
                continue;
            }

            Type t = el.GetType();
            string? cp = ContentPropertyName(t);
            if (cp != null && !_standardContentProps.Contains(cp))
            {
                map[t.Name] = cp;
            }

            foreach (var child in AuthoredChildren(el))
            {
                stack.Push(child);
            }
        }

        return map;
    }

    // The four content-property names the client's XamlSourceMap already recurses into unconditionally; any
    // type whose content property is one of these needs no ContentProps map entry.
    private static readonly HashSet<string> _standardContentProps =
        new(StringComparer.Ordinal) { "Children", "Content", "Child", "Items" };

    // ---- authored-tree index paths (source mapping, #1/#2) -----------------
    //
    // A "path" is the sequence of authored child indices from _contentHost down to an element, joined by '.'
    // (e.g. "0.1.0" = _contentHost's child[0] -> its child[1] -> its child[0]). Both directions walk the SAME
    // AuthoredChildren enumeration used for hit-testing, so PathForElement and ElementForPath are exact
    // inverses. The client reconstructs the identical path from the XAML source (document-order element walk),
    // giving a stable bridge between a live element and its text span without mutating the user's markup.

    /// <summary>The authored-tree path of <paramref name="fe"/> relative to the content host, or null if unmapped.</summary>
    private string? PathForElement(FrameworkElement fe)
    {
        var authored = AuthoredSet();
        if (!authored.Contains(fe))
        {
            return null;
        }

        // Authored-ancestor chain, deepest-first, via the authored parent map (not the visual tree).
        var chain = new List<FrameworkElement>();
        DependencyObject? node = fe;
        while (node is FrameworkElement afe && !ReferenceEquals(node, _contentHost))
        {
            chain.Add(afe);
            node = _authoredParent.TryGetValue(afe, out var p) ? p : null;
        }

        if (!ReferenceEquals(node, _contentHost))
        {
            return null;
        }

        chain.Reverse(); // root-first

        var indices = new List<int>(chain.Count);
        DependencyObject parent = _contentHost;
        foreach (var el in chain)
        {
            int idx = IndexInAuthoredChildren(parent, el);
            if (idx < 0 && _templateSiblingIndex.TryGetValue(el, out var templateIdx))
            {
                idx = templateIdx;
            }
            if (idx < 0)
            {
                return null; // structural mismatch — give up rather than emit a wrong path
            }

            indices.Add(idx);
            parent = el;
        }

        return indices.Count == 0 ? null : string.Join(".", indices);
    }

    /// <summary>Resolves an authored-tree <paramref name="path"/> (e.g. "0.1.0") to its element, or null.</summary>
    private FrameworkElement? ElementForPath(string path)
    {
        var parts = path.Split('.');
        DependencyObject current = _contentHost;
        for (int seg = 0; seg < parts.Length; seg++)
        {
            if (!int.TryParse(parts[seg], out int idx) || idx < 0)
            {
                return null;
            }

            FrameworkElement? next = null;
            int i = 0;
            foreach (var child in AuthoredChildren(current))
            {
                if (i++ == idx)
                {
                    next = child;
                    break;
                }
            }

            if (next is null)
            {
                App.Log($"ElementForPath '{path}': segment {seg} wants child {idx} of {current.GetType().Name}, which has {i}.");
                return null;
            }

            current = next;
        }

        return ReferenceEquals(current, _contentHost) ? null : current as FrameworkElement;
    }

    /// <summary>The index of <paramref name="child"/> within <paramref name="parent"/>'s authored children, or -1.</summary>
    private int IndexInAuthoredChildren(DependencyObject parent, FrameworkElement child)
    {
        int i = 0;
        foreach (var c in AuthoredChildren(parent))
        {
            if (ReferenceEquals(c, child))
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    /// <summary>Applies the selection rule for a click at <paramref name="pt"/>: select the deepest authored
    /// element under the cursor (so a control the user drew in the XAML is picked directly — no drill-in), and
    /// when the SAME spot is clicked again, walk the selection one level UP toward the root. Stateful (updates
    /// <c>_walkLeaf</c>); call once per click.</summary>
    private FrameworkElement? PickForClick(Point pt)
    {
        var chain = AuthoredChain(pt);
        if (chain.Count == 0)
        {
            _walkLeaf = null;
            return null;
        }

        var leaf = chain[chain.Count - 1];
        FrameworkElement target;
        if (_selected != null && ReferenceEquals(leaf, _walkLeaf) && chain.Contains(_selected))
        {
            // Re-click on the same spot: climb one authored level up from the current selection.
            int idx = chain.IndexOf(_selected);
            target = idx > 0 ? chain[idx - 1] : chain[0];
        }
        else
        {
            // Fresh pick: the deepest authored element under the cursor (what the user clicked).
            target = leaf;
        }

        _walkLeaf = leaf;
        return target;
    }

    /// <summary>The deepest authored element under <paramref name="pt"/> (for hover preview), or null.</summary>
    private FrameworkElement? LeafUnder(Point pt)
    {
        var chain = AuthoredChain(pt);
        return chain.Count == 0 ? null : chain[chain.Count - 1];
    }

    // ---- selection tag inside the previewer (#1, #4) -----------------------

    /// <summary>Sets the selection tag's type/name/size text from the current selection payload.</summary>
    private void UpdateSelectionTag(DesignSelectionPayload p)
    {
        _lastChromeLayout = null;
        _tagType.Text = p.TypeName;
        bool hasName = !string.IsNullOrEmpty(p.Name);
        _tagName.Text = hasName ? p.Name! : string.Empty;
        _tagName.Visibility = hasName ? Visibility.Visible : Visibility.Collapsed;

        var dims = ZoomMath.FormatDimensions(p.ActualW, p.ActualH);
        _tagSize.Text = dims;
        _tagSize.Visibility = (!_selectedHidden && !string.IsNullOrEmpty(dims)) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Floats the selection tag at the selection's top-left, just above it (drops inside if no room).</summary>
    private void PositionSelectionTag(Rect selection)
    {
        try
        {
            if (_tagHidden != null)
            {
                _tagHidden.Visibility = _selectedHidden ? Visibility.Visible : Visibility.Collapsed;
            }
            _tagSize.Visibility = (!_selectedHidden && !string.IsNullOrEmpty(_tagSize.Text)) ? Visibility.Visible : Visibility.Collapsed;

            _selectionTag.Visibility = Visibility.Visible;
            _selectionTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double th = _selectionTag.DesiredSize.Height;

            if (_selectedHidden)
            {
                // Pin to the artboard's top-left (chrome is in screen space) without implying a location.
                Canvas.SetLeft(_selectionTag, 4);
                Canvas.SetTop(_selectionTag, 4);
                return;
            }

            var (left, top) = ZoomMath.ChipPosition(selection.Left, selection.Top, _selectionTag.DesiredSize.Width, th,
                _chromeCanvas.ActualWidth, _chromeCanvas.ActualHeight);

            Canvas.SetLeft(_selectionTag, left);
            Canvas.SetTop(_selectionTag, top);
        }
        catch (Exception ex)
        {
            App.Log("PositionSelectionTag failed: " + ex.Message);
        }
    }

    private Rect BoundsOf(FrameworkElement fe)
    {
        try
        {
            var gt = fe.TransformToVisual(_adornerCanvas);
            return gt.TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
        }
        catch
        {
            return new Rect(0, 0, 0, 0);
        }
    }

    private Rect DrawAdorner(FrameworkElement fe)
    {
        var r = BoundsOf(fe);
        bool hidden = !fe.IsLoaded || r.Width <= 0 || r.Height <= 0;
        return DrawAdorner(r, hidden);
    }

    private Rect DrawAdorner(Rect r, bool hidden)
    {
        // BB-026: a collapsed/unrealized element (overflow command, closed flyout, Visibility=Collapsed) has no
        // on-screen box; don't draw a 0x0 rectangle at the artboard corner — the tag says "not visible" instead.
        _selectedHidden = hidden;
        if (_selectedHidden)
        {
            _selectRect.Visibility = Visibility.Collapsed;
            return r;
        }

        Canvas.SetLeft(_selectRect, r.X);
        Canvas.SetTop(_selectRect, r.Y);
        _selectRect.Width = Math.Max(0, r.Width);
        _selectRect.Height = Math.Max(0, r.Height);
        _selectRect.Visibility = Visibility.Visible;
        return r;
    }

    private void ClearAdorner()
    {
        WatchSelectedSize(null);
        _lastChromeLayout = null;
        _selectedHidden = false;
        _selectRect.Visibility = Visibility.Collapsed;
        _selectionTag.Visibility = Visibility.Collapsed;
        try { _actionsFlyout.Hide(); } catch { }
    }

    private int GetOrAssignId(FrameworkElement fe)
    {
        if (_elToId.TryGetValue(fe, out var existing))
        {
            return existing;
        }

        int id = _nextId++;
        _elToId[fe] = id;
        _idToEl[id] = new WeakReference<FrameworkElement>(fe);
        return id;
    }
}

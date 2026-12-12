#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;

namespace WinUIXamlPreview.UI
{
    /// <summary>Pure filtering/sorting logic for <see cref="PropertyPanelControl"/>.</summary>
    internal static class PropertyPanelFilter
    {
        public static IReadOnlyList<PropRow> Apply(IReadOnlyList<PropRow> rows, string? query, bool alphabetical)
        {
            if (rows == null || rows.Count == 0)
            {
                return Array.Empty<PropRow>();
            }

            var q = (query ?? "").Trim();
            IEnumerable<PropRow> filtered = rows;
            if (q.Length > 0)
            {
                filtered = rows.Where(r =>
                    (r.Name != null && r.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (r.Value != null && r.Value.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (r.Category != null && r.Category.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            if (alphabetical)
            {
                filtered = filtered.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => r.Category, StringComparer.OrdinalIgnoreCase);
            }

            return filtered.ToList();
        }
    }

    /// <summary>
    /// The design-time property panel (plan §41) — read-only. A code-built WPF control that shows the
    /// currently-selected element's type/name header, search &amp; sort controls, and a Name/Value list with
    /// one-click copy. Everything is themed via VS environment colors/fonts (no stock ListView/GridView/ComboBox
    /// chrome, which renders light in dark themes). Subscribes to <see cref="PreviewerSelection"/> and rebuilds
    /// on each selection.
    /// </summary>
    internal sealed class PropertyPanelControl : UserControl
    {
        private const string NameColumnGroup = "PropName";

        private readonly TextBlock _typeText;
        private readonly TextBlock _nameText;
        private readonly TextBox _searchBox;
        private readonly TextBlock _searchPlaceholder;
        private readonly Button _clearSearchButton;
        private readonly Button _sortCategorizedButton;
        private readonly Button _sortAlphaButton;
        private readonly TextBlock _emptyText;
        private readonly ScrollViewer _scroller;
        private readonly StackPanel _rowsPanel;
        private SelectionSnapshot? _currentSnapshot;
        private bool _alphabetical;

        public PropertyPanelControl()
        {
            SetResourceReference(FontFamilyProperty, VsFonts.EnvironmentFontFamilyKey);
            SetResourceReference(FontSizeProperty, VsFonts.EnvironmentFontSizeKey);

            var root = new DockPanel { LastChildFill = true };
            root.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

            // ---- header (element type + name) ----
            var header = new StackPanel { Margin = new Thickness(12, 10, 12, 8) };
            _typeText = new TextBlock
            {
                Text = "No selection",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _typeText.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _nameText = new TextBlock
            {
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _nameText.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            header.Children.Add(_typeText);
            header.Children.Add(_nameText);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // ---- toolbar: Categorized / A-Z toggle + Search filter ----
            var controlsGrid = new Grid { Margin = new Thickness(12, 0, 12, 8) };
            controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sortPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _sortCategorizedButton = MakeIconToggleButton(KnownMonikers.CategorizedView, "Categorized", "Group properties by category", "PropertiesSortCategorized", () => SetSortMode(alphabetical: false));
            _sortAlphaButton = MakeIconToggleButton(KnownMonikers.SortAscending, "Alphabetical", "Sort properties alphabetically (A–Z)", "PropertiesSortAlpha", () => SetSortMode(alphabetical: true));
            _sortAlphaButton.Margin = new Thickness(2, 0, 0, 0);
            sortPanel.Children.Add(_sortCategorizedButton);
            sortPanel.Children.Add(_sortAlphaButton);
            Grid.SetColumn(sortPanel, 0);
            controlsGrid.Children.Add(sortPanel);

            var searchBorder = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Height = 24,
                SnapsToDevicePixels = true,
            };
            searchBorder.SetResourceReference(Border.BackgroundProperty, EnvironmentColors.ComboBoxBackgroundBrushKey);
            searchBorder.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);

            var searchInner = new Grid();
            searchInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            searchInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _searchBox = new TextBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 2, 0),
                FontSize = 12,
            };
            _searchBox.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            _searchBox.SetResourceReference(TextBox.CaretBrushProperty, EnvironmentColors.ToolWindowTextBrushKey);
            AutomationProperties.SetName(_searchBox, "Search properties");
            AutomationProperties.SetAutomationId(_searchBox, "PropertiesSearchBox");
            _searchBox.TextChanged += OnSearchTextChanged;
            _searchBox.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape && !string.IsNullOrEmpty(_searchBox.Text))
                {
                    _searchBox.Clear();
                    e.Handled = true;
                }
            };
            Grid.SetColumn(_searchBox, 0);

            _searchPlaceholder = new TextBlock
            {
                Text = "Search properties…",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 12,
                IsHitTestVisible = false,
            };
            _searchPlaceholder.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            Grid.SetColumn(_searchPlaceholder, 0);

            _clearSearchButton = new Button
            {
                Content = "×",
                Width = 20,
                Height = 20,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = "Clear search",
                Visibility = Visibility.Collapsed,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _clearSearchButton.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            AutomationProperties.SetName(_clearSearchButton, "Clear search");
            AutomationProperties.SetAutomationId(_clearSearchButton, "PropertiesClearSearch");
            _clearSearchButton.Click += (_, __) => { _searchBox.Clear(); _searchBox.Focus(); };
            Grid.SetColumn(_clearSearchButton, 1);

            searchInner.Children.Add(_searchPlaceholder);
            searchInner.Children.Add(_searchBox);
            searchInner.Children.Add(_clearSearchButton);
            searchBorder.Child = searchInner;
            Grid.SetColumn(searchBorder, 2);
            controlsGrid.Children.Add(searchBorder);

            DockPanel.SetDock(controlsGrid, Dock.Top);
            root.Children.Add(controlsGrid);
            UpdateSortButtonVisuals();

            var divider = new Rectangle { Height = 1, Margin = new Thickness(12, 0, 12, 0) };
            divider.SetResourceReference(Shape.FillProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            DockPanel.SetDock(divider, Dock.Top);
            root.Children.Add(divider);

            // ---- empty-state hint ----
            _emptyText = new TextBlock
            {
                Text = "Select an element in the preview to inspect its properties.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(12, 10, 12, 10),
            };
            _emptyText.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);
            DockPanel.SetDock(_emptyText, Dock.Top);
            root.Children.Add(_emptyText);

            // ---- property list (Name | Value | Copy) ----
            _rowsPanel = new StackPanel { Margin = new Thickness(12, 4, 12, 12) };
            Grid.SetIsSharedSizeScope(_rowsPanel, true);
            _scroller = new ScrollViewer
            {
                Content = _rowsPanel,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Visibility = Visibility.Collapsed,
            };
            root.Children.Add(_scroller);

            Content = root;

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private static Button MakeIconToggleButton(ImageMoniker moniker, string name, string tooltip, string automationId, Action onClick)
        {
            var b = new Button
            {
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Content = new CrispImage { Moniker = moniker, Width = 14, Height = 14 },
            };
            PreviewChrome.KeyboardOnlyFocus(b);
            AutomationProperties.SetName(b, name);
            AutomationProperties.SetAutomationId(b, automationId);
            b.Click += (_, __) => onClick();
            return b;
        }

        private void SetSortMode(bool alphabetical)
        {
            if (_alphabetical == alphabetical) { return; }
            _alphabetical = alphabetical;
            UpdateSortButtonVisuals();
            Render(_currentSnapshot, resetScroll: true);
        }

        private void UpdateSortButtonVisuals()
        {
            ApplyToggleState(_sortCategorizedButton, !_alphabetical);
            ApplyToggleState(_sortAlphaButton, _alphabetical);
        }

        private static void ApplyToggleState(Button button, bool active)
        {
            if (active)
            {
                button.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.CommandBarSelectedBrushKey);
                button.SetResourceReference(Control.BorderBrushProperty, EnvironmentColors.CommandBarSelectedBorderBrushKey);
            }
            else
            {
                button.Background = Brushes.Transparent;
                button.BorderBrush = Brushes.Transparent;
            }
        }

        private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
        {
            bool hasText = !string.IsNullOrEmpty(_searchBox.Text);
            _searchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
            _clearSearchButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;
            Render(_currentSnapshot, resetScroll: true);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            PreviewerSelection.Changed += OnSelectionChanged;
            Render(PreviewerSelection.Current, resetScroll: true);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            PreviewerSelection.Changed -= OnSelectionChanged;
        }

        private void OnSelectionChanged(SelectionSnapshot? snapshot)
        {
            if (!Dispatcher.CheckAccess())
            {
                _ = Dispatcher.BeginInvoke(new Action(() => Render(snapshot, resetScroll: true)));
                return;
            }

            Render(snapshot, resetScroll: true);
        }

        private void Render(SelectionSnapshot? snapshot, bool resetScroll)
        {
            _currentSnapshot = snapshot;
            _rowsPanel.Children.Clear();

            if (snapshot == null)
            {
                _typeText.Text = "No selection";
                _nameText.Text = "";
                _nameText.Visibility = Visibility.Collapsed;
                _emptyText.Text = "Select an element in the preview to inspect its properties.";
                _emptyText.Visibility = Visibility.Visible;
                _scroller.Visibility = Visibility.Collapsed;
                return;
            }

            _typeText.Text = snapshot.ElementType;
            _nameText.Text = string.IsNullOrEmpty(snapshot.Name) ? "(unnamed)" : snapshot.Name;
            _nameText.Visibility = Visibility.Visible;

            var query = _searchBox.Text;
            var rows = PropertyPanelFilter.Apply(snapshot.Props, query, _alphabetical);

            string? lastCategory = null;
            foreach (var row in rows)
            {
                if (!_alphabetical && !string.Equals(row.Category, lastCategory, StringComparison.Ordinal))
                {
                    lastCategory = row.Category;
                    _rowsPanel.Children.Add(BuildCategoryHeader(row.Category, first: _rowsPanel.Children.Count == 0));
                }

                _rowsPanel.Children.Add(BuildRow(row));
            }

            bool any = _rowsPanel.Children.Count > 0;
            if (!any)
            {
                _emptyText.Text = string.IsNullOrWhiteSpace(query)
                    ? "No inspectable properties for this element."
                    : $"No properties matching \"{query.Trim()}\".";
            }
            _emptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
            _scroller.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (resetScroll)
            {
                _scroller.ScrollToTop();
            }
        }

        private static FrameworkElement BuildCategoryHeader(string category, bool first)
        {
            var panel = new StackPanel { Margin = new Thickness(0, first ? 6 : 10, 0, 4) };
            if (!first)
            {
                var separator = new Rectangle { Height = 1, Margin = new Thickness(0, 0, 0, 10), Opacity = 0.8 };
                separator.SetResourceReference(Shape.FillProperty, EnvironmentColors.ToolWindowBorderBrushKey);
                panel.Children.Add(separator);
            }

            var text = new TextBlock { Text = category, FontWeight = FontWeights.Bold, FontSize = 13 };
            text.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            panel.Children.Add(text);
            return panel;
        }

        private static FrameworkElement BuildRow(PropRow row)
        {
            var container = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(2, 2, 2, 2),
                Margin = new Thickness(-2, 1, -2, 1),
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = GridLength.Auto,
                MinWidth = 110,
                SharedSizeGroup = NameColumnGroup,
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBlock { Text = row.Name, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey);

            var value = new TextBlock
            {
                Text = row.Value,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = string.IsNullOrEmpty(row.Value) ? null : row.Value,
            };
            value.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            Grid.SetColumn(value, 2);

            // BB-064: screen readers hear "Width: 200" as one item, not two unrelated texts.
            AutomationProperties.SetLabeledBy(value, name);
            AutomationProperties.SetName(value, row.Name + ": " + (string.IsNullOrEmpty(row.Value) ? "empty" : row.Value));

            var copyBtn = new Button
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = $"Copy value ({row.Name})",
                Opacity = 0,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new CrispImage { Moniker = KnownMonikers.Copy, Width = 13, Height = 13 },
            };
            PreviewChrome.KeyboardOnlyFocus(copyBtn);
            AutomationProperties.SetName(copyBtn, "Copy " + row.Name);
            copyBtn.Click += (_, __) => TryCopyText(row.Value ?? "");
            Grid.SetColumn(copyBtn, 3);

            container.MouseEnter += (_, __) =>
            {
                container.SetResourceReference(Border.BackgroundProperty, EnvironmentColors.CommandBarHoverBrushKey);
                copyBtn.Opacity = 0.85;
                copyBtn.IsHitTestVisible = true;
            };
            container.MouseLeave += (_, __) =>
            {
                container.Background = Brushes.Transparent;
                copyBtn.Opacity = 0;
                copyBtn.IsHitTestVisible = false;
            };

            var menu = Editor.PreviewToolbar.ThemeMenu(new ContextMenu());
            var copyVal = new MenuItem { Header = "Copy value" };
            copyVal.Click += (_, __) => TryCopyText(row.Value ?? "");
            var copyPair = new MenuItem { Header = "Copy Name = Value" };
            copyPair.Click += (_, __) => TryCopyText($"{row.Name}=\"{row.Value ?? ""}\"");
            menu.Items.Add(copyVal);
            menu.Items.Add(copyPair);
            container.ContextMenu = menu;

            grid.Children.Add(name);
            grid.Children.Add(value);
            grid.Children.Add(copyBtn);
            container.Child = grid;
            return container;
        }

        private static void TryCopyText(string text)
        {
            try { Clipboard.SetText(text); }
            catch { /* clipboard can be transiently locked by another process */ }
        }
    }
}

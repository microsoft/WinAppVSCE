using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SmokeFixture;

/// <summary>Adds and removes elements at run time, lists items, and opens a ContentDialog made in code.</summary>
public sealed partial class DevToolsDynamicPage : Page
{
    private readonly ObservableCollection<string> _items = new() { "List item 1", "List item 2", "List item 3" };
    private int _added;

    public DevToolsDynamicPage()
    {
        InitializeComponent();
        FixtureList.ItemsSource = _items;
    }

    private void OnAddItem_Click(object sender, RoutedEventArgs e)
    {
        _added++;
        var item = new TextBlock { Name = $"DynamicItem{_added}", Text = $"Dynamic item {_added}" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, item.Name);
        DynamicItems.Children.Add(item);
        _items.Add($"List item {_items.Count + 1}");
    }

    private void OnRemoveItem_Click(object sender, RoutedEventArgs e)
    {
        if (DynamicItems.Children.Count > 0)
        {
            DynamicItems.Children.RemoveAt(DynamicItems.Children.Count - 1);
        }
        if (_items.Count > 0)
        {
            _items.RemoveAt(_items.Count - 1);
        }
    }

    private async void OnShowDialog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Fixture dialog",
            Content = new TextBlock { Name = "DialogBodyText", Text = "Dialog body" },
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }

    /// <summary>A second window for the window switcher; its content is a panel, which the overlay needs.</summary>
    private void OnSecondWindow_Click(object sender, RoutedEventArgs e)
    {
        var root = new Grid { Name = "SecondWindowRoot" };
        root.Children.Add(new TextBlock { Name = "SecondWindowText", Text = "Second window" });
        new Window { Title = "Fixture second window", Content = root }.Activate();
    }
}

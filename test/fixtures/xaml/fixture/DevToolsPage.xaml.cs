using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SmokeFixture;

/// <summary>
/// The page the DevTools E2E specs inspect, shown instead of <see cref="SmokePage"/> when launched with <c>--devtools-page</c>.
/// </summary>
public sealed partial class DevToolsPage : Page, INotifyPropertyChanged
{
    private string _editable = "Editable value";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Title { get; } = "Bound fixture";

    /// <summary>A secret DevTools must refuse to bind to.</summary>
    public string Password { get; } = "fixture-secret";

    public string[] Chips { get; } = ["Text", "Image", "Audio"];

    /// <summary>Empty, like a search box nobody typed in; FixtureBrokenEcho misspells it.</summary>
    public string Filter { get; } = "";

    private bool _isCompact;

    public bool IsCompact
    {
        get => _isCompact;
        set { _isCompact = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCompact))); }
    }

    public string Editable
    {
        get => _editable;
        set { _editable = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Editable))); }
    }

    public DevToolsPage()
    {
        InitializeComponent();
        DataContext = this;
        _clock.Tick += (_, _) => FixtureLiveClock.Text = DateTime.Now.ToString("HH:mm:ss");
        Loaded += (_, _) => VisualStateManager.GoToState(this, "FixtureHighlighted", false);
    }

    /// <summary>A clock rewriting <c>FixtureLiveClock</c> every second while on: a live element for the panel to follow.</summary>
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };

    private void OnClockToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_clock.IsEnabled) { _clock.Stop(); } else { _clock.Start(); }
    }

    /// <summary>Moves keyboard focus from inside the app, which works while its window is in the background.</summary>
    private void OnFixtureButton_Click(object sender, RoutedEventArgs e) => FixtureTwoWayBox.Focus(FocusState.Programmatic);
}

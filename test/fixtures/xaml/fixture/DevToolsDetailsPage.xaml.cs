using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace SmokeFixture;

/// <summary>A page to navigate to and back from, holding a broken binding, a converter and clipped text.</summary>
public sealed partial class DevToolsDetailsPage : Page
{
    public string Title { get; } = "Details title";

    public DevToolsDetailsPage()
    {
        InitializeComponent();
        DataContext = this;
    }

    private void OnBack_Click(object sender, RoutedEventArgs e)
    {
        if (Frame.CanGoBack)
        {
            Frame.GoBack();
        }
    }
}

/// <summary>Upper-cases a bound string, so DevTools has a named converter to report.</summary>
public sealed partial class UpperCaseConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value?.ToString()?.ToUpperInvariant() ?? string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}

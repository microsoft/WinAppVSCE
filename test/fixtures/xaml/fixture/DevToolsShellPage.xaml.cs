using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace SmokeFixture;

/// <summary>
/// The DevTools E2E shell: a NavigationView over DevToolsPage, DevToolsDetailsPage and DevToolsDynamicPage,
/// so tests can navigate away from a selected element and back.
/// </summary>
public sealed partial class DevToolsShellPage : Page
{
    public DevToolsShellPage()
    {
        InitializeComponent();
        FixtureContentFrame.Navigate(typeof(DevToolsPage));
    }

    private void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        var target = (args.InvokedItemContainer?.Tag as string) switch
        {
            "Details" => typeof(DevToolsDetailsPage),
            "Dynamic" => typeof(DevToolsDynamicPage),
            _ => typeof(DevToolsPage),
        };
        if (FixtureContentFrame.CurrentSourcePageType != target)
        {
            FixtureContentFrame.Navigate(target);
        }
    }

    private void OnBackRequested(NavigationView sender, NavigationViewBackRequestedEventArgs args)
    {
        if (FixtureContentFrame.CanGoBack)
        {
            FixtureContentFrame.GoBack();
        }
    }

    private void OnNavigated(object sender, NavigationEventArgs e)
    {
        FixtureNav.IsBackEnabled = FixtureContentFrame.CanGoBack;
    }
}

#nullable enable

using System;
using System.IO;
using Surface;

namespace WinUIXamlPreview.UnitTests;

internal static partial class Program
{
    private static void CustomControlXamlLocatorTests()
    {
        CustomControlXamlLocator.ClearCache();

        var sol = Path.Combine(s_root, "elem-actions-sln");
        var appProj = Path.Combine(sol, "App");
        var libProj = Path.Combine(sol, "SharedControls");
        var outside = Path.Combine(s_root, "elem-actions-outside");
        Directory.CreateDirectory(Path.Combine(appProj, "Pages"));
        Directory.CreateDirectory(Path.Combine(appProj, "Controls"));
        Directory.CreateDirectory(Path.Combine(appProj, "bin", "Debug"));
        Directory.CreateDirectory(Path.Combine(appProj, "obj", "Debug"));
        Directory.CreateDirectory(Path.Combine(libProj, "Cards"));
        Directory.CreateDirectory(outside);

        File.WriteAllText(Path.Combine(sol, "Demo.sln"), "");
        File.WriteAllText(Path.Combine(appProj, "App.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(libProj, "SharedControls.csproj"), "<Project />");

        var pageXaml = Path.Combine(appProj, "Pages", "MainPage.xaml");
        File.WriteAllText(pageXaml, "<Page x:Class=\"App.Pages.MainPage\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" />");

        var localCard = Path.Combine(appProj, "Controls", "AircraftCard.xaml");
        File.WriteAllText(localCard, "<UserControl x:Class=\"App.Controls.AircraftCard\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" />");

        // Stale/generated copies in bin/ and obj/ must be ignored even with matching x:Class.
        var binCopy = Path.Combine(appProj, "bin", "Debug", "OnlyInBin.xaml");
        File.WriteAllText(binCopy, "<UserControl x:Class=\"App.Controls.OnlyInBin\" />");
        var objCopy = Path.Combine(appProj, "obj", "Debug", "OnlyInObj.xaml");
        File.WriteAllText(objCopy, "<UserControl x:Class=\"App.Controls.OnlyInObj\" />");

        var siblingCard = Path.Combine(libProj, "Cards", "StatusBadge.xaml");
        File.WriteAllText(siblingCard, "<UserControl x:Class=\"SharedControls.Cards.StatusBadge\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" />");

        var outsideXaml = Path.Combine(outside, "Secret.xaml");
        File.WriteAllText(outsideXaml, "<UserControl x:Class=\"Outside.Secret\" />");

        Check("built-in WinUI type returns null",
            CustomControlXamlLocator.Find(pageXaml, "Microsoft.UI.Xaml.Controls.Button", "Button") == null);

        Check("active document itself is excluded",
            CustomControlXamlLocator.Find(pageXaml, "App.Pages.MainPage", "MainPage") == null);

        var foundLocal = CustomControlXamlLocator.Find(pageXaml, "App.Controls.AircraftCard", "AircraftCard");
        Check("resolves custom UserControl in same project by x:Class",
            string.Equals(foundLocal, localCard, StringComparison.OrdinalIgnoreCase),
            $"got={foundLocal}");

        var foundSibling = CustomControlXamlLocator.Find(pageXaml, "SharedControls.Cards.StatusBadge", "StatusBadge");
        Check("resolves custom UserControl in sibling project under .sln",
            string.Equals(foundSibling, siblingCard, StringComparison.OrdinalIgnoreCase),
            $"got={foundSibling}");

        // Cache poisoning regression: inspecting a control's own .xaml must return null without
        // poisoning the cache for a later lookup from another page in the same warm process.
        CustomControlXamlLocator.ClearCache();
        Check("self-document lookup returns null for AircraftCard.xaml",
            CustomControlXamlLocator.Find(localCard, "App.Controls.AircraftCard", "AircraftCard") == null);
        var foundAfterSelf = CustomControlXamlLocator.Find(pageXaml, "App.Controls.AircraftCard", "AircraftCard");
        Check("subsequent lookup from MainPage.xaml still resolves AircraftCard.xaml",
            string.Equals(foundAfterSelf, localCard, StringComparison.OrdinalIgnoreCase),
            $"got={foundAfterSelf}");

        Check("skips CommunityToolkit built-in types without scanning",
            CustomControlXamlLocator.IsBuiltInType("CommunityToolkit.WinUI.Controls.SettingsCard"));

        Check("skips bin/ directory",
            CustomControlXamlLocator.Find(pageXaml, "App.Controls.OnlyInBin", "OnlyInBin") == null);

        Check("skips obj/ directory",
            CustomControlXamlLocator.Find(pageXaml, "App.Controls.OnlyInObj", "OnlyInObj") == null);

        Check("code-only control returns null",
            CustomControlXamlLocator.Find(pageXaml, "App.Controls.CodeOnlyControl", "CodeOnlyControl") == null);

        // Defense-in-depth VS path containment guard:
        Check("IsSafeControlXamlPath allows in-project .xaml",
            CustomControlXamlLocator.IsSafeControlXamlPath(localCard, pageXaml));

        Check("IsSafeControlXamlPath allows sibling-project .xaml inside solution",
            CustomControlXamlLocator.IsSafeControlXamlPath(siblingCard, pageXaml));

        Check("IsSafeControlXamlPath rejects .xaml outside solution root",
            !CustomControlXamlLocator.IsSafeControlXamlPath(outsideXaml, pageXaml));

        Check("IsSafeControlXamlPath rejects traversal escaping solution root",
            !CustomControlXamlLocator.IsSafeControlXamlPath(
                Path.Combine(sol, "..", "elem-actions-outside", "Secret.xaml"), pageXaml));

        Check("IsSafeControlXamlPath rejects non-.xaml file inside project",
            !CustomControlXamlLocator.IsSafeControlXamlPath(Path.Combine(appProj, "App.csproj"), pageXaml));

        Check("IsSafeControlXamlPath rejects relative path",
            !CustomControlXamlLocator.IsSafeControlXamlPath("Controls\\AircraftCard.xaml", pageXaml));

        Check("IsSafeControlXamlPath rejects missing file",
            !CustomControlXamlLocator.IsSafeControlXamlPath(Path.Combine(appProj, "Controls", "DoesNotExist.xaml"), pageXaml));
    }
}

using System.Xml.Linq;

namespace Surface.Tests
{
    internal static partial class Program
    {
        private static void Round2Render()
        {
            // TX1: an mc:Ignorable namespace WinUI resolves (using:, clr-namespace:, its own URIs) is real markup.
            var u = CleanRoot(Doc(
                "<StackPanel xmlns:c=\"clr-namespace:Good\" xmlns:tool=\"http://example.com/tool\" mc:Ignorable=\"f c tool\">" +
                "<f:Widget x:Name=\"W\" f:Widget.Closed=\"yes\" /><c:Thing x:Name=\"C\" /><tool:Note /><TextBlock x:Name=\"T\" tool:Hint=\"h\" /></StackPanel>"));
            Check("TX1 ignorable using: element kept", Named(u, "W")?.Name.NamespaceName == "using:Surface.Tests.Fixtures");
            Check("TX1 ignorable using: attribute kept", Named(u, "W")?.Attributes().Any(a => a.Name.LocalName == "Widget.Closed") == true);
            Check("TX1 ignorable clr-namespace: element kept", Named(u, "C") is not null);
            Check("TX1 ignorable using: declaration kept",
                u.DescendantsAndSelf().SelectMany(e => e.Attributes()).Any(a => a.IsNamespaceDeclaration && a.Value == "using:Surface.Tests.Fixtures"));
            Check("TX1 unknown ignorable URI still stripped",
                !u.DescendantsAndSelf().Any(e => e.Name.NamespaceName == "http://example.com/tool" ||
                    e.Attributes().Any(a => a.Name.NamespaceName == "http://example.com/tool")));
            Check("TX1 unknown ignorable URI: neighbour kept", Named(u, "T") is not null);

            // TX1: mc:ProcessContent unwraps an ignorable wrapper, keeping (and cleaning) its children.
            var p = CleanRoot(Doc(
                "<StackPanel xmlns:tool=\"http://example.com/tool\" mc:Ignorable=\"tool\" mc:ProcessContent=\"tool:Group\">" +
                "<tool:Group><TextBlock x:Name=\"In\" tool:Hint=\"h\" /><tool:Note /></tool:Group>" +
                "<tool:Other><TextBlock x:Name=\"Gone\" /></tool:Other></StackPanel>"));
            Check("TX1 ProcessContent child kept", Named(p, "In")?.Parent?.Name.LocalName == "StackPanel", p.ToString());
            Check("TX1 ProcessContent child cleaned", Named(p, "In")?.Attributes().All(a => a.Name.NamespaceName != "http://example.com/tool") == true);
            Check("TX1 non-ProcessContent ignorable subtree dropped", Named(p, "Gone") is null &&
                !p.Descendants().Any(e => e.Name.NamespaceName == "http://example.com/tool"));
            var star = CleanRoot(Doc(
                "<StackPanel xmlns:tool=\"http://example.com/tool\" mc:Ignorable=\"tool\" mc:ProcessContent=\"tool:*\">" +
                "<tool:Any><TextBlock x:Name=\"S\" /></tool:Any></StackPanel>"));
            Check("TX1 ProcessContent prefix:* unwraps", Named(star, "S") is not null);

            // LV1: the hint needs a depth-like failure and a tree past WinUI's measured limit (256 parses, 257 fails).
            static string Nest(int n, string open, string close) =>
                Doc(string.Concat(Enumerable.Repeat(open, n)) + string.Concat(Enumerable.Repeat(close, n)), "Border");
            var deep = Nest(400, "<Border>", "</Border>");
            const string typo = "XamlParseException: The type 'Bordr' was not found. [Line: 1 Position: 900]";
            Eq("LV1 explained error on a deep tree: no hint", typo, XamlErrorText.WithDepthHint(typo, deep, typo));
            Check("LV1 opaque error on a deep tree: hint",
                XamlErrorText.WithDepthHint("x", deep, "XamlParseException: " + XamlErrorText.OpaqueWinUiText + " [Line: 1 Position: 9]").Contains("Reduce nesting"));
            Check("LV1 stack overflow on a deep tree: hint",
                XamlErrorText.WithDepthHint("x", deep, "COMException: Stack overflow (0x800703E9)").Contains("Reduce nesting"));
            var d256 = Nest(255, "<Border>", "</Border>");
            Eq("LV1 256-deep tree (WinUI parses it): no hint", "x", XamlErrorText.WithDepthHint("x", d256, null));
            Check("LV1 257-deep tree (WinUI fails): hint",
                XamlErrorText.WithDepthHint("x", Nest(256, "<Border>", "</Border>"), "COMException: E_UNKNOWN_ERROR [Line: 1 Position: 2116]").Contains("nested 257 levels"));
            var props = Nest(199, "<Border.Child><Border>", "</Border></Border.Child>");
            Eq("LV1 property elements count (WinUI fails on them too)", "399", XamlErrorText.MaxElementDepth(props).ToString());
            Eq("LV1 empty elements counted", "3", XamlErrorText.MaxElementDepth(Doc("<Border><Grid.Resources /><Border /></Border>")).ToString());

            // SF8: the layout-cycle fatal is attributed only on the signature measured from WinUI.
            var classNa = new System.Runtime.InteropServices.COMException("ClassFactory cannot supply requested class", unchecked((int)0x80040111));
            const long Long = 60_000;
            Check("SF8 measured signature attributed",
                XamlErrorText.IsLayoutCycleFollowUp(classNa, "Windows.ApplicationModel.LimitedAccessFeatures", Long));
            Check("SF8 0x80040111 right after a recorded cycle attributed", XamlErrorText.IsLayoutCycleFollowUp(classNa, "", 500));
            Check("SF8 0x80040111 long after, other text: not attributed", !XamlErrorText.IsLayoutCycleFollowUp(classNa, "Some.Other.Class", Long));
            Check("SF8 other HRESULT in the window: not attributed",
                !XamlErrorText.IsLayoutCycleFollowUp(new InvalidOperationException("x"), "Windows.ApplicationModel.LimitedAccessFeatures", 500));
            Check("SF8 message text alone (wrong HRESULT): not attributed",
                !XamlErrorText.IsLayoutCycleFollowUp(new Exception("ClassFactory cannot supply requested class"), "", 500));
        }
    }
}
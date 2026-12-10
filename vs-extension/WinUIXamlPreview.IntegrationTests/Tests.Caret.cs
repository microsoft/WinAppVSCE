using System;
using System.Threading;

namespace WinUIXamlPreview.IntegrationTests
{
    internal static partial class Program
    {
        private static int OffsetOf(string path, string needle)
        {
            var text = (string)Call("text", new { path })!;
            var at = text.IndexOf(needle, StringComparison.Ordinal);
            Assert(at >= 0, $"'{needle}' not in buffer");
            return at;
        }

        /// <summary>Two-way editor caret &lt;-&gt; previewer selection sync (paths: 0=Page, 0.0=StackPanel,
        /// 0.0.0=TextBlock, 0.0.1=Button, 0.0.2=TextBox).</summary>
        private static void Group_Caret()
        {
            Run("Caret: moving the caret selects the element in the previewer", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("caret", new { path = _fx.MainPage, offset = OffsetOf(_fx.MainPage, "<Button") + 3 });
                var s = WaitFor("previewer selected Button", x => (string?)Preview(x, _fx.MainPage)!["lastSelectedPath"] == "0.0.1", 15_000);
                Assert(((string?)Preview(s, _fx.MainPage)!["lastSelectedType"] ?? "").Contains("Button"),
                    $"selected type {Preview(s, _fx.MainPage)!["lastSelectedType"]}");

                Call("caret", new { path = _fx.MainPage, offset = OffsetOf(_fx.MainPage, "PlaceholderText") });
                WaitFor("previewer selected TextBox (caret on an attribute)", x => (string?)Preview(x, _fx.MainPage)!["lastSelectedPath"] == "0.0.2", 15_000);
            });

            Run("Caret: no previewer selection when design mode is off", () =>
            {
                Fresh();
                Call("setOption", new { name = "DesignMode", value = false });
                OpenRendered(_fx.MainPage);
                Call("caret", new { path = _fx.MainPage, offset = OffsetOf(_fx.MainPage, "<Button") + 3 });
                Holds("no previewer selection", x => Preview(x, _fx.MainPage)!["lastSelectedPath"] == null, 2_500);
            });

            Run("Caret: previewer selection moves the caret and highlights the full element", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                var btn = OffsetOf(_fx.MainPage, "<Button");
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.0.1" });
                var s = WaitFor("caret on Button", x => Num(Margin(x, _fx.MainPage)!["caret"]) == btn, 5_000);
                Eq("<Button x:Name=\"Go\" Content=\"Go\" />", (string?)Margin(s, _fx.MainPage)!["selection"], "selected text");

                // Selecting a parent element highlights from its opening tag through its closing tag.
                var sp = OffsetOf(_fx.MainPage, "<StackPanel");
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.0" });
                var spSnap = WaitFor("caret on StackPanel", x => Num(Margin(x, _fx.MainPage)!["caret"]) == sp, 5_000);
                var spSel = (string?)Margin(spSnap, _fx.MainPage)!["selection"] ?? "";
                Assert(spSel.StartsWith("<StackPanel", StringComparison.Ordinal) && spSel.EndsWith("</StackPanel>", StringComparison.Ordinal),
                    $"expected full StackPanel span, got: {spSel}");
            });

            Run("Caret: previewer selection inside the caret's element leaves the caret alone", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                var inside = OffsetOf(_fx.MainPage, "Content=\"Go\"");
                Call("caret", new { path = _fx.MainPage, offset = inside });
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.0.1" });
                Thread.Sleep(300);
                Eq((double)inside, Num(Margin(Snap(), _fx.MainPage)!["caret"]), "caret");
            });

            Run("Caret: previewer selection uses the edited buffer's layout", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Edit(_fx.MainPage, "<Button", "<CheckBox x:Name=\"Inserted\" />\r\n        <Button");
                int cb = OffsetOf(_fx.MainPage, "<CheckBox"), btn = OffsetOf(_fx.MainPage, "<Button");
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.0.1" });
                WaitFor("caret on the inserted CheckBox", x => Num(Margin(x, _fx.MainPage)!["caret"]) == cb, 5_000);
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.0.2" });
                WaitFor("caret on Button (shifted)", x => Num(Margin(x, _fx.MainPage)!["caret"]) == btn, 5_000);
            });

            Run("Caret: unknown previewer path is ignored", () =>
            {
                Fresh();
                OpenRendered(_fx.MainPage);
                Call("caret", new { path = _fx.MainPage, offset = 0 });
                Call("previewerSelect", new { path = _fx.MainPage, elementPath = "0.9.9" });
                Thread.Sleep(300);
                Eq(0.0, Num(Margin(Snap(), _fx.MainPage)!["caret"]), "caret");
            });
        }
    }
}

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using WinUIXamlPreview.Editor;
using WinUIXamlPreview.Protocol;

namespace WinUIXamlPreview.UnitTests;

/// <summary>Edge cases for the socket line framing and the caret/previewer source map.</summary>
internal static partial class Program
{
    // ------------------------------------------------------------ LineDecoder

    private static List<string> Feed(LineDecoder d, byte[] bytes, int? count = null) =>
        d.Push(bytes, count ?? bytes.Length).ToList();

    private static void LineDecoderTests()
    {
        var d = new LineDecoder();
        Eq("partial line yields nothing", 0, Feed(d, Encoding.UTF8.GetBytes("{\"type\":\"pi")).Count);
        var got = Feed(d, Encoding.UTF8.GetBytes("ng\"}\n"));
        Check("line split across chunks reassembles", got.Count == 1 && got[0] == "{\"type\":\"ping\"}", string.Join("|", got));

        got = Feed(new LineDecoder(), Encoding.UTF8.GetBytes("a\nb\n\nc"));
        Check("several lines in one chunk, empty line kept, tail buffered",
            got.SequenceEqual(new[] { "a", "b", "" }), string.Join("|", got));

        got = Feed(new LineDecoder(), Encoding.UTF8.GetBytes("crlf\r\nmid\rline\n"));
        Check("CRLF trimmed, lone CR inside a line kept", got.SequenceEqual(new[] { "crlf", "mid\rline" }), string.Join("|", got));

        got = Feed(new LineDecoder(), Encoding.UTF8.GetBytes("\r\n"));
        Check("bare CRLF -> empty line", got.Count == 1 && got[0] == "", string.Join("|", got));

        // A multi-byte character split at every possible chunk boundary still decodes.
        var text = "é😀✓";
        var bytes = Encoding.UTF8.GetBytes(text + "\n");
        bool allSplits = true;
        for (int cut = 1; cut < bytes.Length; cut++)
        {
            var dd = new LineDecoder();
            var first = Feed(dd, bytes.Take(cut).ToArray());
            var second = Feed(dd, bytes.Skip(cut).ToArray());
            var all = first.Concat(second).ToList();
            if (all.Count != 1 || all[0] != text) { allSplits = false; break; }
        }
        Check("multi-byte UTF-8 split at any byte boundary", allSplits);

        d = new LineDecoder();
        got = Feed(d, new byte[] { 0x61, 0xC3, 0x28, 0xFF, 0x62, (byte)'\n', 0x6F, 0x6B, (byte)'\n' });
        Check("invalid UTF-8 -> replacement chars, no throw, next line clean",
            got.Count == 2 && got[0].StartsWith("a") && got[0].EndsWith("b") && got[0].Contains('\uFFFD') && got[1] == "ok",
            string.Join("|", got));

        // Only the first `count` bytes of a reused receive buffer are consumed.
        var buf = new byte[16];
        Encoding.ASCII.GetBytes("hi\nstale\n").CopyTo(buf, 0);
        got = Feed(new LineDecoder(), buf, 3);
        Check("count bounds the consumed bytes", got.SequenceEqual(new[] { "hi" }), string.Join("|", got));

        got = Feed(new LineDecoder(), Array.Empty<byte>());
        Eq("empty chunk yields nothing", 0, got.Count);

        // A large frame (base64 PNG-sized) survives arbitrary chunking.
        var big = new string('A', 6 * 1024 * 1024);
        var bigBytes = Encoding.ASCII.GetBytes(big + "\n");
        d = new LineDecoder();
        var lines = new List<string>();
        for (int i = 0; i < bigBytes.Length; i += 65536)
        {
            int n = Math.Min(65536, bigBytes.Length - i);
            var chunk = new byte[65536];
            Array.Copy(bigBytes, i, chunk, 0, n);
            lines.AddRange(Feed(d, chunk, n));
        }
        Check("6 MB line across 64 KB chunks", lines.Count == 1 && lines[0].Length == big.Length);

        got = Feed(d, Encoding.UTF8.GetBytes("after\n"));
        Check("decoder buffer is reset after a line", got.SequenceEqual(new[] { "after" }), string.Join("|", got));
        Check("PR5: buffer shrinks back after a large line", d.BufferCapacity <= 64 * 1024, "capacity=" + d.BufferCapacity);

        // PR5: an over-long line is dropped (reported once), and the next line still decodes.
        var dropped = new List<long>();
        var capped = new LineDecoder(maxLineBytes: 8) { OversizedLine = dropped.Add };
        got = Feed(capped, Encoding.ASCII.GetBytes("12345678\n123456789012"));
        got.AddRange(Feed(capped, Encoding.ASCII.GetBytes("345\nok\n")));
        Check("PR5: line at the cap kept, over-cap line dropped, next line clean",
            got.SequenceEqual(new[] { "12345678", "ok" }), string.Join("|", got));
        Check("PR5: dropped line reported with its length", dropped.SequenceEqual(new[] { 15L }), string.Join(",", dropped));
        Check("PR5: buffer not retained after a dropped line", capped.BufferCapacity <= 64 * 1024);
    }

    // ------------------------------------------------------------ XamlSourceMap

    private const string Pns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                               "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
                               "xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" " +
                               "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" " +
                               "xmlns:sys=\"using:System\" mc:Ignorable=\"d\"";

    private static string Names(XamlSourceMap? m) =>
        m == null ? "(null)" : string.Join(", ", m.Elements.Select(e => e.Path + "=" + e.Name.LocalName));

    /// <summary>The element at <paramref name="path"/> starts at the n-th occurrence of <paramref name="tag"/>.</summary>
    private static void SpanStartsAt(string name, XamlSourceMap? m, string text, string path, string tag, int occurrence = 0)
    {
        int at = -1;
        for (int i = 0; i <= occurrence; i++) at = text.IndexOf(tag, at + 1, StringComparison.Ordinal);
        int start = -1, end = -1;
        bool ok = m != null && m.TryGetSpan(path, out start, out end);
        Check(name, ok && start == at && end > start, $"path {path}: span [{start},{end}), expected start {at}");
    }

    private static void XamlSourceMapTests()
    {
        Check("null text -> null map", XamlSourceMap.Build(null) == null);
        Check("empty text -> null map", XamlSourceMap.Build("") == null);
        Check("malformed (mid-edit) -> null map", XamlSourceMap.Build("<Page " + Pns + "><Grid></Page>") == null);
        Check("unclosed tag -> null map", XamlSourceMap.Build("<Page " + Pns + "><Grid") == null);

        // Child ordering: comments, d:/mc: elements, x: primitives, text elements, System primitives and
        // non-content property elements are skipped; content property elements are walked into.
        var text =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<!-- leading comment -->\n" +
            "<Page " + Pns + ">\n" +
            "  <StackPanel>\n" +
            "    <!-- a comment between children -->\n" +
            "    <d:DesignOnly/>\n" +
            "    <mc:AlternateContent/>\n" +
            "    <x:String>skip</x:String>\n" +
            "    <sys:Int32>3</sys:Int32>\n" +
            "    <Button Content=\"A\"/>\n" +
            "    <TextBlock><Run Text=\"r\"/><LineBreak/></TextBlock>\n" +
            "    <Grid>\n" +
            "      <Grid.RowDefinitions><RowDefinition/></Grid.RowDefinitions>\n" +
            "      <Grid.Children><Border/></Grid.Children>\n" +
            "      <Border><Border.Child><Rectangle/></Border.Child></Border>\n" +
            "    </Grid>\n" +
            "    <Button><Button.Content><Ellipse/></Button.Content></Button>\n" +
            "    <ListView><ListView.Items><ListViewItem/></ListView.Items></ListView>\n" +
            "  </StackPanel>\n" +
            "</Page>";
        var m = XamlSourceMap.Build(text);
        Check("well-formed page maps", m != null && m.HasContent);
        var expected = "0=Page, 0.0=StackPanel, 0.0.0=Button, 0.0.1=TextBlock, 0.0.2=Grid, 0.0.2.0=Border, 0.0.2.1=Border, " +
                       "0.0.2.1.0=Rectangle, 0.0.3=Button, 0.0.3.0=Ellipse, 0.0.4=ListView, 0.0.4.0=ListViewItem";
        Eq("authored tree skips non-elements and walks content properties", expected, Names(m));

        SpanStartsAt("root span starts at <Page (after prolog/comment)", m, text, "0", "<Page");
        SpanStartsAt("first authored child skips d:/x:/sys: siblings", m, text, "0.0.0", "<Button");
        SpanStartsAt("content-property child span", m, text, "0.0.2.1.0", "<Rectangle");
        SpanStartsAt("second Button span", m, text, "0.0.3", "<Button", 1);

        m!.TryGetSpan("0.0.0", out var bStart, out var bEnd);
        int btnTag = text.IndexOf("<Button Content=\"A\"/>", StringComparison.Ordinal);
        Eq("self-closing span ends just past '/>'", btnTag + "<Button Content=\"A\"/>".Length, bEnd);
        m.TryGetSpan("0.0.2", out _, out var gridEnd);
        Eq("element span ends just past its closing tag", text.IndexOf("</Grid>", StringComparison.Ordinal) + "</Grid>".Length, gridEnd);
        m.TryGetSpan("0", out _, out var rootEnd);
        Eq("root span ends at end of </Page>", text.Length, rootEnd);

        Check("unknown path -> false", !m.TryGetSpan("0.9.9", out _, out _));
        Check("null path -> false", !m.TryGetSpan(null, out _, out _));
        Check("empty path -> false", !m.TryGetSpan("", out _, out _));

        // Caret -> path.
        Eq("caret inside nested Rectangle -> innermost path", "0.0.2.1.0", m.PathForOffset(text.IndexOf("<Rectangle", StringComparison.Ordinal) + 3));
        Eq("caret on an attribute value -> owning element", "0.0.0", m.PathForOffset(text.IndexOf("\"A\"", StringComparison.Ordinal)));
        Eq("caret inside a skipped Run -> its TextBlock", "0.0.1", m.PathForOffset(text.IndexOf("<Run", StringComparison.Ordinal)));
        Eq("caret inside a skipped RowDefinitions -> the Grid", "0.0.2", m.PathForOffset(text.IndexOf("<RowDefinition/>", StringComparison.Ordinal)));
        Check("caret in the XML prolog -> null", m.PathForOffset(5) == null);
        // Closing tags belong to their own element (formerly a known limitation: the last descendant won).
        Eq("caret at closing </Page> -> the Page", "0", m.PathForOffset(text.LastIndexOf("</Page>", StringComparison.Ordinal)));
        Eq("caret inside </Grid> -> the Grid", "0.0.2", m.PathForOffset(text.IndexOf("</Grid>", StringComparison.Ordinal) + 3));
        Eq("caret inside </StackPanel> -> the StackPanel", "0.0", m.PathForOffset(text.IndexOf("</StackPanel>", StringComparison.Ordinal) + 3));
        Eq("caret just after '/>' -> that element", "0.0.0", m.PathForOffset(btnTag + "<Button Content=\"A\"/>".Length));
        Eq("caret in whitespace between children -> the parent", "0.0.2", m.PathForOffset(text.IndexOf("</Grid>", StringComparison.Ordinal) - 2));
        Check("caret past end -> null", m.PathForOffset(text.Length + 10) == null);
        Check("caret in trailing whitespace after the root -> null", XamlSourceMap.Build(text + "\n\n")!.PathForOffset(text.Length + 1) == null);

        // Tokenizer edge cases: '>' and '/>' inside quoted values, comments and CDATA must not end a tag.
        var tricky = "<Page " + Pns + "><StackPanel Tag=\"a>b/>\"><!-- <Button/> --><TextBlock><![CDATA[ </StackPanel> ]]></TextBlock>" +
                     "<Button Tag='x>'/></StackPanel></Page>";
        var mt = XamlSourceMap.Build(tricky);
        mt!.TryGetSpan("0.0", out var spS, out var spE);
        Eq("quoted '>' / comment / CDATA: StackPanel span is exact", tricky.IndexOf("</Page>", StringComparison.Ordinal), spE);
        Eq("quoted '>' / comment / CDATA: Button mapped", "0=Page, 0.0=StackPanel, 0.0.0=TextBlock, 0.0.1=Button", Names(mt));
        Eq("caret on </StackPanel> after tricky content -> StackPanel", "0.0", mt.PathForOffset(tricky.IndexOf("</StackPanel></Page>", StringComparison.Ordinal) + 2));

        // DOCTYPE with an internal subset is skipped; an entity that expands to markup makes the scan disagree
        // with the parser, so the map falls back to next-sibling ends (still usable, never wrong-element).
        var dtd = "<!DOCTYPE Page [ <!ENTITY e \"<Button/>\"> ]>\n<Page " + Pns + "><StackPanel>&e;<TextBlock/></StackPanel></Page>";
        var md = XamlSourceMap.Build(dtd);
        if (md != null)
        {
            Check("DTD entity markup: falls back, root still maps", md.HasContent && md.TryGetSpan("0", out _, out _));
        }
        else
        {
            Check("DTD entity markup: parser refused (no map)", true);
        }

        // CRLF line endings, tabs and non-BMP characters must not skew offsets.
        var crlf = text.Replace("\n", "\r\n").Replace("    <Button Content=\"A\"/>", "\t\t<Button Content=\"😀😀\"/>  <CheckBox/>");
        var mc = XamlSourceMap.Build(crlf);
        SpanStartsAt("CRLF: Rectangle span exact", mc, crlf, "0.0.3.1.0", "<Rectangle"); // CheckBox inserted below shifts siblings
        SpanStartsAt("tabs: Button span exact", mc, crlf, "0.0.0", "<Button");
        SpanStartsAt("emoji earlier on the line: CheckBox span exact", mc, crlf, "0.0.1", "<CheckBox");

        // TX5/TX11: a lone CR (old Mac) and mixed line endings are each one line break, like the parser and VS count them.
        var lonecr = text.Replace("\n", "\r");
        var mcr = XamlSourceMap.Build(lonecr);
        SpanStartsAt("lone CR: Rectangle span exact", mcr, lonecr, "0.0.2.1.0", "<Rectangle");
        SpanStartsAt("lone CR: Button span exact", mcr, lonecr, "0.0.0", "<Button");
        Eq("lone CR: caret on the Button maps to it", "0.0.0", mcr?.PathForOffset(lonecr.IndexOf("<Button", StringComparison.Ordinal) + 3));
        int nl = 0;
        var mixed = System.Text.RegularExpressions.Regex.Replace(text, "\n", _ => (nl++ % 3) switch { 0 => "\r\n", 1 => "\r", _ => "\n" });
        var mm = XamlSourceMap.Build(mixed);
        SpanStartsAt("mixed CRLF/CR/LF: Rectangle span exact", mm, mixed, "0.0.2.1.0", "<Rectangle");

        // BB TX3: thousands of nesting levels must not overflow devenv's 1 MB UI-thread stack.
        var deep = new System.Text.StringBuilder("<Page " + Pns + ">");
        for (int i = 0; i < 10000; i++) deep.Append("<Border>");
        for (int i = 0; i < 10000; i++) deep.Append("</Border>");
        deep.Append("</Page>");
        var deepText = deep.ToString();
        XamlSourceMap? deepMap = null;
        var deepThread = new System.Threading.Thread(() => deepMap = XamlSourceMap.Build(deepText), 1024 * 1024);
        deepThread.Start();
        deepThread.Join();
        var innermost = deepText.IndexOf("</Border>", StringComparison.Ordinal) - 1;
        var deepPath = deepMap?.PathForOffset(innermost);
        Check("10000-level nesting builds on a 1 MB stack; caret maps to the deepest mapped ancestor",
            deepPath != null && deepPath.Split('.').Length == XamlSourceMap.MaxMappedDepth + 1);

        // TX3: a nested <Flyout><Flyout.Flyout> chain is flattened (Flyout content joins the owner's children); that
        // flattening recursed through nested iterators and overflowed the 1 MB stack at ~10k levels.
        const int flyoutDepth = 10000;
        var fly = new System.Text.StringBuilder("<Page " + Pns + "><Button><Button.Flyout><Flyout>");
        for (int i = 0; i < flyoutDepth; i++) fly.Append("<Flyout.Flyout><Flyout>");
        fly.Append("<TextBlock/>");
        for (int i = 0; i < flyoutDepth; i++) fly.Append("</Flyout></Flyout.Flyout>");
        fly.Append("</Flyout></Button.Flyout></Button></Page>");
        var flyText = fly.ToString();
        XamlSourceMap? flyMap = null;
        Exception? flyError = null;
        var flyThread = new System.Threading.Thread(() =>
        {
            try { flyMap = XamlSourceMap.Build(flyText); }
            catch (Exception ex) { flyError = ex; }
        }, 1024 * 1024);
        flyThread.Start();
        flyThread.Join();
        Check("10000-level Flyout chain builds on a 1 MB stack", flyMap != null && flyError == null, flyError?.Message);
        Eq("Flyout chain: TextBlock flattened into the Button", "0.0.0",
            flyMap?.PathForOffset(flyText.IndexOf("<TextBlock", StringComparison.Ordinal) + 2));

        // TX3: a stale build is abandoned when its token is cancelled.
        using (var cancelled = new System.Threading.CancellationTokenSource())
        {
            cancelled.Cancel();
            var threw = false;
            try { XamlSourceMap.Build(deepText, null, cancelled.Token); }
            catch (OperationCanceledException) { threw = true; }
            Check("Build honours a cancelled token", threw);
        }

        // Custom content property (bug D1): only the reported property is walked; CommandBar.Content is not.
        var cb =
            "<Page " + Pns + "><CommandBar>" +
            "<CommandBar.Content><TextBlock/></CommandBar.Content>" +
            "<CommandBar.PrimaryCommands><AppBarButton/><AppBarSeparator/></CommandBar.PrimaryCommands>" +
            "</CommandBar></Page>";
        Eq("custom content prop: only the reported property walked", "0=Page, 0.0=CommandBar, 0.0.0=AppBarButton, 0.0.1=AppBarSeparator",
            Names(XamlSourceMap.Build(cb, new Dictionary<string, string> { ["CommandBar"] = "PrimaryCommands" })));
        Eq("no content map: standard Content walked", "0=Page, 0.0=CommandBar, 0.0.0=TextBlock",
            Names(XamlSourceMap.Build(cb)));

        // BB-021: non-content slots come after content children, in the fixed ExtraChildProps order (not document
        // order); a Flyout is flattened into its owner. Mirrors PreviewSurface.AuthoredChildren.
        var extras =
            "<Page " + Pns + "><StackPanel>" +
            "<CommandBar><CommandBar.SecondaryCommands><AppBarToggleButton/></CommandBar.SecondaryCommands>" +
            "<AppBarButton/></CommandBar>" +
            "<InfoBar><InfoBar.ActionButton><HyperlinkButton/></InfoBar.ActionButton><TextBox/></InfoBar>" +
            "<NavigationView><NavigationView.FooterMenuItems><NavigationViewItem/></NavigationView.FooterMenuItems>" +
            "<NavigationView.MenuItems><NavigationViewItem/><NavigationViewItem/></NavigationView.MenuItems><Frame/></NavigationView>" +
            "<Button><Button.Flyout><Flyout><StackPanel/></Flyout></Button.Flyout></Button>" +
            "<Button><Button.Flyout><MenuFlyout><MenuFlyoutItem/><MenuFlyoutSeparator/></MenuFlyout></Button.Flyout></Button>" +
            "</StackPanel></Page>";
        Eq("extra child props: secondary commands, menu items, action button, flyouts",
            "0=Page, 0.0=StackPanel, 0.0.0=CommandBar, 0.0.0.0=AppBarButton, 0.0.0.1=AppBarToggleButton, " +
            "0.0.1=InfoBar, 0.0.1.0=TextBox, 0.0.1.1=HyperlinkButton, " +
            "0.0.2=NavigationView, 0.0.2.0=Frame, 0.0.2.1=NavigationViewItem, 0.0.2.2=NavigationViewItem, 0.0.2.3=NavigationViewItem, " +
            "0.0.3=Button, 0.0.3.0=StackPanel, 0.0.4=Button, 0.0.4.0=MenuFlyoutItem, 0.0.4.1=MenuFlyoutSeparator",
            Names(XamlSourceMap.Build(extras, new Dictionary<string, string> { ["CommandBar"] = "PrimaryCommands" })));

        // ItemTemplate unwraps inline <DataTemplate> so items inside ItemsRepeater/ListView/GridView map
        // to their authored template elements; non-DataTemplate values (e.g. DataTemplateSelector) are skipped.
        // WinUI's ItemsRepeater declares [ContentProperty(Name = "ItemTemplate")], so verify BOTH with and
        // without ContentProps["ItemsRepeater"] = "ItemTemplate", plus direct <DataTemplate> child shorthand.
        var repeater =
            "<Page " + Pns + " xmlns:c=\"using:Hangar.Controls\"><StackPanel>" +
            "<ItemsRepeater>" +
            "<ItemsRepeater.Layout><UniformGridLayout/></ItemsRepeater.Layout>" +
            "<ItemsRepeater.ItemTemplate><DataTemplate><Button><c:FleetTile/></Button></DataTemplate></ItemsRepeater.ItemTemplate>" +
            "</ItemsRepeater>" +
            "<ItemsRepeater><DataTemplate><Border><TextBlock/></Border></DataTemplate></ItemsRepeater>" +
            "<ListView><ListView.ItemTemplate><DataTemplate><StackPanel><TextBlock/></StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
            "<ListView><ListView.ItemTemplate><c:MyTemplateSelector/></ListView.ItemTemplate></ListView>" +
            "</StackPanel></Page>";
        const string expectedRepeater =
            "0=Page, 0.0=StackPanel, 0.0.0=ItemsRepeater, 0.0.0.0=Button, 0.0.0.0.0=FleetTile, " +
            "0.0.1=ItemsRepeater, 0.0.1.0=Border, 0.0.1.0.0=TextBlock, " +
            "0.0.2=ListView, 0.0.2.0=StackPanel, 0.0.2.0.0=TextBlock, 0.0.3=ListView";
        Eq("ItemTemplate unwraps inline DataTemplate and skips non-DataTemplate",
            expectedRepeater,
            Names(XamlSourceMap.Build(repeater)));
        Eq("ItemTemplate unwraps inline DataTemplate when ItemsRepeater reports ContentProperty=ItemTemplate",
            expectedRepeater,
            Names(XamlSourceMap.Build(repeater, new Dictionary<string, string> { ["ItemsRepeater"] = "ItemTemplate" })));

        // A custom control in a user namespace sharing a text-element name is NOT skipped.
        var custom = "<Page " + Pns + " xmlns:my=\"using:My\"><StackPanel><my:Run/><Run/><Button/></StackPanel></Page>";
        Eq("custom element named Run is kept", "0=Page, 0.0=StackPanel, 0.0.0=Run, 0.0.1=Button", Names(XamlSourceMap.Build(custom)));

        // clr-namespace:System with an assembly qualifier is still a System primitive.
        var clr = "<Page " + Pns + " xmlns:s=\"clr-namespace:System;assembly=mscorlib\"><StackPanel><s:String>x</s:String><Button/></StackPanel></Page>";
        Eq("clr-namespace:System primitive skipped", "0=Page, 0.0=StackPanel, 0.0.0=Button", Names(XamlSourceMap.Build(clr)));

        var single = "<Grid " + Pns + "/>";
        var ms = XamlSourceMap.Build(single);
        Check("self-closing root maps to path 0 spanning the text",
            ms != null && ms.TryGetSpan("0", out var s0, out var e0) && s0 == 0 && e0 == single.Length && ms.Elements.Count == 1);
    }
}

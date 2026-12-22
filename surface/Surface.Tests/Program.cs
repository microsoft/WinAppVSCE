using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Surface
{
    /// <summary>Test stand-in for the Surface's App.Log (SampleListFiller logs through it).</summary>
    internal static class App
    {
        public static void Log(string message)
        {
        }
    }
}

namespace Surface.Tests.Fixtures
{
    // Custom roots: XamlReader.Load can't construct any non-framework root, so Rule 1b rebases them.
    public class CustomPage : Page
    {
        public string? PageOnlyProp { get; set; }
    }

    public abstract class AbstractPage : Page
    {
    }

    public class CustomUserControl : UserControl
    {
    }

    // A resolvable custom control: its "Closed" is a PROPERTY (kept), its "Pinged" is an EVENT (stripped).
    public class Widget : Control
    {
        public string? Closed { get; set; }

        public event EventHandler? Pinged;

        internal void Raise() => Pinged?.Invoke(this, EventArgs.Empty);
    }

    // SampleObjects fixtures: app-style models built by reflection.
    public enum AssetState { Healthy, Attention, Blocked }

    public class Asset
    {
        public string Code { get; init; } = string.Empty;
        public int Uses { get; init; }
        public string Tier { get; init; } = "Standard";
        public AssetState State { get; set; }
        public DateTime LastSeen { get; set; }
        public Part? Part { get; set; }
        public List<string> Notes { get; set; } = null!;
        public System.Collections.ObjectModel.ObservableCollection<Part> Spares { get; } = new();
        public bool IsHero => Code == "X";
    }

    public class Part
    {
        public Part(string serial, double hours) { Serial = serial; Hours = hours; }
        public string Serial { get; }
        public double Hours { get; }
    }

    public class Exploding
    {
        public Exploding() => throw new InvalidOperationException("boom");
    }

    public class Card
    {
        public List<string> Lines { get; set; } = new();
    }

    public record Ticket(string Title, int Count, bool Done, byte Id);

    public class Member
    {
        public string Name { get; set; } = "";
    }

    /// <summary>A group that is its own item list, like <c>class Grouping : List&lt;Person&gt;</c>.</summary>
    public class MemberGroup : List<Member>
    {
        public string Key { get; set; } = "";
    }

    /// <summary>A group whose items sit under an ItemsPath property.</summary>
    public class Team
    {
        public string Key { get; set; } = "";
        public List<Member> Members { get; set; } = new();
    }

    public class SeriesFilledChart
    {
        public List<double> Series { get; } = new() { 1, 2, 3 };
        public List<double> ItemsSource { get; set; } = new();
    }

    public class EmptyChart
    {
        public List<double>? Series { get; set; }
        public double[] Values { get; set; } = Array.Empty<double>();
    }

    public class NotAChart
    {
        public string Title { get; set; } = "";
    }
}

namespace Surface.Tests
{
    /// <summary>
    /// Rule-by-rule tests for <see cref="XamlCleaner"/>. Each check feeds a small XAML document through
    /// <c>Clean</c> and asserts on the re-parsed output. Prints PASS/FAIL per check and a
    /// "===== CLEANER: N passed, M failed =====" summary; exit code 0 only when every check passes.
    /// </summary>
    internal static partial class Program
    {
        private const string PresNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        private const string XNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly XNamespace Pres = PresNs;
        private static readonly XNamespace X = XNs;

        private const string Ns =
            "xmlns=\"" + PresNs + "\" xmlns:x=\"" + XNs + "\" " +
            "xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" " +
            "xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" mc:Ignorable=\"d\" " +
            "xmlns:f=\"using:Surface.Tests.Fixtures\" xmlns:good=\"using:Good\" xmlns:bad=\"using:Bad\"";

        private static int s_pass;
        private static int s_fail;
        private static readonly List<string> s_failures = new();

        private static int Main()
        {
            Run("Robustness", Robustness);
            Run("R1 x:Class", Rule1);
            Run("R1b root rebase", Rule1b);
            Run("R2 x:Bind", Rule2);
            Run("R2 sample data", Rule2SampleData);
            Run("R2 sample data (source-typed)", SampleDataTyped);
            Run("R2 sample data (code-behind is add-only)", SampleDataCodeBehindAddOnly);
            Run("R2 sample data (list rows from source initializers)", SampleDataSourceInitializers);
            Run("R2 sample data (image slots)", SampleDataImages);
            Run("R2 sample data (TreeView nodes from code)", SampleDataTreeNodes);
            Run("R2 sample data (icon glyphs)", SampleDataGlyphs);
            Run("R2 sample data (typed objects)", SampleDataObjects);
            Run("R2 sample data (charts)", SampleDataCharts);
            Run("R2 sample data (initial state, functions, list forms)", SampleDataStates);
            Run("R2 sample data (grouped lists, type model, chart helpers)", SampleDataGroupsAndModel);
            Run("R2 TryParseBind/BindPathLabel", BindParsing);
            Run("R3 x: directives", Rule3);
            Run("R4 events", Rule4);
            Run("R5 design namespaces", Rule5);
            Run("R6 resources", Rule6);
            Run("R7 unmapped custom types", Rule7);
            Run("R1c page ResourceDictionary sources", Rule1cDictionaries);
            Run("R7 WinUI types newer than the host", Rule7NewerFrameworkTypes);
            Run("R7 known WinUI type list (typos stay errors)", KnownWinUiTypeList);
            Run("R7a/b/c attached, extensions, converters", Rule7abc);
            Run("BB-018 unresolvable converters / CustomResource", Bb018UnresolvedConverters);
            Run("BB-023 page-scope {Binding} samples", Bb023ClassicBindingSamples);
            Run("P2 sample-data values", P2SampleValues);
            Run("Round 2 sample-data fixes (SD1-SD4, SD11)", Round2Samples);
            Run("BB-043 duplicate / invalid x:Name", Bb043NameIssues);
            Run("BB-051 WebView2 placeholder", Bb051WebViewPlaceholder);
            Run("DTD grammar", DtdGrammar);
            Run("DTD source paths + file prep", DtdPaths);
            Run("XAML error text", ErrorText);
            Run("XAML error positions map to the user's file", ErrorPositionMapping);
            Run("Zoom anchoring", ZoomAnchoring);
            Run("IDE shortcuts forwarded from the preview", KeyForwarding);
            Run("Window root previewed as a UserControl", WindowRoot);
            Run("P3Cleaner", P3Cleaner);
            Run("P3TextMapping", P3TextMapping);
            Run("Round 2 render fixes (TX1, LV1, SF8)", Round2Render);

            foreach (var f in s_failures)
            {
                Console.WriteLine("  FAILED: " + f);
            }
            Console.WriteLine($"===== CLEANER: {s_pass} passed, {s_fail} failed =====");
            return s_fail == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------ harness

        private static void P3Cleaner()
        {
            // TX7: resw names match case-insensitively; inline text suppresses only the property it sets.
            var strings = new Dictionary<string, string>
            {
                ["title.text"] = "Localized title",
                ["Inline.Text"] = "ignored",
                ["Inline.Tag"] = "inline tag",
                ["Go.Content"] = "ignored",
                ["Go.Tag"] = "button tag",
            };
            var u = XDocument.Parse(XamlCleaner.Clean(Doc(
                "<StackPanel><TextBlock x:Name=\"T\" x:Uid=\"Title\" Text=\"Design\" />" +
                "<TextBlock x:Name=\"I\" x:Uid=\"Inline\">inline</TextBlock><Button x:Name=\"B\" x:Uid=\"Go\">Go</Button></StackPanel>"),
                uidStrings: f => f == "Resources" ? strings : null)).Root!;
            Eq("TX7 x:Uid key matched case-insensitively", "Localized title", Attr(Named(u, "T"), "Text"));
            Check("TX7 inline text still suppresses Text", Attr(Named(u, "I"), "Text") is null);
            Eq("TX7 inline text doesn't block other x:Uid properties", "inline tag", Attr(Named(u, "I"), "Tag"));
            Check("TX7 inline content suppresses Content", Attr(Named(u, "B"), "Content") is null);
            Eq("TX7 inline content doesn't block Tag", "button tag", Attr(Named(u, "B"), "Tag"));
            var resw = Path.Combine(Path.GetTempPath(), "p3-" + Guid.NewGuid().ToString("N") + ".resw");
            File.WriteAllText(resw, "<root><data name=\"Title.Text\"><value>Hi</value></data></root>");
            try
            {
                Eq("TX7 resw lookup is case-insensitive", "Hi", UidStrings.ReadResw(resw).TryGetValue("title.TEXT", out var v) ? v : null);
            }
            finally
            {
                File.Delete(resw);
            }

            // TX8: a quoted key resolves like the unquoted one.
            var missing = new SortedSet<string>(StringComparer.Ordinal);
            var q = CleanRoot(Doc(
                "<Page.Resources><SolidColorBrush x:Key=\"My Brush\" Color=\"Red\" /></Page.Resources>" +
                "<StackPanel><Border x:Name=\"P\" Background=\"{StaticResource 'My Brush'}\" />" +
                "<Border x:Name=\"K\" Background=\"{ThemeResource ResourceKey='My Brush'}\" />" +
                "<Border x:Name=\"M\" Background=\"{StaticResource 'Nope'}\" /></StackPanel>"), _ => false, missing: missing);
            Eq("TX8 quoted positional key kept", "{StaticResource 'My Brush'}", Attr(Named(q, "P"), "Background"));
            Eq("TX8 quoted ResourceKey= kept", "{ThemeResource ResourceKey='My Brush'}", Attr(Named(q, "K"), "Background"));
            Check("TX8 quoted missing key still dropped and reported unquoted",
                Attr(Named(q, "M"), "Background") is null && missing.SetEquals(new[] { "Nope" }), string.Join(",", missing));

            // TX9: x:Name resource entries in a merged dictionary count as keys.
            var root = Path.Combine(Path.GetTempPath(), "p3dict-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "Themes"));
                File.WriteAllText(Path.Combine(root, "App.csproj"), "<Project />");
                var page = Path.Combine(root, "P.xaml");
                File.WriteAllText(page, "<Page />");
                File.WriteAllText(Path.Combine(root, "Themes", "Named.xaml"),
                    $"<ResourceDictionary {Ns}><SolidColorBrush x:Name=\"NamedBrush\" Color=\"Red\" /></ResourceDictionary>");
                var names = new SortedSet<string>(StringComparer.Ordinal);
                var n = XDocument.Parse(XamlCleaner.Clean(Doc(
                    "<Page.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>" +
                    "<ResourceDictionary Source=\"Themes/Named.xaml\" />" +
                    "</ResourceDictionary.MergedDictionaries></ResourceDictionary></Page.Resources>" +
                    "<Border x:Name=\"B\" Background=\"{StaticResource NamedBrush}\" />"),
                    _ => false, missingResourceKeys: names, resolveDictionarySource: PageDictionaries.For(page)!.Resolve)).Root!;
                Eq("TX9 x:Name dictionary entry resolves", "{StaticResource NamedBrush}", Attr(Named(n, "B"), "Background"));
                Check("TX9 x:Name key not reported missing", names.Count == 0, string.Join(",", names));
            }
            finally
            {
                Directory.Delete(root, true);
            }

            // TX14: a nested-extension converter key is stripped with balanced braces.
            var c = CleanRoot(Doc(
                "<StackPanel><TextBlock x:Name=\"E\" Text=\"{Binding X, Converter={StaticResource {x:Null}}}\" />" +
                "<TextBlock x:Name=\"F\" Text=\"{Binding X, Converter={StaticResource {x:Null}}, Mode=OneWay}\" /></StackPanel>"), _ => false);
            Eq("TX14 trailing nested converter stripped", "{Binding X}", Attr(Named(c, "E"), "Text"));
            Eq("TX14 middle nested converter stripped", "{Binding X, Mode=OneWay}",
                System.Text.RegularExpressions.Regex.Replace(Attr(Named(c, "F"), "Text") ?? "", @"\s+", " "));

            // LV1: very deep trees get a depth hint.
            var deep = Doc(string.Concat(Enumerable.Repeat("<Border>", 400)) + string.Concat(Enumerable.Repeat("</Border>", 400)));
            Eq("LV1 max depth counted", "401", XamlErrorText.MaxElementDepth(deep).ToString());
            var hinted = XamlErrorText.WithDepthHint("E_UNKNOWN_ERROR", deep, "COMException: E_UNKNOWN_ERROR [Line: 1 Position: 4000]");
            Check("LV1 deep tree gets nesting hint", hinted.Contains("nested 401 levels deep", StringComparison.Ordinal) &&
                hinted.Contains("Reduce nesting", StringComparison.Ordinal) && hinted.Contains("E_UNKNOWN_ERROR", StringComparison.Ordinal), hinted);
            Eq("LV1 shallow tree unchanged", "boom", XamlErrorText.WithDepthHint("boom", Doc("<Border />"), null));
            Eq("LV1 malformed XML unchanged", "boom", XamlErrorText.WithDepthHint("boom", "<Page><Border></Page>", null));

            // LV2: the selection chip stays inside the viewport.
            Eq("LV2 right edge clamped", "(740, 28)", ZoomMath.ChipPosition(780, 50, 60, 20, 800, 600).ToString());
            Eq("LV2 no room above -> inside", "(10, 7)", ZoomMath.ChipPosition(10, 5, 60, 20, 800, 600).ToString());
            Eq("LV2 bottom clamped", "(0, 580)", ZoomMath.ChipPosition(-30, 700, 60, 20, 800, 600).ToString());
            Eq("LV2 unknown viewport unclamped", "(780, 28)", ZoomMath.ChipPosition(780, 50, 60, 20, 0, 0).ToString());

            // Selection chrome layout guard: suppresses sub-pixel churn, reflows when bounds or viewport shift.
            Check("SameChromeLayout sub-pixel match", ZoomMath.SameChromeLayout(10, 20, 100, 40, 800, 600, 10.1, 20.2, 100, 40, 800, 600));
            Check("SameChromeLayout detects vertical shift (banner show/dismiss)", !ZoomMath.SameChromeLayout(10, 20, 100, 40, 800, 600, 10, 38, 100, 40, 800, 600));
            Check("SameChromeLayout detects viewport height change", !ZoomMath.SameChromeLayout(10, 20, 100, 40, 800, 600, 10, 20, 100, 40, 800, 566));
            Check("SameChromeLayout NaN forces reflow", !ZoomMath.SameChromeLayout(double.NaN, 20, 100, 40, 800, 600, 10, 20, 100, 40, 800, 600));

            // Selection chip & canvas dimension formatting + custom zoom parsing + Fit selection.
            Eq("FormatDimensions rounds whole DIP", "320\u00d748", ZoomMath.FormatDimensions(319.6, 48.2));
            Eq("FormatDimensions zero -> empty", "", ZoomMath.FormatDimensions(0, 48));
            Eq("FormatDimensions NaN -> empty", "", ZoomMath.FormatDimensions(double.NaN, 48));

            Check("TryParseZoomPercent plain number", ZoomMath.TryParseZoomPercent("125", 0.1, 8.0, out double z1) && Math.Abs(z1 - 1.25) < 0.001);
            Check("TryParseZoomPercent with % and spaces", ZoomMath.TryParseZoomPercent(" 75 % ", 0.1, 8.0, out double z2) && Math.Abs(z2 - 0.75) < 0.001);
            Check("TryParseZoomPercent clamps high", ZoomMath.TryParseZoomPercent("1500%", 0.1, 8.0, out double z3) && Math.Abs(z3 - 8.0) < 0.001);
            Check("TryParseZoomPercent clamps low", ZoomMath.TryParseZoomPercent("2", 0.1, 8.0, out double z4) && Math.Abs(z4 - 0.1) < 0.001);
            Check("TryParseZoomPercent rejects invalid", !ZoomMath.TryParseZoomPercent("abc", 0.1, 8.0, out _));
            Check("TryParseZoomPercent rejects non-positive", !ZoomMath.TryParseZoomPercent("0", 0.1, 8.0, out _));

            Check("TryParseCanvasDimension plain", ZoomMath.TryParseCanvasDimension("1280", out double d1) && d1 == 1280);
            Check("TryParseCanvasDimension clamps low", ZoomMath.TryParseCanvasDimension("20", out double d2) && d2 == 100);
            Check("TryParseCanvasDimension clamps high", ZoomMath.TryParseCanvasDimension("9999", out double d3) && d3 == 4096);
            Check("TryParseCanvasDimension rejects invalid", !ZoomMath.TryParseCanvasDimension("abc", out _));
            Check("TryParseCanvasDimension rejects non-positive", !ZoomMath.TryParseCanvasDimension("-50", out _));

            var fitSel = ZoomMath.FitRectView(400, 200, 200, 100, 800, 600, 1280, 800, 0.1, 8.0);
            Check("FitRectView zooms element to ~80% of viewport", Math.Abs(fitSel.Zoom - 3.2) < 0.01);
            Check("FitRectView centers element horizontally", Math.Abs(fitSel.OffsetX - (500 * 3.2 - 400)) < 1.0);
            Check("FitRectView centers element vertically", Math.Abs(fitSel.OffsetY - (250 * 3.2 - 300)) < 1.0);

            // SF6: an unreadable PDB means no symbols, not a failed load.
            var pdb = Path.Combine(Path.GetTempPath(), "p3-" + Guid.NewGuid().ToString("N") + ".pdb");
            File.WriteAllBytes(pdb, new byte[] { 1, 2, 3 });
            try
            {
                using (var readable = UserAssemblyLoader.ReadSymbols(pdb))
                {
                    Check("SF6 readable PDB loaded", readable?.Length == 3);
                }
                using (new FileStream(pdb, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Check("SF6 locked PDB -> no symbols", UserAssemblyLoader.ReadSymbols(pdb) is null);
                }
                Check("SF6 missing PDB -> no symbols", UserAssemblyLoader.ReadSymbols(pdb + ".nope") is null);
            }
            finally
            {
                File.Delete(pdb);
            }

            // SF2: a user assembly named like a host assembly (here: this test exe) still exposes the user's types.
            var hostName = typeof(UserAssemblyLoader).Assembly.GetName().Name!;
            var userDir = Path.Combine(Path.GetTempPath(), "sf2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(userDir);
            var userDll = Path.Combine(userDir, hostName + ".dll");
            try
            {
                var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(hostName,
                    new[] { Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("namespace UserApp { public class MainPage { } }") },
                    new[] { Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
                    new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
                Microsoft.CodeAnalysis.Emit.EmitResult emitted;
                using (var dllStream = File.Create(userDll))
                {
                    emitted = compilation.Emit(dllStream);
                }
                Check("SF2 fixture compiled", emitted.Success, string.Join("; ", emitted.Diagnostics));
                var primary = UserAssemblyLoader.LoadPrimary(userDll);
                Check("SF2 primary is not the host's same-named assembly", !ReferenceEquals(primary, typeof(UserAssemblyLoader).Assembly));
                Check("SF2 primary exposes the user's types", primary.GetType("UserApp.MainPage") != null,
                    string.Join(", ", primary.GetExportedTypes().Select(t => t.FullName)));
                Check("SF2 dependencies still unify with the host", ReferenceEquals(UserAssemblyLoader.Load(userDll), typeof(UserAssemblyLoader).Assembly));
            }
            finally
            {
                try { Directory.Delete(userDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static void KeyForwarding()
        {
            Check("Ctrl+S forwarded", KeyboardForwarder.ShouldForward('S', ctrl: true, alt: false));
            Check("Ctrl+Shift+B forwarded", KeyboardForwarder.ShouldForward('B', ctrl: true, alt: false));
            Check("Alt+F forwarded", KeyboardForwarder.ShouldForward('F', ctrl: false, alt: true));
            Check("F5 forwarded", KeyboardForwarder.ShouldForward(0x74, ctrl: false, alt: false));
            Check("Esc forwarded", KeyboardForwarder.ShouldForward(0x1B, ctrl: false, alt: false));
            Check("plain typing stays", !KeyboardForwarder.ShouldForward('S', ctrl: false, alt: false));
            Check("Tab stays", !KeyboardForwarder.ShouldForward(0x09, ctrl: false, alt: false));
            Check("Ctrl+C stays (TextBox copy)", !KeyboardForwarder.ShouldForward('C', ctrl: true, alt: false));
            Check("Ctrl+Left stays (word caret)", !KeyboardForwarder.ShouldForward(0x25, ctrl: true, alt: false));
            Check("AltGr (Ctrl+Alt) stays", !KeyboardForwarder.ShouldForward('Q', ctrl: true, alt: true));
            Check("Alt+Tab stays", !KeyboardForwarder.ShouldForward(0x09, ctrl: false, alt: true));
            Check("lone Ctrl stays", !KeyboardForwarder.ShouldForward(0x11, ctrl: true, alt: false));
        }

        private static void ZoomAnchoring()
        {
            // 400px page in an 800px viewport at 50%: board is 200px, centred with 300px padding, offset 0.
            // Zooming in to 400% about the viewport centre must keep the page centre under it (not jump past it).
            double off = ZoomMath.AnchoredOffset(0, 800, 400, 0.5, 4.0, 400);
            Check("zoom in from centred: page centre stays at the anchor", Math.Abs(off - (200 * 4.0 - 400)) < 0.001, off.ToString());

            // Old code computed (0 + 400) / 0.5 * 4 - 400 = 2800 -> past the 800px max extent; must clamp in range.
            Check("zoom in from centred: offset within the scrollable range", off >= 0 && off <= 400 * 4.0 - 800, off.ToString());

            // Board smaller than the viewport after the zoom: it is centred, offset is 0.
            Check("zoom out to smaller-than-viewport: offset 0", ZoomMath.AnchoredOffset(500, 800, 400, 4.0, 1.0, 400) == 0);

            // Large board, anchor at a content point: the point stays under the anchor.
            double o2 = ZoomMath.AnchoredOffset(100, 800, 1000, 1.0, 2.0, 200);
            Check("large board: content under the anchor is preserved", Math.Abs(((o2 + 200) / 2.0) - 300) < 0.001, o2.ToString());

            // Reset (top-left anchor) from a centred small board: page starts at the left edge.
            Check("reset at top-left: offset 0", ZoomMath.AnchoredOffset(0, 800, 1000, 0.5, 1.0, 0) == 0);

            // Anchor in the padding pins the nearest page edge rather than producing a negative content point.
            double o3 = ZoomMath.AnchoredOffset(0, 800, 400, 0.5, 4.0, 0);
            Check("anchor in padding: clamps to the page edge", o3 == 0, o3.ToString());

            Check("degenerate viewport: 0", ZoomMath.AnchoredOffset(10, 0, 400, 1, 2, 0) == 0);
        }

        private static void ErrorText()
        {
            const string Opaque = "XamlParseException: " + XamlErrorText.OpaqueWinUiText;
            Check("opaque: placeholder + type name", XamlErrorText.IsOpaque(Opaque));
            Check("opaque: with position suffix and chain", XamlErrorText.IsOpaque(Opaque + " [Line: 3 Position: 13] -> COMException: " + XamlErrorText.OpaqueWinUiText));
            Check("opaque: empty", XamlErrorText.IsOpaque(""));
            // BB-061: WinUI's layout-cycle error, as an empty COMException or wrapped.
            Check("layout cycle: HResult 0x88000FA8", XamlErrorText.IsLayoutCycle(new System.Runtime.InteropServices.COMException("", unchecked((int)0x88000FA8))));
            Check("layout cycle: wrapped inner", XamlErrorText.IsLayoutCycle(new InvalidOperationException("x", new System.Runtime.InteropServices.COMException("Layout cycle detected.", -1))));
            Check("layout cycle: other COM error", !XamlErrorText.IsLayoutCycle(new System.Runtime.InteropServices.COMException("ClassFactory cannot supply requested class", unchecked((int)0x80040111))));
            const string ChartsPage = "<Page xmlns:charts=\"using:Microsoft.UI.Xaml.Controls.Charts\"><charts:Chart /></Page>";
            const string MissingChartsKey = "XamlParseException: Cannot find a Resource with the Name/Key ChartsControlBackgroundBrush [Line: 1 Position: 70]";
            var hint = XamlErrorText.ChartsHint(MissingChartsKey, ChartsPage, chartsResourcesLoaded: false);
            Check("charts hint: names the missing key and the fix", hint is not null && hint.Contains("ChartsControlBackgroundBrush") && hint.Contains("XamlChartsResources"), hint);
            Check("charts hint: opaque failure on a charts page", XamlErrorText.ChartsHint(Opaque, ChartsPage, false)?.Contains("XamlChartsResources") == true);
            Check("charts hint: none when styles loaded", XamlErrorText.ChartsHint(MissingChartsKey, ChartsPage, true) is null);
            Check("charts hint: none without charts", XamlErrorText.ChartsHint(MissingChartsKey, "<Page><Grid /></Page>", false) is null);
            Check("charts hint: none for an unrelated real error", XamlErrorText.ChartsHint("XamlParseException: The property 'Foo' was not found in type 'Chart'.", ChartsPage, false) is null);
            Check("not opaque: real WinUI text kept", !XamlErrorText.IsOpaque("XamlParseException: Cannot find a Resource with the Name/Key Foo [Line: 2 Position: 4]"));
            Check("opaque: bare wfc code (as WinUI really reports)", XamlErrorText.IsOpaque(Opaque + "\r\n\r\nwfc: element type match [Line: 5 Position: 5]"));
            Eq("informative: real text extracted from the WinUI shape", "The property 'NotAProperty' was not found in type 'Button'.",
                XamlErrorText.Informative(Opaque + "\r\n\r\nThe property 'NotAProperty' was not found in type 'Button'. [Line: 3 Position: 13]"));

            var unclosed = "<Page>\n  <StackPanel>\n    <TextBlock Text=\"a\"/>\n    <Border>\n  </StackPanel>\n</Page>";
            var (m, l, c) = XamlErrorText.Describe(unclosed, 5, 5);
            Check("malformed XML: uses the XML parser's message", m.StartsWith("XML error: ", StringComparison.Ordinal) && m.Contains("Border") && m.Contains("StackPanel"), m);
            Check("malformed XML: no duplicate position suffix", !m.Contains("Line 5, position"), m);
            Check("malformed XML: position kept", l == 5 && c == 5, $"{l},{c}");
            Check("MalformedXml: null for well-formed", XamlErrorText.MalformedXml("<Page>\n<Grid/>\n</Page>") is null);
            const string StaleKey = Opaque + "\r\n\r\nCannot find a Resource with the Name/Key NoSuchBrushKey [Line: 3 Position: 13]";
            Check("stale: key absent from the document -> not informative",
                XamlErrorText.Informative(StaleKey, "<Page>\n<Button Width=\"wide\"/>\n</Page>") is null);
            Check("current: key present in the document -> kept",
                XamlErrorText.Informative(StaleKey, "<Page>\n<Border Background=\"{StaticResource NoSuchBrushKey}\"/>\n</Page>") is not null);
            const string StaleProp = Opaque + "\r\n\r\nThe property 'NotAProperty' was not found in type 'Microsoft.UI.Xaml.Controls.Button'. [Line: 3 Position: 13]";
            Check("current: quoted names (short type name) present -> kept",
                XamlErrorText.Informative(StaleProp, "<Page>\n<Button NotAProperty=\"1\"/>\n</Page>") is not null);
            Check("stale: quoted property absent -> not informative",
                XamlErrorText.Informative(StaleProp, "<Page>\n<Button Width=\"wide\"/>\n</Page>") is null);
            Check("MalformedXml: message and position", XamlErrorText.MalformedXml(unclosed) is var (mm, ml, _)
                && mm.StartsWith("XML error: ", StringComparison.Ordinal) && ml == 5, $"{XamlErrorText.MalformedXml(unclosed)}");

            var badValue = "<Page>\n  <StackPanel>\n    <Button Width=\"wide\" Content=\"x\"/>\n  </StackPanel>\n</Page>";
            (m, l, c) = XamlErrorText.Describe(badValue, 3, 13);
            Eq("bad value: names attribute, value and element", "WinUI couldn't set Width=\"wide\" on <Button>. Check the property name and value.", m);
            Check("bad value: position unchanged", l == 3 && c == 13, $"{l},{c}");

            var attached = "<Page>\n  <Grid>\n    <Button Grid.Row='x'/>\n  </Grid>\n</Page>";
            Eq("attached property, single quotes", "WinUI couldn't set Grid.Row=\"x\" on <Button>. Check the property name and value.",
                XamlErrorText.Describe(attached, 3, 13).Message);

            var crlf = badValue.Replace("\n", "\r\n");
            Eq("CRLF line endings", "WinUI couldn't set Width=\"wide\" on <Button>. Check the property name and value.",
                XamlErrorText.Describe(crlf, 3, 13).Message);

            var unknownEl = "<Page>\n  <StackPanel>\n    <Buton/>\n  </StackPanel>\n</Page>";
            Eq("unknown element at the name", "WinUI couldn't create <Buton>. Check the element name and that its namespace is mapped.",
                XamlErrorText.Describe(unknownEl, 3, 6).Message);
            Eq("unknown element at the '<'", "WinUI couldn't create <Buton>. Check the element name and that its namespace is mapped.",
                XamlErrorText.Describe(unknownEl, 3, 5).Message);
            Eq("prefixed element", "WinUI couldn't create <local:Thing>. Check the element name and that its namespace is mapped.",
                XamlErrorText.Describe("<Page xmlns:local=\"using:App\">\n<local:Thing/>\n</Page>", 2, 2).Message);
            Check("undeclared prefix is an XML error", XamlErrorText.Describe("<Page>\n<local:Thing/>\n</Page>", 2, 2).Message.Contains("'local' is an undeclared prefix"));

            var longValue = "<Page>\n<Button Tag=\"" + new string('v', 200) + "\"/>\n</Page>";
            var lm = XamlErrorText.Describe(longValue, 2, 9).Message;
            Check("long value is truncated", lm.Length < 160 && lm.Contains("…"), lm);

            const string Fallback = "WinUI couldn't load this XAML and didn't report why.";
            Eq("no position -> generic", Fallback, XamlErrorText.Describe(badValue, null, null).Message);
            Eq("position in whitespace -> generic", Fallback, XamlErrorText.Describe(badValue, 3, 2).Message);
            Eq("position past the line end -> generic", Fallback, XamlErrorText.Describe(badValue, 3, 200).Message);
            Eq("line past the end -> generic", Fallback, XamlErrorText.Describe(badValue, 99, 1).Message);
            Eq("null xaml -> generic", Fallback, XamlErrorText.Describe(null, 1, 1).Message);
        }

        private static void ErrorPositionMapping()
        {
            const string raw =
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"\n" +
                "      xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"\n" +
                "      xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\">\n" +
                "  <d:DesignData>\n" +
                "    <TextBlock />\n" +
                "  </d:DesignData>\n" +
                "  <StackPanel>\n" +
                "    <Button Content=\"A\" />\n" +
                "    <Button x:Name=\"B\" Content=\"B\" Width=\"oops\" />\n" +
                "  </StackPanel>\n" +
                "</Page>";
            const string cleaned =
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" +
                "  <StackPanel>\n" +
                "    <Button Content=\"A\" />\n" +
                "    <Button x:Name=\"B\" Content=\"B\" Width=\"oops\" />\n" +
                "  </StackPanel>\n" +
                "</Page>";

            // Attribute "Width" on cleaned line 4 -> raw line 9, at the same attribute.
            int col = cleaned.Split('\n')[3].IndexOf("Width", StringComparison.Ordinal) + 1;
            var attr = XamlErrorText.MapToSource(cleaned, raw, 4, col);
            Eq("attribute maps to the user's line", "9", attr?.Line.ToString());
            Eq("attribute maps to the user's column", (raw.Split('\n')[8].IndexOf("Width", StringComparison.Ordinal) + 1).ToString(), attr?.Column.ToString());
            Eq("mapped position still describes the attribute",
                XamlErrorText.DescribeAt(cleaned, 4, col), XamlErrorText.DescribeAt(raw, attr!.Value.Line, attr.Value.Column));

            // The first Button (no x:Name) is found by its attributes and order.
            var first = XamlErrorText.MapToSource(cleaned, raw, 3, 6);
            Eq("element maps to the user's line", "8", first?.Line.ToString());

            // A column past the end of the line (WinUI does this) still lands on that line's element.
            Eq("column past the line end clamps", "7", XamlErrorText.MapToSource(cleaned, raw, 2, 200)?.Line.ToString());

            Check("unchanged document -> no mapping", XamlErrorText.MapToSource(raw, raw, 9, 5) is null);
            Check("malformed cleaned text -> no mapping", XamlErrorText.MapToSource("<Page>", raw, 1, 1) is null);

            // A placeholder Border with no counterpart falls back to its parent's position.
            const string withPlaceholder =
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\n" +
                "  <Grid x:Name=\"G\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" +
                "    <Border Tag=\"__wxp_placeholder\"><TextBlock Text=\"Chart\" /></Border>\n" +
                "  </Grid>\n" +
                "</Page>";
            const string rawWithCustom =
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:local=\"using:App\">\n" +
                "\n" +
                "\n" +
                "  <Grid x:Name=\"G\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" +
                "    <local:Chart />\n" +
                "  </Grid>\n" +
                "</Page>";
            Eq("no counterpart -> nearest matching ancestor", "4", XamlErrorText.MapToSource(withPlaceholder, rawWithCustom, 3, 6)?.Line.ToString());

            // BB-002: the template's <?xml?> line is dropped by the cleaner; line 1 must stay occupied so WinUI
            // (which doesn't count leading blank lines) reports the same line numbers as the user's file.
            const string withProlog =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">\r\n" +
                "  <Button />\r\n" +
                "</Page>";
            var cleanedProlog = XamlCleaner.Clean(withProlog);
            Check("prolog-cleaned output doesn't start with whitespace", !char.IsWhiteSpace(cleanedProlog[0]), cleanedProlog);
            Eq("root keeps its line after the prolog is dropped", "<Page",
                cleanedProlog.Split('\n')[1].Substring(0, 5));
        }

        private static void KnownWinUiTypeList()
        {
            Check("list loaded from the embedded resource", KnownWinUiTypes.Count > 1000, KnownWinUiTypes.Count.ToString());
            Check("newer type (FlowLayout, 2.2.2+) is known", KnownWinUiTypes.Contains("FlowLayout"));
            Check("long-standing type is known", KnownWinUiTypes.Contains("TextBlock"));
            Check("made-up name is not a WinUI type", !KnownWinUiTypes.Contains("NoSuchControl"));
            Check("typo is not a WinUI type", !KnownWinUiTypes.Contains("TextBlok"));
            Check("case-sensitive like XAML", !KnownWinUiTypes.Contains("textblock"));
        }

        private static void Rule7NewerFrameworkTypes()
        {
            var raw = Doc(
                "<StackPanel x:Name=\"Host\">" +
                "<ItemsView x:Name=\"IV\"><ItemsView.Layout><FlowLayout MinItemSpacing=\"12\" /></ItemsView.Layout></ItemsView>" +
                "<ItemsRepeater x:Name=\"IR\"><ItemsRepeater.Layout><StackLayout /></ItemsRepeater.Layout></ItemsRepeater>" +
                "<FlowLayout x:Name=\"Direct\" Grid.Row=\"1\" />" +
                "<ContentControl><ContentControl.Content><FlowLayout x:Name=\"InContent\" /></ContentControl.Content></ContentControl>" +
                "<Grid><Grid.ChildrenTransitions><TransitionCollection><FlowLayout /><EntranceThemeTransition /></TransitionCollection></Grid.ChildrenTransitions></Grid>" +
                "<StackPanel.Resources><FlowLayout x:Key=\"SharedLayout\" /></StackPanel.Resources>" +
                "<good:FlowLayout x:Name=\"Custom\" />" +
                "</StackPanel>");
            var missing = new HashSet<string> { "FlowLayout" };
            var r = CleanRoot(raw, provider: _ => true, newer: missing);

            Check("typed slot: missing type removed with its empty property element",
                First(Named(r, "IV")!, "ItemsView.Layout") is null && !Named(r, "IV")!.Descendants().Any());
            Check("other layouts untouched", First(Named(r, "IR")!, "StackLayout") is not null);
            Eq("visual position -> placeholder", Pres + "Border", Named(r, "Direct")?.Name.ToString());
            Eq("placeholder keeps attached layout", "1", Attr(Named(r, "Direct"), "Grid.Row"));
            Eq("content slot -> placeholder", Pres + "Border", Named(r, "InContent")?.Name.ToString());
            var transitions = First(r, "TransitionCollection")!;
            Eq("collection: only the missing entry removed", "EntranceThemeTransition", string.Join(",", transitions.Elements().Select(e => e.Name.LocalName)));
            Check("resource entry dropped", !r.Descendants().Any(e => e.Attribute(X + "Key")?.Value == "SharedLayout"));
            Eq("same name in a custom xmlns untouched", "{using:Good}FlowLayout", Named(r, "Custom")?.Name.ToString());

            var none = CleanRoot(raw, provider: _ => true);
            Check("no missing set: framework elements untouched", none.Descendants().Count(e => e.Name == Pres + "FlowLayout") == 5, none.Descendants().Count(e => e.Name == Pres + "FlowLayout").ToString());
        }

        // ------------------------------------------------------------ harness

        private static void WindowRoot()
        {
            var window =
                "<!-- <Page> -->\r\n" +
                "<Window x:Class=\"App.MainWindow\" " + Ns + "\r\n" +
                "        Title=\"Main\" Activated=\"OnActivated\" d:DesignWidth=\"640\">\r\n" +
                "  <Window.SystemBackdrop>\r\n    <MicaBackdrop />\r\n  </Window.SystemBackdrop>\r\n" +
                "  <Grid><TextBlock Text=\"hi\" /></Grid>\r\n" +
                "</Window>";
            var r = XamlCleaner.WindowRootAsUserControl(window);
            var doc = r is null ? null : XDocument.Parse(r);
            Eq("Window root -> UserControl", Pres + "UserControl", doc?.Root?.Name.ToString());
            Check("window attributes dropped, x:/d: kept",
                doc?.Root?.Attribute("Title") is null && doc?.Root?.Attribute("Activated") is null &&
                doc?.Root?.Attribute(X + "Class") is not null &&
                doc?.Root?.Attribute(XNamespace.Get("http://schemas.microsoft.com/expression/blend/2008") + "DesignWidth") is not null, r);
            Check("Window.SystemBackdrop dropped", r?.Contains("Backdrop") == false, r);
            Eq("content kept", Pres + "Grid", doc?.Root?.Elements().FirstOrDefault()?.Name.ToString());
            Check("line numbers preserved", r?.Split('\n').Length == window.Split('\n').Length &&
                r!.Split('\n')[6].Contains("<Grid>"), r);

            var withContent = "<Window " + Ns + "><Window.Content><Grid/></Window.Content></Window>";
            Eq("Window.Content -> UserControl.Content", Pres + "UserControl.Content",
                XDocument.Parse(XamlCleaner.WindowRootAsUserControl(withContent) ?? "<x/>").Root?.Elements().FirstOrDefault()?.Name.ToString());

            var ex = "<winex:WindowEx xmlns:winex=\"using:WinUIEx\" " + Ns + " MinWidth=\"300\" PersistenceId=\"Main\">" +
                     "<winex:WindowEx.Backdrop><winex:MicaSystemBackdrop/></winex:WindowEx.Backdrop><StackPanel/></winex:WindowEx>";
            var exDoc = XamlCleaner.WindowRootAsUserControl(ex) is { } exr ? XDocument.Parse(exr) : null;
            Check("WindowEx -> UserControl with only its content",
                exDoc?.Root?.Name == Pres + "UserControl" && exDoc.Root.Attribute("PersistenceId") is null &&
                exDoc.Root.Elements().Single().Name == Pres + "StackPanel", exDoc?.ToString());

            Eq("Page root untouched", (string?)null, XamlCleaner.WindowRootAsUserControl("<Page " + Ns + "><Grid/></Page>"));
            Eq("Window without the WinUI default xmlns untouched", (string?)null,
                XamlCleaner.WindowRootAsUserControl("<Window xmlns=\"urn:other\"><Grid/></Window>"));
            Check("self-closing Window -> empty UserControl",
                XamlCleaner.WindowRootAsUserControl("<Window " + Ns + " Title=\"t\"/>")?.StartsWith("<UserControl ") == true);
        }

        private static void P3TextMapping()
        {
            const string P = "xmlns=\"" + PresNs + "\" xmlns:x=\"" + XNs + "\"";
            const string D = " xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\"";

            // TX5/TX11: a lone CR (old Mac line ending) is a line break, as the XML parser counts it.
            var rawCr = "<Page " + P + D + ">\r  <d:DesignData>\r    <TextBlock />\r  </d:DesignData>\r  <StackPanel>\r" +
                        "    <Button x:Name=\"B\" Width=\"oops\" />\r  </StackPanel>\r</Page>";
            var cleanedCr = "<Page " + P + ">\r  <StackPanel>\r    <Button x:Name=\"B\" Width=\"oops\" />\r  </StackPanel>\r</Page>";
            int wcol = "    <Button x:Name=\"B\" ".Length + 1;
            var cr = XamlErrorText.MapToSource(cleanedCr, rawCr, 3, wcol);
            Eq("TX5 lone CR: maps to the user's line", "6", cr?.Line.ToString());
            Eq("TX5 lone CR: maps to the user's column", wcol.ToString(), cr?.Column.ToString());
            Check("TX11 lone CR: position describes the attribute",
                XamlErrorText.DescribeAt(rawCr, 6, wcol)?.Contains("Width=\"oops\" on <Button>") == true, XamlErrorText.DescribeAt(rawCr, 6, wcol));
            Check("TX11 lone CR: column past the line end clamps to that line",
                XamlErrorText.MapToSource(cleanedCr, rawCr, 2, 200)?.Line == 5);

            var rawMixed = "<Page " + P + D + ">\r\n  <d:DesignData />\n  <StackPanel>\r    <Button Width=\"oops\" />\r\n  </StackPanel>\n</Page>";
            var cleanedMixed = "<Page " + P + ">\n  <StackPanel>\n    <Button Width=\"oops\" />\n  </StackPanel>\n</Page>";
            Eq("TX5 mixed CRLF/LF/CR: maps to the user's line and column", "(4, 13)",
                XamlErrorText.MapToSource(cleanedMixed, rawMixed, 3, 13)?.ToString());

            // TX6: a '>' inside an earlier attribute value doesn't end the start tag.
            var rawGt = "<Page " + P + D + ">\n  <d:DesignData />\n  <Button Tag=\"a>b\" Width=\"oops\" />\n</Page>";
            var cleanedGt = "<Page " + P + ">\n  <Button Tag=\"a>b\" Width=\"oops\" />\n</Page>";
            int gtCol = "  <Button Tag=\"a>b\" ".Length + 1;
            Eq("TX6 '>' in a value: attribute after it is found", $"(3, {gtCol})",
                XamlErrorText.MapToSource(cleanedGt, rawGt, 2, gtCol)?.ToString());
            var gtWindow = XamlCleaner.WindowRootAsUserControl(
                "<Window " + Ns + " Title=\"t\"><Window.SystemBackdrop Tag=\"a>b\" /><Grid/></Window>");
            var gtDoc = gtWindow is null ? null : XDocument.Parse(gtWindow);
            Check("TX6 '>' in a self-closing Window property element: still dropped",
                gtDoc?.Root?.Name == Pres + "UserControl" && string.Join(",", gtDoc.Root.Elements().Select(e => e.Name.LocalName)) == "Grid", gtWindow);

            // TX10: a custom base-class root is rebased by the cleaner; its errors still map to the user's root.
            var rawCustom = "<f:CustomPage " + Ns + "\n    Width=\"oops\">\n  <f:CustomPage.Resources>\n" +
                            "    <SolidColorBrush x:Key=\"B\" Color=\"Red\" />\n  </f:CustomPage.Resources>\n  <Grid />\n</f:CustomPage>";
            var cleanedCustom = XamlCleaner.Clean(rawCustom);
            Check("TX10 fixture: root rebased", cleanedCustom.Contains("<Page ", StringComparison.Ordinal), cleanedCustom);
            var (wl, wc) = LineCol(cleanedCustom, "Width=");
            Eq("TX10 rebased root attribute maps to the user's root", "(2, 5)", XamlErrorText.MapToSource(cleanedCustom, rawCustom, wl, wc)?.ToString());
            var (rl, rc) = LineCol(cleanedCustom, "<Page.Resources");
            Eq("TX10 rebased root property element maps to the user's", "(3, 4)",
                XamlErrorText.MapToSource(cleanedCustom, rawCustom, rl, rc + 1)?.ToString());
            const string rawBase = "<local:ShellBase xmlns:local=\"using:App\" xmlns=\"" + PresNs + "\" Foo=\"1\"><Grid /></local:ShellBase>";
            const string cleanedBase = "<UserControl xmlns:local=\"using:App\" xmlns=\"" + PresNs + "\" Foo=\"1\"><Grid /></UserControl>";
            const string rebasedMessage = "The property 'Foo' was not found in type 'UserControl'.";
            Eq("TX10 message naming the rebased root type is kept", rebasedMessage,
                XamlErrorText.Informative(rebasedMessage, rawBase, cleanedBase));
            Check("TX10 stale message naming something else is still rejected",
                XamlErrorText.Informative("Cannot find a Resource with the Name/Key Nope", rawBase, cleanedBase) is null);
            Eq("TX10 rebased root error maps to the user's root", $"(1, {rawBase.IndexOf("Foo", StringComparison.Ordinal) + 1})",
                XamlErrorText.MapToSource(cleanedBase, rawBase, 1, cleanedBase.IndexOf("Foo", StringComparison.Ordinal) + 1)?.ToString());

            // TX12: mapping is linear in the document size.
            var rows = new System.Text.StringBuilder();
            for (int i = 0; i < 20000; i++) rows.Append("    <TextBlock Text=\"r").Append(i).Append("\" />\n");
            var rawBig = "<Page " + P + D + ">\n  <d:DesignData />\n  <StackPanel>\n" + rows + "    <Button Width=\"oops\" />\n  </StackPanel>\n</Page>";
            var cleanedBig = "<Page " + P + ">\n  <StackPanel>\n" + rows + "    <Button Width=\"oops\" />\n  </StackPanel>\n</Page>";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var big = XamlErrorText.MapToSource(cleanedBig, rawBig, 20003, 13);
            sw.Stop();
            Console.WriteLine($"  TX12 20k-row MapToSource: {sw.ElapsedMilliseconds} ms");
            Eq("TX12 20k rows: maps to the user's line", "(20004, 13)", big?.ToString());
            Check("TX12 20k rows map in < 500 ms", sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");

            // TX13: thousands of unclosed Window property elements don't backtrack catastrophically.
            var unclosed = "<Window " + Ns + ">" + string.Concat(Enumerable.Repeat("<Window.X>", 20000)) + "<Grid/></Window>";
            sw.Restart();
            var rewritten = XamlCleaner.WindowRootAsUserControl(unclosed);
            sw.Stop();
            Console.WriteLine($"  TX13 20k unclosed <Window.X>: {sw.ElapsedMilliseconds} ms");
            Check("TX13 unclosed Window.X: root still rewritten", rewritten?.StartsWith("<UserControl ", StringComparison.Ordinal) == true &&
                rewritten.EndsWith("</UserControl>", StringComparison.Ordinal));
            Check("TX13 20k unclosed Window.X in < 2 s", sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");

            var nested =
                "<Window " + Ns + ">\n  <Window.Resources Tag='x'>\n    <Window.Resources />\n  </Window.Resources >\n" +
                "  <Window.Content>\n    <Grid />\n  </Window.Content>\n</Window>";
            var nestedOut = XamlCleaner.WindowRootAsUserControl(nested);
            var nestedDoc = nestedOut is null ? null : XDocument.Parse(nestedOut);
            Check("TX13 property elements blanked, Content renamed, lines kept",
                nestedDoc?.Root?.Elements().Count() == 1 && nestedDoc.Root.Elements().First().Name == Pres + "UserControl.Content" &&
                nestedOut!.Split('\n').Length == nested.Split('\n').Length && !nestedOut.Contains("Resources"), nestedOut);

            static (int Line, int Column) LineCol(string text, string needle)
            {
                int at = text.IndexOf(needle, StringComparison.Ordinal), line = 1, start = 0;
                for (int i = 0; i < at; i++)
                {
                    if (text[i] == '\r' && i + 1 < at && text[i + 1] == '\n') i++;
                    if (text[i] is '\n' or '\r') { line++; start = i + 1; }
                }
                return (line, at - start + 1);
            }
        }

        private static void Run(string group, Action body)
        {
            Console.WriteLine($"--- {group}");
            try
            {
                body();
            }
            catch (Exception ex)
            {
                Check($"{group}: no unexpected exception", false, ex.ToString());
            }
        }

        private static void Check(string name, bool ok, string? detail = null)
        {
            if (ok)
            {
                s_pass++;
                Console.WriteLine("PASS " + name);
            }
            else
            {
                s_fail++;
                var line = detail is null ? name : $"{name} ({detail})";
                s_failures.Add(line);
                Console.WriteLine("FAIL " + line);
            }
        }

        private static void Eq(string name, string? expected, string? actual) =>
            Check(name, string.Equals(expected, actual, StringComparison.Ordinal), $"expected '{expected}', got '{actual}'");

        private static void Eq(string name, XName expected, string? actual) => Eq(name, expected.ToString(), actual);

        private static string Doc(string inner, string root = "Page", string rootAttrs = "") =>
            $"<{root} {Ns} {rootAttrs}>{inner}</{root}>";

        private static XElement CleanRoot(
            string xaml,
            Func<string, bool>? known = null,
            Func<string, bool>? provider = null,
            ISet<string>? force = null,
            bool sample = false,
            ISet<string>? missing = null,
            SampleTypeModel? types = null,
            ISet<string>? newer = null) =>
            XDocument.Parse(XamlCleaner.Clean(xaml, known, provider, force, sample, missing, null, types, null, newer)).Root!;

        private static XElement? First(XElement root, string localName) =>
            root.DescendantsAndSelf().FirstOrDefault(e => e.Name.LocalName == localName);

        private static XElement? Named(XElement root, string xName) =>
            root.DescendantsAndSelf().FirstOrDefault(e => (string?)e.Attribute(X + "Name") == xName);

        private static string? Attr(XElement? el, string name) => el?.Attribute(name)?.Value;

        // Whitespace inside a markup extension is insignificant to XamlReader; compare it collapsed.
        private static string? Squash(string? s) =>
            s is null ? null : System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ");

        // ------------------------------------------------------------ robustness

        private static void Robustness()
        {
            Check("null in -> null out", XamlCleaner.Clean(null!) is null);
            Eq("empty in -> empty out", "", XamlCleaner.Clean(""));
            Eq("whitespace in -> unchanged", "  \n ", XamlCleaner.Clean("  \n "));
            const string malformed = "<Page xmlns=\"" + PresNs + "\"><Grid></Page>";
            Eq("malformed XML -> original returned", malformed, XamlCleaner.Clean(malformed));
            const string undeclared = "<Page><x:Foo /></Page>";
            Eq("undeclared prefix -> original returned", undeclared, XamlCleaner.Clean(undeclared));

            const string plain = "<Grid xmlns=\"" + PresNs + "\"><TextBlock Text=\"Hi\" /></Grid>";
            var once = XamlCleaner.Clean(plain);
            Check("framework-only document is semantically unchanged",
                XNode.DeepEquals(XElement.Parse(plain), XElement.Parse(once)), once);

            var busy = Doc(
                "<Grid x:Name=\"G\" Loaded=\"OnLoaded\" d:Background=\"Red\">" +
                "<TextBlock Text=\"{x:Bind Vm.Name}\" Foreground=\"{StaticResource Missing}\" x:Uid=\"U\" />" +
                "<bad:Thing Grid.Row=\"1\" /></Grid>", rootAttrs: "x:Class=\"A.B\" d:DesignWidth=\"400\"");
            Func<string, bool> provider = n => n.StartsWith("Good.", StringComparison.Ordinal);
            var c1 = XamlCleaner.Clean(busy, providerMapsFullName: provider, sampleData: true);
            var c2 = XamlCleaner.Clean(c1, providerMapsFullName: provider, sampleData: true);
            Eq("idempotent: cleaning twice == cleaning once", c1, c2);
        }

        // ------------------------------------------------------------ R1

        private static void Rule1()
        {
            var r = CleanRoot(Doc(
                "<Page.Resources><ResourceDictionary x:Class=\"App.Inner\" /></Page.Resources>" +
                "<Grid x:Name=\"Root\" />", rootAttrs: "x:Class=\"App.MainPage\""));
            Check("x:Class removed from root", r.Attribute(X + "Class") is null);
            Check("x:Class removed from nested element", First(r, "ResourceDictionary")?.Attribute(X + "Class") is null);
            Check("x:Name kept", Named(r, "Root") is not null);
        }

        // ------------------------------------------------------------ R1b

        private static void Rule1b()
        {
            var r = CleanRoot(Doc(
                "<f:CustomPage.Resources><SolidColorBrush x:Key=\"B\" Color=\"Red\" /></f:CustomPage.Resources>" +
                "<Grid />",
                root: "f:CustomPage",
                rootAttrs: "x:Class=\"App.P\" PageOnlyProp=\"x\" Width=\"300\" Grid.Row=\"1\" f:Widget.Closed=\"y\""));
            Eq("custom concrete root -> Page", Pres + "Page", r.Name.ToString());
            Check("root property element rewritten to Page.Resources", r.Elements(Pres + "Page.Resources").Any(),
                string.Join(",", r.Elements().Select(e => e.Name.LocalName)));
            Check("custom-only root property dropped", r.Attribute("PageOnlyProp") is null);
            Eq("inherited framework property kept", "300", Attr(r, "Width"));
            Eq("framework attached property kept", "1", Attr(r, "Grid.Row"));
            Check("custom-namespaced root attribute dropped",
                !r.Attributes().Any(a => a.Name.NamespaceName == "using:Surface.Tests.Fixtures"));
            Check("children preserved", First(r, "Grid") is not null);

            Eq("abstract custom root -> Page", Pres + "Page", CleanRoot(Doc("", root: "f:AbstractPage")).Name.ToString());
            Eq("custom UserControl root -> UserControl", Pres + "UserControl", CleanRoot(Doc("", root: "f:CustomUserControl")).Name.ToString());
            Eq("framework root untouched", Pres + "UserControl", CleanRoot(Doc("", root: "UserControl")).Name.ToString());
            Eq("unresolvable custom root untouched", "{using:Bad}Nowhere", CleanRoot(Doc("", root: "bad:Nowhere")).Name.ToString());

            // Unloaded assembly (unbuilt or arch mismatch): resolve custom root base from Roslyn source model.
            var galleryModel = SampleTypeModel.FromSources(
                "namespace Gallery.Pages {\n" +
                "  public abstract partial class ItemsPageBase : Page, System.ComponentModel.INotifyPropertyChanged {\n" +
                "    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;\n" +
                "    public string? CustomHeader { get; set; }\n" +
                "  }\n" +
                "  public class GrandBase : Microsoft.UI.Xaml.Controls.UserControl { }\n" +
                "  public class SubControlBase : GrandBase { }\n" +
                "  public class NonVisualBase { }\n" +
                "  public class PlainDerived : NonVisualBase { }\n" +
                "}\n");
            var unloaded = CleanRoot(
                Doc("<gp:ItemsPageBase.Resources><SolidColorBrush x:Key=\"B\" Color=\"Red\" /></gp:ItemsPageBase.Resources><Grid />",
                    root: "gp:ItemsPageBase",
                    rootAttrs: "xmlns:gp=\"using:Gallery.Pages\" x:Class=\"Gallery.Pages.AllControlsPage\" " +
                               "CustomHeader=\"All\" Width=\"300\" Grid.Row=\"1\" NavigationCacheMode=\"Enabled\" gp:ItemsPageBase.Tag=\"z\""),
                types: galleryModel);
            Eq("unloaded custom root -> Page via source model", Pres + "Page", unloaded.Name.ToString());
            Check("unloaded root property element rewritten to Page.Resources",
                unloaded.Elements(Pres + "Page.Resources").Any(),
                string.Join(",", unloaded.Elements().Select(e => e.Name.LocalName)));
            Check("unloaded custom-only root property dropped", unloaded.Attribute("CustomHeader") is null);
            Eq("unloaded root keeps framework Width", "300", Attr(unloaded, "Width"));
            Eq("unloaded root keeps Page NavigationCacheMode", "Enabled", Attr(unloaded, "NavigationCacheMode"));
            Eq("unloaded root keeps attached Grid.Row", "1", Attr(unloaded, "Grid.Row"));
            Check("unloaded root drops custom-ns attribute",
                !unloaded.Attributes().Any(a => a.Name.NamespaceName == "using:Gallery.Pages"));

            var multiHop = CleanRoot(
                Doc("<Grid />", root: "gp:SubControlBase", rootAttrs: "xmlns:gp=\"using:Gallery.Pages\""),
                types: galleryModel);
            Eq("multi-hop unloaded custom root -> UserControl via source model", Pres + "UserControl", multiHop.Name.ToString());

            var nonVisual = CleanRoot(
                Doc("", root: "gp:PlainDerived", rootAttrs: "xmlns:gp=\"using:Gallery.Pages\""),
                types: galleryModel);
            Eq("non-WinUI source root stays untouched", "{using:Gallery.Pages}PlainDerived", nonVisual.Name.ToString());

            var stillUnknown = CleanRoot(Doc("", root: "bad:Nowhere"), types: galleryModel);
            Eq("unknown custom root stays untouched even with source model", "{using:Bad}Nowhere", stillUnknown.Name.ToString());

            Check("HasPrefixedRoot: prefixed custom root", XamlCleaner.HasPrefixedRoot("<?xml version=\"1.0\"?><!-- c --><local:ItemsPageBase />"));
            Check("HasPrefixedRoot: framework root", !XamlCleaner.HasPrefixedRoot("<!-- <local:Comment /> --><Page xmlns=\"" + PresNs + "\"/>"));

            // Inline App.xaml fallback strips MergedDictionaries, custom elements, and custom-TargetType styles,
            // while preserving primitive keys, framework styles, and ThemeDictionaries.
            var appDict = XElement.Parse(
                "<ResourceDictionary xmlns=\"" + PresNs + "\" xmlns:x=\"" + XNs + "\" xmlns:local=\"using:Gallery\">" +
                "<ResourceDictionary.MergedDictionaries>" +
                "  <ResourceDictionary Source=\"ms-appx:///Styles/Grid.xaml\"/>" +
                "  <local:ItemTemplates/>" +
                "</ResourceDictionary.MergedDictionaries>" +
                "<ResourceDictionary.ThemeDictionaries>" +
                "  <ResourceDictionary x:Key=\"Light\">" +
                "    <SolidColorBrush x:Key=\"Accent\" Color=\"Blue\"/>" +
                "    <local:CustomThemeBrush x:Key=\"Bad\"/>" +
                "  </ResourceDictionary>" +
                "</ResourceDictionary.ThemeDictionaries>" +
                "<x:Double x:Key=\"Breakpoint640Plus\">640</x:Double>" +
                "<local:MyConverter x:Key=\"Conv\"/>" +
                "<Style x:Key=\"CustomStyle\" TargetType=\"local:MyControl\"/>" +
                "<Style x:Key=\"BtnStyle\" TargetType=\"Button\"/>" +
                "</ResourceDictionary>");
            var inlineFallback = XamlCleaner.BuildInlineAppResourcesFallback(appDict);
            Check("inline App.xaml fallback non-null", inlineFallback is not null);
            Check("inline fallback strips MergedDictionaries",
                inlineFallback!.Element(Pres + "ResourceDictionary.MergedDictionaries") is null);
            Check("inline fallback strips custom element",
                !inlineFallback.Descendants().Any(e => e.Name.NamespaceName == "using:Gallery"));
            Check("inline fallback strips custom TargetType style",
                !inlineFallback.Elements(Pres + "Style").Any(e => (string?)e.Attribute(X + "Key") == "CustomStyle"));
            Check("inline fallback keeps framework Style",
                inlineFallback.Elements(Pres + "Style").Any(e => (string?)e.Attribute(X + "Key") == "BtnStyle"));
            Check("inline fallback keeps x:Double primitive",
                inlineFallback.Elements(X + "Double").Any(e => (string?)e.Attribute(X + "Key") == "Breakpoint640Plus"));
            Check("inline fallback keeps ThemeDictionaries framework entry",
                inlineFallback.Descendants(Pres + "SolidColorBrush").Any(e => (string?)e.Attribute(X + "Key") == "Accent"));

            var onlyMerged = XElement.Parse(
                "<ResourceDictionary xmlns=\"" + PresNs + "\" xmlns:local=\"using:Gallery\">" +
                "<ResourceDictionary.MergedDictionaries><local:ItemTemplates/></ResourceDictionary.MergedDictionaries>" +
                "<local:MyConverter/>" +
                "</ResourceDictionary>");
            Check("inline fallback returns null when nothing remains",
                XamlCleaner.BuildInlineAppResourcesFallback(onlyMerged) is null);
        }

        // ------------------------------------------------------------ R2

        private static void Rule2()
        {
            var r = CleanRoot(Doc(
                "<StackPanel xmlns:xx=\"" + XNs + "\" xmlns:notx=\"using:Other\">" +
                "<TextBlock x:Name=\"A\" Text=\"{x:Bind Vm.Name, Mode=OneWay}\" />" +
                "<TextBlock x:Name=\"B\" Text=\"{Binding Name}\" />" +
                "<TextBlock x:Name=\"C\" Text=\"{xx:Bind Vm.Name}\" />" +
                "<TextBlock x:Name=\"D\" Tag=\"{notx:Bind Foo}\" />" +
                "<TextBlock x:Name=\"E\" Text=\"  {x:Bind Vm.Name}\" />" +
                "<ListView x:Name=\"L\" ItemsSource=\"{x:Bind Items}\" />" +
                "</StackPanel>"));
            Check("{x:Bind} dropped", Attr(Named(r, "A"), "Text") is null);
            Eq("{Binding} kept", "{Binding Name}", Attr(Named(r, "B"), "Text"));
            Check("{x:Bind} via alias prefix dropped", Attr(Named(r, "C"), "Text") is null);
            Eq("{prefix:Bind} in another namespace kept", "{notx:Bind Foo}", Attr(Named(r, "D"), "Tag"));
            Check("leading whitespace before {x:Bind} still dropped", Attr(Named(r, "E"), "Text") is null);
            Check("sample data off: no list marker", Attr(Named(r, "L"), "Tag") is null && Attr(Named(r, "L"), "ItemsSource") is null);
        }

        private static void Rule2SampleData()
        {
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"Path\" Text=\"{x:Bind ViewModel.User.Name, Mode=OneWay}\" />" +
                "<TextBlock x:Name=\"Fallback\" Text=\"{x:Bind Name, FallbackValue='Hello, world'}\" />" +
                "<TextBlock x:Name=\"EmptyFallback\" Text=\"{x:Bind Status, FallbackValue=''}\" />" +
                "<TextBlock x:Name=\"NullValue\" Text=\"{x:Bind Name, TargetNullValue=Nothing}\" />" +
                "<TextBlock x:Name=\"Func\" Text=\"{x:Bind local:Fmt.Format(Value, 'x'), Mode=OneWay}\" />" +
                "<Button x:Name=\"Btn\" Content=\"{x:Bind Label}\" />" +
                "<TextBlock x:Name=\"Width\" Width=\"{x:Bind W}\" />" +
                "<TextBlock x:Name=\"DWins\" Text=\"{x:Bind Name}\" d:Text=\"Design value\" />" +
                "<TextBlock x:Name=\"Unparsable\" Text=\"{x:Bind A, B}\" />" +
                "<ListView x:Name=\"List\" ItemsSource=\"{x:Bind ViewModel.Orders}\" />" +
                "<ListView x:Name=\"Tagged\" Tag=\"Mine\" ItemsSource=\"{x:Bind Orders}\" />" +
                "<Border x:Name=\"NoItems\" Tag=\"{x:Bind T}\" />" +
                "</StackPanel>"), sample: true);
            Eq("untyped path -> humanized last segment", "Name", Attr(Named(r, "Path"), "Text"));
            Eq("FallbackValue wins (single quotes stripped)", "Hello, world", Attr(Named(r, "Fallback"), "Text"));
            Eq("explicit empty FallbackValue honored (BB-045)", "", Attr(Named(r, "EmptyFallback"), "Text"));
            Eq("TargetNullValue used", "Nothing", Attr(Named(r, "NullValue"), "Text"));
            Eq("formatter function -> named from its argument", "Value", Attr(Named(r, "Func"), "Text"));
            Eq("object-typed Content gets a sample", "Label", Attr(Named(r, "Btn"), "Content"));
            Eq("Width gets a sample size", "120", Attr(Named(r, "Width"), "Width"));
            Eq("d: value wins over x:Bind placeholder", "Design value", Attr(Named(r, "DWins"), "Text"));
            Check("unparsable binding (positional after first) dropped", Attr(Named(r, "Unparsable"), "Text") is null);
            Check("bound list: ItemsSource dropped", Attr(Named(r, "List"), "ItemsSource") is null);
            Eq("bound list: sample marker with rows in Tag", SampleListFiller.TagPrefix + "Orders|[\"Order\",\"Order 2\",\"Order 3\"]", Attr(Named(r, "List"), "Tag"));
            Eq("bound list with existing Tag: Tag untouched", "Mine", Attr(Named(r, "Tagged"), "Tag"));
            Check("x:Bind Tag on non-list just dropped", Attr(Named(r, "NoItems"), "Tag") is null);
        }

        private static void SampleDataTyped()
        {
            var types = SampleTypeModel.FromSources(
                "using System; using System.Collections.ObjectModel;\n" +
                "namespace App1 {\n" +
                "public sealed partial class MainPage {\n" +
                "  public MainViewModel ViewModel { get; } = new();\n" +
                "  public MainPage() { Greeting.Text = $\"Hello, {ViewModel.Count} orders\"; }\n" +
                "  private void OnClick(object sender, RoutedEventArgs e) { Status.Text = \"Clicked\"; }\n" +
                "}\n" +
                "public class MainViewModel { public int Count { get; set; } public DateTime Due { get; set; } public bool IsReady { get; set; }\n" +
                "  public ObservableCollection<Order> Orders { get; } = new(); }\n" +
                "public class Order { public string Customer { get; set; } public decimal Total { get; set; } public OrderState State { get; set; } }\n" +
                "public enum OrderState { InProgress, Done }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"Greeting\" />" +
                "<TextBlock x:Name=\"Status\" />" +
                "<TextBlock x:Name=\"Kept\" Text=\"Markup wins\" />" +
                "<TextBlock x:Name=\"Num\" Text=\"{x:Bind ViewModel.Count}\" />" +
                "<TextBlock x:Name=\"When\" Text=\"{x:Bind ViewModel.Due}\" />" +
                "<TextBlock x:Name=\"Ref\" Text=\"{x:Bind Greeting.Text}\" />" +
                "<ListView x:Name=\"List\" ItemsSource=\"{x:Bind ViewModel.Orders}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Order\"><StackPanel>" +
                "<TextBlock x:Name=\"Cust\" Text=\"{x:Bind Customer}\" /><TextBlock x:Name=\"St\" Text=\"{x:Bind State}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.MainPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Eq("code-behind interpolation typed", $"Hello, {SamplePlanner.IntByName("Count", 0)} orders", Attr(Named(r, "Greeting"), "Text"));
            Check("event-handler assignment skipped", Attr(Named(r, "Status"), "Text") is null, Attr(Named(r, "Status"), "Text"));
            Eq("markup value never overwritten", "Markup wins", Attr(Named(r, "Kept"), "Text"));
            Eq("int member -> number", SamplePlanner.IntByName("Count", 0).ToString(), Attr(Named(r, "Num"), "Text"));
            Eq("DateTime member -> as the app shows it", SamplePlanner.SampleDate(0).ToString(System.Globalization.CultureInfo.CurrentCulture), Attr(Named(r, "When"), "Text"));
            Check("binding to a named element dropped", Attr(Named(r, "Ref"), "Text") is null, Attr(Named(r, "Ref"), "Text"));
            var tag = Attr(Named(r, "List"), "Tag") ?? "";
            Check("typed list rows carry template fields", tag.StartsWith(SampleListFiller.TagPrefix + "Orders|", StringComparison.Ordinal)
                && tag.Contains("\"Customer\":\"Avery Chen\"") && tag.Contains("\"State\":\"InProgress\""), tag);
            Check("template x:Bind -> {Binding} into the row", (Attr(Named(r, "Cust"), "Text") ?? "").StartsWith("{Binding Customer", StringComparison.Ordinal), Attr(Named(r, "Cust"), "Text"));

            var rows = SampleListFiller.BuildRows(tag[SampleListFiller.TagPrefix.Length..], 2, out var label);
            Eq("filler label", "Orders", label);
            Check("filler rows are dictionaries capped to max", rows.Count == 2 && rows[0] is Dictionary<string, object> d && d.ContainsKey("Customer"));
            Check("BB-055: row reads as text, not Dictionary`2", !rows[0].ToString()!.Contains("Dictionary", StringComparison.Ordinal), rows[0].ToString());
            var plain = SampleListFiller.BuildRows("Items", 3, out label);
            Check("bare label -> repeated strings", plain.Count == 3 && (string)plain[0] == "Items" && label == "Items");
            Check("top level: planner row count kept, no padding", SampleListFiller.BuildRows("L|[1,2]", 50, out _, out _, padOnlyWhenEmpty: 3).Count == 2);
            Check("top level: bare label still padded", SampleListFiller.BuildRows("L", 50, out _, out _, padOnlyWhenEmpty: 3).Count == 3);
        }

        private static void SampleDataSourceInitializers()
        {
            var types = SampleTypeModel.FromSources(
                "using System.Linq; using System.Collections.Generic; using System.Collections.ObjectModel;\n" +
                "namespace App1 {\n" +
                "public sealed partial class RepPage {\n" +
                "  public ObservableCollection<int> RangeInts { get; } = new ObservableCollection<int>(Enumerable.Range(0, 500));\n" +
                "  public List<string> Words { get; } = new() { \"alpha\", \"beta\", \"gamma\", \"delta\", \"epsilon\" };\n" +
                "  public IReadOnlyList<int> Few { get; } = Enumerable.Range(1, 2).ToList();\n" +
                "  public int[] Arr { get; } = { 7, 8, 9, 10 };\n" +
                "  public List<Person> People { get; } = new() { new Person(), new Person() };\n" +
                "  public ObservableCollection<Person> Empty { get; } = new();\n" +
                "  private readonly List<string> _coded = new() { \"x\", \"y\" };\n" +
                "  public RepPage() { CodeList.ItemsSource = _coded; }\n" +
                "}\n" +
                "public class Person { public string Name { get; set; } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<ItemsRepeater x:Name=\"Range\" ItemsSource=\"{x:Bind RangeInts}\" />" +
                "<ListView x:Name=\"Words\" ItemsSource=\"{x:Bind Words}\" />" +
                "<ListView x:Name=\"Few\" ItemsSource=\"{x:Bind Few}\" />" +
                "<ListView x:Name=\"Arr\" ItemsSource=\"{x:Bind Arr}\" />" +
                "<ListView x:Name=\"People\" ItemsSource=\"{x:Bind People}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Person\"><TextBlock Text=\"{x:Bind Name}\" /></DataTemplate>" +
                "</ListView.ItemTemplate></ListView>" +
                "<ListView x:Name=\"Empty\" ItemsSource=\"{x:Bind Empty}\" />" +
                "<ListView x:Name=\"CodeList\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.RepPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            int RowCount(string name, out List<object> rows)
            {
                var tag = Attr(Named(r, name), "Tag") ?? "";
                rows = tag.StartsWith(SampleListFiller.TagPrefix, StringComparison.Ordinal)
                    ? SampleListFiller.BuildRows(tag[SampleListFiller.TagPrefix.Length..], SamplePlanner.MaxListRows, out _, out _, padOnlyWhenEmpty: 3)
                    : new List<object>();
                return rows.Count;
            }
            Eq("Enumerable.Range(0, 500) -> capped rows", SamplePlanner.MaxListRows.ToString(), RowCount("Range", out var range).ToString());
            Check("range rows are the range values", range.Count > 1 && Equals(range[0], 0d) && Equals(range[1], 1d), string.Join(",", range));
            Eq("5 literal strings -> 5 rows", "5", RowCount("Words", out var words).ToString());
            Check("literal strings kept", words.Count == 5 && (string)words[0] == "alpha" && (string)words[4] == "epsilon", string.Join(",", words));
            Eq("Range(1, 2).ToList() -> 2 rows", "2", RowCount("Few", out _).ToString());
            Eq("array initializer -> 4 rows", "4", RowCount("Arr", out var arr).ToString());
            Check("array values kept", Equals(arr[0], 7d), string.Join(",", arr));
            Eq("object initializer -> its count", "2", RowCount("People", out _).ToString());
            Eq("empty new() -> generated rows", SamplePlanner.Rows.ToString(), RowCount("Empty", out _).ToString());
            Eq("code-behind field initializer -> its rows", "2", RowCount("CodeList", out var coded).ToString());
            Check("code-behind field values kept", coded.Count == 2 && (string)coded[0] == "x", string.Join(",", coded));
        }

        private static void SampleDataCodeBehindAddOnly()
        {
            // The AI Dev Gallery APIPage shape: cards hidden in the "data is missing" branch of the load code.
            var types = SampleTypeModel.FromSources(
                "using System; using System.Collections.Generic; using Microsoft.UI.Xaml;\n" +
                "namespace App1 {\n" +
                "public sealed partial class ApiPage {\n" +
                "  public string Snippet { get; set; }\n" +
                "  public List<Item> Samples { get; } = new();\n" +
                "  public ApiPage() {\n" +
                "    if (Snippet != null) { CodeText.Text = Snippet; } else { CodeCard.Visibility = Visibility.Collapsed; }\n" +
                "    if (Samples.Count == 0) { EmptyState.Visibility = Visibility.Visible; }\n" +
                "    SaveButton.IsEnabled = false;\n" +
                "    Progress.Value = 100;\n" +
                "    Header.Text = \"Overview\";\n" +
                "    SampleList.ItemsSource = Samples;\n" +
                "  }\n" +
                "}\n" +
                "public class Item { public string Name { get; set; } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"Header\" />" +
                "<Border x:Name=\"CodeCard\"><TextBlock x:Name=\"CodeText\" /></Border>" +
                "<TextBlock x:Name=\"EmptyState\" Text=\"Nothing here\" Visibility=\"Collapsed\" />" +
                "<Button x:Name=\"SaveButton\" Content=\"Save\" />" +
                "<ProgressBar x:Name=\"Progress\" />" +
                "<ListView x:Name=\"SampleList\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Item\"><TextBlock Text=\"{x:Bind Name}\" /></DataTemplate>" +
                "</ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.ApiPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Check("collapsed in code-behind -> stays visible", Attr(Named(r, "CodeCard"), "Visibility") is null, Attr(Named(r, "CodeCard"), "Visibility"));
            Eq("visible in code-behind -> markup value kept", "Collapsed", Attr(Named(r, "EmptyState"), "Visibility"));
            Check("IsEnabled from code-behind not applied", Attr(Named(r, "SaveButton"), "IsEnabled") is null, Attr(Named(r, "SaveButton"), "IsEnabled"));
            Check("Value from code-behind not applied", Attr(Named(r, "Progress"), "Value") is null, Attr(Named(r, "Progress"), "Value"));
            Eq("text from code-behind still added", "Overview", Attr(Named(r, "Header"), "Text"));
            Check("text from a conditional branch still added", !string.IsNullOrEmpty(Attr(Named(r, "CodeText"), "Text")), Attr(Named(r, "CodeText"), "Text"));
            Check("ItemsSource from code-behind still filled", (Attr(Named(r, "SampleList"), "Tag") ?? "").StartsWith(SampleListFiller.TagPrefix, StringComparison.Ordinal), Attr(Named(r, "SampleList"), "Tag"));

            // WinUI Gallery SampleCodePresenter shape: code-behind sets Content on elements whose markup already
            // supplies it as a child, a property element, or text. Adding Content="…" too fails Load.
            var types2 = SampleTypeModel.FromSources(
                "namespace App1 {\n" +
                "public sealed partial class ContentPage {\n" +
                "  public ContentPage() {\n" +
                "    Sv.Content = \"from code\"; Pe.Content = \"from code\"; Tx.Content = \"from code\";\n" +
                "    Bd.Child = null; Run1.Text = \"from code\"; Empty.Content = \"Code label\";\n" +
                "  }\n" +
                "}\n" +
                "}");
            var r2 = CleanRoot(Doc(
                "<StackPanel>" +
                "<ScrollViewer x:Name=\"Sv\"><ContentPresenter /></ScrollViewer>" +
                "<Button x:Name=\"Pe\"><Button.Content><TextBlock Text=\"a\" /></Button.Content></Button>" +
                "<Button x:Name=\"Tx\">literal</Button>" +
                "<TextBlock><Run x:Name=\"Run1\">authored</Run></TextBlock>" +
                "<Button x:Name=\"Empty\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.ContentPage\""), sample: true, types: types2);
            Check("child content -> no Content attr", Attr(Named(r2, "Sv"), "Content") is null, Attr(Named(r2, "Sv"), "Content"));
            Check("property element -> no Content attr", Attr(Named(r2, "Pe"), "Content") is null, Attr(Named(r2, "Pe"), "Content"));
            Check("text content -> no Content attr", Attr(Named(r2, "Tx"), "Content") is null, Attr(Named(r2, "Tx"), "Content"));
            Check("Run text content -> no Text attr", Attr(Named(r2, "Run1"), "Text") is null, Attr(Named(r2, "Run1"), "Text"));
            Eq("empty element still gets code-behind Content", "Code label", Attr(Named(r2, "Empty"), "Content"));
            Check("SetsAsElement ignores unrelated property elements",
                !SamplePlanner.MarkupSetsAsElement(XElement.Parse("<Button><Button.Flyout><Flyout /></Button.Flyout></Button>"), "Content"));
        }

        private static void SampleDataImages()
        {
            Check("image names", SampleImage.IsImageName("ImageLocation") && SampleImage.IsImageName("Thumbnail") &&
                SampleImage.IsImageName("AvatarUrl") && SampleImage.IsImageName("Photo") && SampleImage.IsImageName("IconPath"));
            Check("non-image names", !SampleImage.IsImageName("ImageCount") && !SampleImage.IsImageName("ImageName") &&
                !SampleImage.IsImageName("Icon") && !SampleImage.IsImageName("Website") && !SampleImage.IsImageName("Title"));
            Check("placeholder is a local file URI", SampleImage.Uri.StartsWith("file:///", StringComparison.Ordinal) &&
                System.IO.File.Exists(new Uri(SampleImage.Uri).LocalPath), SampleImage.Uri);
            var png = SampleImage.Png();
            Check("placeholder is a PNG", png.Length > 100 && png[1] == (byte)'P' && png[2] == (byte)'N' && png[3] == (byte)'G');

            var types = SampleTypeModel.FromSources(
                "using System.Collections.Generic; using Microsoft.UI.Xaml.Media.Imaging;\n" +
                "namespace App1 {\n" +
                "public sealed partial class PicPage {\n" +
                "  public string Hero { get; set; }\n" +
                "  public List<Item> Items { get; } = new();\n" +
                "  public PicPage() { CodeImg.Source = new BitmapImage(new System.Uri(\"ms-appx:///Assets/x.png\")); }\n" +
                "}\n" +
                "public class Item { public string ImageLocation { get; set; } public string Source { get; set; } public string Title { get; set; } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<Image x:Name=\"HeroImg\" Source=\"{x:Bind Hero}\" />" +
                "<Image x:Name=\"CodeImg\" />" +
                "<ListView x:Name=\"L\" ItemsSource=\"{x:Bind Items}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Item\"><StackPanel>" +
                "<Image x:Name=\"RowImg\" Source=\"{x:Bind ImageLocation}\" /><Image x:Name=\"RowSrc\" Source=\"{x:Bind Source}\" />" +
                "<TextBlock Text=\"{x:Bind Title}\" /></StackPanel></DataTemplate>" +
                "</ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.PicPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Eq("page Image.Source -> placeholder", SampleImage.Uri, Attr(Named(r, "HeroImg"), "Source"));
            Eq("code-behind Image.Source -> placeholder", SampleImage.Uri, Attr(Named(r, "CodeImg"), "Source"));
            Eq("row Image.Source -> row binding", "{Binding ImageLocation}", Attr(Named(r, "RowImg"), "Source"));
            var tag = Attr(Named(r, "L"), "Tag") ?? "";
            var rows = SampleListFiller.BuildRows(tag[SampleListFiller.TagPrefix.Length..], 3, out _);
            Check("row image members hold the placeholder", rows[0] is Dictionary<string, object> d &&
                (string)d["ImageLocation"] == SampleImage.Uri && (string)d["Source"] == SampleImage.Uri && (string)d["Title"] != SampleImage.Uri, tag);
            Eq("BitmapImage.UriSource is an image slot", SamplePlanner.TargetKind.Image.ToString(),
                SamplePlanner.TargetKindOf(XElement.Parse("<BitmapImage xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" />"), "UriSource").ToString());
        }

        private static void SampleDataTreeNodes()
        {
            // WinUI Gallery TreeViewPage shape: nodes built in a helper that takes the tree as a parameter.
            var types = SampleTypeModel.FromSources(
                "using Microsoft.UI.Xaml.Controls;\n" +
                "namespace App1 {\n" +
                "public sealed partial class TreePage {\n" +
                "  public TreePage() { Init(TreeA); Init(TreeB); Direct.RootNodes.Add(new TreeViewNode { Content = Name }); }\n" +
                "  void Init(TreeView t) {\n" +
                "    TreeViewNode work = new TreeViewNode() { Content = \"Work\" };\n" +
                "    work.IsExpanded = true;\n" +
                "    work.Children.Add(new TreeViewNode() { Content = \"Spec\" });\n" +
                "    var home = new TreeViewNode { Content = \"Home\", Children = { new TreeViewNode { Content = \"Paint\" } } };\n" +
                "    t.RootNodes.Add(work); t.RootNodes.Add(home);\n" +
                "  }\n" +
                "  void Tree_Drop(object sender, DragEventArgs e) { Dropped.RootNodes.Add(new TreeViewNode { Content = \"x\" }); }\n" +
                "  void Fill() { Bound.RootNodes.Add(new TreeViewNode { Content = \"y\" }); }\n" +
                "}\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<TreeView x:Name=\"TreeA\" /><TreeView x:Name=\"TreeB\" /><TreeView x:Name=\"Direct\" />" +
                "<TreeView x:Name=\"Dropped\" /><TreeView x:Name=\"Bound\" ItemsSource=\"{x:Bind Items}\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.TreePage\""), sample: true, types: types);

            string Nodes(string name) => string.Join("|", Named(r, name).Descendants()
                .Where(e => e.Name.LocalName == "TreeViewNode")
                .Select(e => (string?)e.Attribute("Content") + ((string?)e.Attribute("IsExpanded") == "True" ? "+" : "")));
            Eq("helper parameter -> first caller's tree", "Work+|Spec|Home|Paint", Nodes("TreeA"));
            Eq("helper parameter -> second caller's tree", "Work+|Spec|Home|Paint", Nodes("TreeB"));
            Eq("unreadable content -> Item N", "Item 1", Nodes("Direct"));
            Eq("event handler adds are ignored", "", Nodes("Dropped"));
            Eq("data-mode trees are left alone", "", Nodes("Bound"));
            Check("root nodes go in TreeView.RootNodes", Named(r, "TreeA").Elements().Single().Name.LocalName == "TreeView.RootNodes");

            // Nested lists fill the row's own empty collection rather than replacing a realized container's source.
            var own = new System.Collections.ObjectModel.ObservableCollection<string>();
            Check("fills an empty compatible collection in place", SampleListFiller.FillInPlace(own, new object[] { "a", "b" }) && own.Count == 2);
            Check("non-empty collection is left alone", !SampleListFiller.FillInPlace(own, new object[] { "c" }) && own.Count == 2);
            Check("incompatible items are not added", !SampleListFiller.FillInPlace(new List<int>(), new object[] { "x" }));
            Check("arrays and null are not filled", !SampleListFiller.FillInPlace(new string[0], new object[] { "x" }) &&
                !SampleListFiller.FillInPlace(null, new object[] { "x" }));
        }

        private static void SampleDataGlyphs()
        {
            // AI Dev Gallery shape: icon codes bound to FontIcon.Glyph get a real icon, not a word drawn as tofu boxes.
            var types = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class IconPage {\n" +
                "  public string Icon { get; set; }\n" +
                "  public string Label { get; set; }\n" +
                "  public List<Api> Apis { get; } = new();\n" +
                "  public IconPage() { CodeIcon.Glyph = Icon; Custom.Glyph = Icon; Literal.Glyph = \"\\uE8A5\"; }\n" +
                "}\n" +
                "public class Api { public string IconGlyph { get; set; } public string Name { get; set; } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<FontIcon x:Name=\"Bound\" Glyph=\"{x:Bind Icon}\" />" +
                "<FontIcon x:Name=\"CodeIcon\" /><FontIcon x:Name=\"Literal\" />" +
                "<FontIcon x:Name=\"Custom\" FontFamily=\"ms-appx:///Assets/MyIcons.ttf#MyIcons\" />" +
                "<TextBlock x:Name=\"SymbolText\" FontFamily=\"{ThemeResource SymbolThemeFontFamily}\" Text=\"{x:Bind Icon}\" />" +
                "<TextBlock x:Name=\"PlainText\" Text=\"{x:Bind Label}\" />" +
                "<ListView x:Name=\"ApiList\" ItemsSource=\"{x:Bind Apis}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Api\"><StackPanel>" +
                "<FontIcon x:Name=\"RowIcon\" Glyph=\"{x:Bind IconGlyph}\" /><TextBlock Text=\"{x:Bind Name}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.IconPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Eq("bound FontIcon.Glyph -> sample glyph", SamplePlanner.SampleGlyph, Attr(Named(r, "Bound"), "Glyph"));
            Eq("code-behind Glyph -> sample glyph", SamplePlanner.SampleGlyph, Attr(Named(r, "CodeIcon"), "Glyph"));
            Eq("code-behind literal glyph kept", "\uE8A5", Attr(Named(r, "Literal"), "Glyph"));
            Check("app icon font -> left empty", Attr(Named(r, "Custom"), "Glyph") is null or "", Attr(Named(r, "Custom"), "Glyph"));
            Eq("Text in the symbol font -> sample glyph", SamplePlanner.SampleGlyph, Attr(Named(r, "SymbolText"), "Text"));
            Check("plain text unaffected", Attr(Named(r, "PlainText"), "Text") is { Length: > 0 } t && t != SamplePlanner.SampleGlyph, Attr(Named(r, "PlainText"), "Text"));
            Check("row glyph binding falls back to the sample glyph", (Attr(Named(r, "RowIcon"), "Glyph") ?? "").Contains(SamplePlanner.SampleGlyph), Attr(Named(r, "RowIcon"), "Glyph"));
            var tag = Attr(Named(r, "ApiList"), "Tag") ?? "";
            Check("row glyphs are the sample glyph", tag.Contains("\"IconGlyph\":\"\\uE7C3\"", StringComparison.OrdinalIgnoreCase) || tag.Contains("\"IconGlyph\":\"" + SamplePlanner.SampleGlyph + "\""), tag);
            Check("row text still generated", tag.Contains("\"Name\":\"Api 2\"") || tag.Contains("\"Name\":"), tag);
            Check("GlyphSample: plain TextBlock.Text -> null", SamplePlanner.GlyphSample(new XElement("TextBlock"), "Text") is null);

            // ScenarioOverviewPage shape: the icon is in a list nested in each typed row, which SampleObjects fills.
            var nestedTypes = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class CatPage { public List<Category> Categories { get; } = new(); }\n" +
                "public class Category { public string Name { get; set; } public List<Scenario> Scenarios { get; set; } }\n" +
                "public class Scenario { public string Icon { get; set; } public string Name { get; set; } }\n" +
                "}");
            var nested = CleanRoot(Doc(
                "<ItemsControl x:Name=\"Cats\" ItemsSource=\"{x:Bind Categories}\"><ItemsControl.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Category\"><StackPanel><TextBlock Text=\"{x:Bind Name}\" />" +
                "<ItemsControl ItemsSource=\"{x:Bind Scenarios}\"><ItemsControl.ItemTemplate><DataTemplate x:DataType=\"local:Scenario\">" +
                "<FontIcon Glyph=\"{x:Bind Icon}\" /></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>" +
                "</StackPanel></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>",
                rootAttrs: "x:Class=\"App1.CatPage\" xmlns:local=\"using:App1\""), sample: true, types: nestedTypes);
            var catTag = Attr(Named(nested, "Cats"), "Tag") ?? "";
            Eq("nested icon member travels with the typed marker", "Icon",
                string.Join(",", SampleListFiller.GlyphMembersOf(catTag[SampleListFiller.TagPrefix.Length..])));
            using (SampleObjects.GlyphMembers(new[] { "Icon" }))
            {
                Eq("typed rows: icon member -> sample glyph", SamplePlanner.SampleGlyph, SampleObjects.ValueFor(typeof(string), "Icon", 1, 1) as string);
                Check("typed rows: other text unaffected", SampleObjects.ValueFor(typeof(string), "Name", 1, 1) is string s && s != SamplePlanner.SampleGlyph);
            }
            Check("glyph scope ends", SampleObjects.ValueFor(typeof(string), "Icon", 1, 1) is string after && after != SamplePlanner.SampleGlyph);
            Eq("untyped marker: no glyph list", "", string.Join(",", SampleListFiller.GlyphMembersOf("Rows|[\"a\"]")));
        }

        private static void SampleDataStates()
        {
            var types = SampleTypeModel.FromSources(
                "using System; using System.Collections.Generic; using System.Collections.ObjectModel; using Microsoft.UI.Xaml;\n" +
                "namespace App1 {\n" +
                "public sealed partial class StatesPage {\n" +
                "  public double Quantity { get; set; } = 3;\n" +
                "  public double Volume { get; set; } = 40;\n" +
                "  public bool? Agreed { get; set; }\n" +
                "  public bool IsLoading { get; set; } = true;\n" +
                "  public bool IsBusy { get; set; }\n" +
                "  public bool HasOrders { get; set; }\n" +
                "  public Visibility EmptyVisibility { get; set; } = Visibility.Collapsed;\n" +
                "  public string Draft { get; set; } = \"\";\n" +
                "  public string Query { get; set; } = \"rivets\";\n" +
                "  public Person Owner { get; } = new();\n" +
                "  public List<string> Tags { get; } = new();\n" +
                "  public ObservableCollection<Order> Orders { get; } = new();\n" +
                "  public ObservableCollection<string> Tabs { get; } = new();\n" +
                "  public static string Initials(string name) => name;\n" +
                "  public static string FormatPrice(decimal price) => price.ToString();\n" +
                "  public string GetTitle() => \"\";\n" +
                "  public StatesPage() { Summary.Text = string.Join(\", \", Tags); }\n" +
                "  private void OnLoaded(object sender, RoutedEventArgs e) { IsLoading = false; HasOrders = true; }\n" +
                "  private void Refresh_Click(object sender, RoutedEventArgs e) { IsBusy = true; Status.Text = \"Refreshed!\"; }\n" +
                "  private void OnStageChanged(object? sender, bool on) { Toggle.IsChecked = on; }\n" +
                "  private void SetQuery(string query) { Search2.Text = query; }\n" +
                "}\n" +
                "public class Person { public string Name { get; set; } public string City { get; set; } }\n" +
                "public class Order { public string Name { get; set; } public string Customer { get; set; } public decimal Price { get; set; } public bool IsRush { get; set; } public bool IsDone { get; set; } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<NumberBox x:Name=\"Qty\" Value=\"{x:Bind Quantity}\" />" +
                "<Slider x:Name=\"Vol\" Value=\"{x:Bind Volume}\" />" +
                "<CheckBox x:Name=\"Agree\" IsChecked=\"{x:Bind Agreed}\" />" +
                "<ProgressRing x:Name=\"Spin\" IsActive=\"{x:Bind IsLoading}\" />" +
                "<ProgressBar x:Name=\"Busy\" IsIndeterminate=\"{x:Bind IsBusy}\" />" +
                "<StackPanel x:Name=\"Empty\" Visibility=\"{x:Bind EmptyVisibility}\" />" +
                "<ListView x:Name=\"Filled\" Visibility=\"{x:Bind HasOrders}\" />" +
                "<TextBox x:Name=\"DraftBox\" Text=\"{x:Bind Draft}\" />" +
                "<AutoSuggestBox x:Name=\"Search\" Text=\"{x:Bind Query}\" />" +
                "<TextBlock x:Name=\"OwnerName\" Text=\"{x:Bind Owner.Name}\" />" +
                "<TextBlock x:Name=\"OwnerCity\" Text=\"{x:Bind Owner.City}\" />" +
                "<TextBlock x:Name=\"Init\" Text=\"{x:Bind local:StatesPage.Initials(Owner.Name)}\" />" +
                "<TextBlock x:Name=\"Title\" Text=\"{x:Bind GetTitle()}\" />" +
                "<TextBlock x:Name=\"Summary\" />" +
                "<TextBlock x:Name=\"Status\" />" +
                "<ToggleButton x:Name=\"Toggle\" /><TextBox x:Name=\"Search2\" />" +
                "<ListView x:Name=\"List\" ItemsSource=\"{x:Bind Orders}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Order\"><StackPanel>" +
                "<TextBlock x:Name=\"Price\" Text=\"{x:Bind local:StatesPage.FormatPrice(Price)}\" />" +
                "<Border x:Name=\"Rush\" Visibility=\"{x:Bind IsRush}\" />" +
                "<CheckBox x:Name=\"Done\" IsChecked=\"{x:Bind IsDone}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "<ItemsControl x:Name=\"TagList\" ItemsSource=\"{x:Bind Tags}\"><ItemsControl.ItemTemplate>" +
                "<DataTemplate x:DataType=\"x:String\"><TextBlock x:Name=\"TagText\" Text=\"{x:Bind}\" /></DataTemplate>" +
                "</ItemsControl.ItemTemplate></ItemsControl>" +
                "<TabView x:Name=\"Tabs\" TabItemsSource=\"{x:Bind Tabs}\" />" +
                "<ListView x:Name=\"Classic\" ItemsSource=\"{Binding Orders}\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.StatesPage\" xmlns:local=\"using:App1\""), sample: true, types: types);

            // Initial state comes from the page's own initializers and load code, not from interaction handlers.
            Eq("number initializer (NumberBox)", "3", Attr(Named(r, "Qty"), "Value"));
            Eq("number initializer (Slider)", "40", Attr(Named(r, "Vol"), "Value"));
            Check("unset bool? -> not checked", Attr(Named(r, "Agree"), "IsChecked") is null or "False", Attr(Named(r, "Agree"), "IsChecked"));
            Eq("bool cleared in Loaded handler", "False", Attr(Named(r, "Spin"), "IsActive"));
            Eq("bool set only in a click handler stays false", "False", Attr(Named(r, "Busy"), "IsIndeterminate"));
            Eq("Visibility.Collapsed initializer", "Collapsed", Attr(Named(r, "Empty"), "Visibility"));
            Eq("bool set in Loaded -> Visible", "Visible", Attr(Named(r, "Filled"), "Visibility"));
            Check("empty-string TextBox -> no prefill", Attr(Named(r, "DraftBox"), "Text") is null or "", Attr(Named(r, "DraftBox"), "Text"));
            Eq("input box shows its known initial text", "rivets", Attr(Named(r, "Search"), "Text"));

            // Vocabulary: names read as what they are.
            Eq("Person.Name -> a person's name", "Avery Chen", Attr(Named(r, "OwnerName"), "Text"));
            Eq("City -> a city", "Seattle", Attr(Named(r, "OwnerCity"), "Text"));
            Eq("TextByName: Customer", "Avery Chen", SamplePlanner.TextByName("Customer", 0));
            Eq("TextByName: Name on Order", "Order 2", SamplePlanner.TextByName("Name", 1, "Order"));
            Eq("TextByName: Name on a page stays generic", "Name", SamplePlanner.TextByName("Name", 0, "MainPage"));
            Check("TextByName: Description -> a sentence", SamplePlanner.TextByName("Description", 0).EndsWith('.'), SamplePlanner.TextByName("Description", 0));

            // Functions show what they compute, not their own name.
            Eq("Initials(Name) -> initials", "AC", Attr(Named(r, "Init"), "Text"));
            Eq("GetTitle() -> Title", "Title", Attr(Named(r, "Title"), "Text"));
            Check("FormatPrice(Price) -> the price", Attr(Named(r, "Price"), "Text") is { } price && !price.Contains("Format", StringComparison.OrdinalIgnoreCase) &&
                System.Text.RegularExpressions.Regex.IsMatch(price, @"\d"), Attr(Named(r, "Price"), "Text"));
            Eq("string.Join(\", \", Tags) -> joined sample tags", "Tag, Tag 2, Tag 3", Attr(Named(r, "Summary"), "Text"));
            Check("text set in Refresh_Click is interaction, not initial", Attr(Named(r, "Status"), "Text") is null, Attr(Named(r, "Status"), "Text"));
            Check("(object? sender, bool) handler is interaction", Attr(Named(r, "Toggle"), "IsChecked") is null, Attr(Named(r, "Toggle"), "IsChecked"));
            Check("input box set from a parameter stays empty", Attr(Named(r, "Search2"), "Text") is null, Attr(Named(r, "Search2"), "Text"));

            // Row templates bind each row's own values.
            Eq("row Visibility -> converter binding", "{Binding IsRush, Converter={StaticResource __wxpSampleVisibility}}", Attr(Named(r, "Rush"), "Visibility"));
            Eq("row bool -> binding", "{Binding IsDone}", Attr(Named(r, "Done"), "IsChecked"));
            Eq("{x:Bind} of a string row -> {Binding}", "{Binding}", Attr(Named(r, "TagText"), "Text"));
            var tag = Attr(Named(r, "List"), "Tag") ?? "";
            Check("row bools vary", tag.Contains("\"IsRush\":true") && tag.Contains("\"IsRush\":false"), tag);
            Check("TabItemsSource filled", (Attr(Named(r, "Tabs"), "Tag") ?? "").StartsWith(SampleListFiller.TagPrefix, StringComparison.Ordinal), Attr(Named(r, "Tabs"), "Tag"));
            Check("classic {Binding} ItemsSource filled", (Attr(Named(r, "Classic"), "Tag") ?? "").StartsWith(SampleListFiller.TagPrefix, StringComparison.Ordinal), Attr(Named(r, "Classic"), "Tag"));
            Check("string list rows are readable", (Attr(Named(r, "TagList"), "Tag") ?? "").Contains("\"Tag 2\""), Attr(Named(r, "TagList"), "Tag"));

            // Typed objects: an empty "= new()" collection is filled like a null one.
            var withLines = SampleObjects.Create(typeof(Fixtures.Card), null, 0) as Fixtures.Card;
            Check("empty initialized list filled", withLines?.Lines.Count > 0, withLines?.Lines.Count.ToString());

            // S20: a template's x:DataType wins over an unrelated same-named source element type.
            var dupTypes = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 { public sealed partial class DupPage { public List<App1.Models.Item> Items { get; } = new(); } public class Item { public string Title { get; set; } } }\n" +
                "namespace App1.Models { public class Item { public string Name { get; set; } } }");
            var dup = CleanRoot(Doc(
                "<ListView x:Name=\"Dup\" ItemsSource=\"{x:Bind Items}\"><ListView.ItemTemplate><DataTemplate x:DataType=\"local:Item\">" +
                "<TextBlock Text=\"{x:Bind Title}\" /></DataTemplate></ListView.ItemTemplate></ListView>",
                rootAttrs: "x:Class=\"App1.DupPage\" xmlns:local=\"using:App1\""), sample: true, types: dupTypes);
            var dupTag = Attr(Named(dup, "Dup"), "Tag") ?? "";
            Check("S20: rows typed by the template's x:DataType", dupTag.Contains("\"type\":\"App1.Item\"") && dupTag.Contains("\"Title\":\"Title 2\""), dupTag);

            // Project discovery: a folder with several projects picks the WinUI app.
            var dir = Directory.CreateTempSubdirectory("wxp-proj-").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "A.Tests.csproj"), "<Project><PropertyGroup /></Project>");
                File.WriteAllText(Path.Combine(dir, "Zeta.csproj"), "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
                Eq("FindProject prefers <UseWinUI>", Path.Combine(dir, "Zeta.csproj"), SampleTypeModel.FindProject(Path.Combine(dir, "MainPage.xaml")));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static void SampleDataGroupsAndModel()
        {
            // Grouped lists: a ListView over {Binding Source={StaticResource Cvs}} gets a grouped marker.
            var types = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class GroupsPage {\n" +
                "  public List<PersonGroup> Groups { get; } = new();\n" +
                "  public List<Team> Teams { get; } = new();\n" +
                "  public GroupsPage() { CodeCvs.Source = Groups; }\n" +
                "}\n" +
                "public class Person { public string Name { get; set; } }\n" +
                "public class PersonGroup : List<Person> { public string Key { get; set; } }\n" +
                "public class Team { public string Key { get; set; } public List<Person> Members { get; set; } }\n" +
                "}");
            const string template = "<ListView.ItemTemplate><DataTemplate x:DataType=\"local:Person\"><TextBlock Text=\"{x:Bind Name}\" /></DataTemplate></ListView.ItemTemplate>";
            string List(string name, string cvs) =>
                $"<ListView x:Name=\"{name}\" ItemsSource=\"{{Binding Source={{StaticResource {cvs}}}}}\">{template}</ListView>";
            var r = CleanRoot(Doc(
                "<Grid><Grid.Resources>" +
                "<CollectionViewSource x:Key=\"BindCvs\" Source=\"{x:Bind Groups}\" IsSourceGrouped=\"True\" />" +
                "<CollectionViewSource x:Key=\"PathCvs\" Source=\"{x:Bind Teams}\" IsSourceGrouped=\"True\" ItemsPath=\"Members\" />" +
                "<CollectionViewSource x:Key=\"CodeCvs\" x:Name=\"CodeCvs\" IsSourceGrouped=\"True\" />" +
                "<CollectionViewSource x:Key=\"DesignCvs\" d:Source=\"{d:DesignInstance local:Person}\" IsSourceGrouped=\"True\" />" +
                "<CollectionViewSource x:Key=\"LiteralCvs\" IsSourceGrouped=\"True\"><CollectionViewSource.Source><x:Array Type=\"x:String\" /></CollectionViewSource.Source></CollectionViewSource>" +
                "</Grid.Resources><StackPanel>" +
                List("ByBind", "BindCvs") + List("ByPath", "PathCvs") + List("ByCode", "CodeCvs") +
                List("ByDesign", "DesignCvs") + List("ByLiteral", "LiteralCvs") +
                "</StackPanel></Grid>",
                rootAttrs: "x:Class=\"App1.GroupsPage\" xmlns:local=\"using:App1\""), sample: true, types: types);

            var bind = Attr(Named(r, "ByBind"), "Tag") ?? "";
            Check("CVS x:Bind Source -> grouped marker", bind.StartsWith(SampleListFiller.TagPrefix, StringComparison.Ordinal) && bind.Contains("\"grouped\":true"), bind);
            Check("grouped: group type from List<PersonGroup>", bind.Contains("\"groupType\":\"App1.PersonGroup\""), bind);
            Check("grouped: item type from the group's element type", bind.Contains("\"type\":\"App1.Person\""), bind);
            Check("grouped: two keyed groups", bind.Contains("\"Key\":\"Group 1\"") && bind.Contains("\"Key\":\"Group 2\"") && !bind.Contains("\"Group 3\""), bind);
            Check("grouped: rows carry template fields", bind.Contains("\"Name\":"), bind);

            var byPath = Attr(Named(r, "ByPath"), "Tag") ?? "";
            Check("ItemsPath: group type Team", byPath.Contains("\"groupType\":\"App1.Team\""), byPath);
            Check("ItemsPath: item type via Team.Members", byPath.Contains("\"type\":\"App1.Person\""), byPath);
            Check("ItemsPath carried in payload", byPath.Contains("\"itemsPath\":\"Members\""), byPath);
            Check("ItemsPath: keys from the Teams label", byPath.Contains("\"Key\":\"Team 1\""), byPath);

            var byCode = Attr(Named(r, "ByCode"), "Tag") ?? "";
            Check("Source assigned in code-behind -> typed groups", byCode.Contains("\"grouped\":true") && byCode.Contains("\"groupType\":\"App1.PersonGroup\""), byCode);
            Check("d:Source -> no marker", Attr(Named(r, "ByDesign"), "Tag") is null, Attr(Named(r, "ByDesign"), "Tag"));
            Check("literal Source -> no marker", Attr(Named(r, "ByLiteral"), "Tag") is null, Attr(Named(r, "ByLiteral"), "Tag"));

            // Without a type model the marker is still grouped, with plain groups.
            var untyped = CleanRoot(Doc(
                "<Grid><Grid.Resources><CollectionViewSource x:Key=\"Cvs\" Source=\"{x:Bind Groups}\" IsSourceGrouped=\"True\" /></Grid.Resources>" +
                "<ListView x:Name=\"L\" ItemsSource=\"{Binding Source={StaticResource Cvs}}\" /></Grid>"), sample: true);
            var untypedTag = Attr(Named(untyped, "L"), "Tag") ?? "";
            Check("no type model -> plain grouped marker", untypedTag.Contains("\"grouped\":true") && !untypedTag.Contains("groupType"), untypedTag);

            // BuildGroups turns the payload into the app's own group objects when it can.
            const string rows = "\"rows\":[{\"Key\":\"Member 1\",\"Items\":[{\"Name\":\"A\"},{\"Name\":\"B\"}]},{\"Key\":\"Member 2\",\"Items\":[{\"Name\":\"C\"}]}]";
            var listGroups = SampleListFiller.BuildGroups(
                "Members|{\"grouped\":true,\"groupType\":\"Surface.Tests.Fixtures.MemberGroup\",\"type\":\"Surface.Tests.Fixtures.Member\"," + rows + "}",
                out var label, out var typed, out var path);
            Eq("BuildGroups label", "Members", label);
            Check("List-subclass group -> typed", typed && listGroups.Count == 2 && listGroups[0] is Fixtures.MemberGroup, $"{typed} {listGroups.FirstOrDefault()?.GetType().Name}");
            var mg = listGroups.FirstOrDefault() as Fixtures.MemberGroup;
            Eq("typed group keeps its Key", "Member 1", mg?.Key);
            Check("typed group holds typed rows", mg is { Count: 2 } && mg[0] is { Name: "A" }, mg?.Count.ToString());
            Check("no ItemsPath for a List-subclass group", path is null, path);

            var teamGroups = SampleListFiller.BuildGroups(
                "Teams|{\"grouped\":true,\"groupType\":\"Surface.Tests.Fixtures.Team\",\"type\":\"Surface.Tests.Fixtures.Member\",\"itemsPath\":\"Members\"," + rows + "}",
                out _, out var teamTyped, out var teamPath);
            Check("ItemsPath group -> typed Team", teamTyped && teamGroups.FirstOrDefault() is Fixtures.Team { Key: "Member 1" }, teamGroups.FirstOrDefault()?.GetType().Name);
            Check("ItemsPath group's collection filled", teamGroups.FirstOrDefault() is Fixtures.Team { Members.Count: > 0 }, null);
            Eq("ItemsPath returned", "Members", teamPath);

            var plain = SampleListFiller.BuildGroups(
                "X|{\"grouped\":true,\"groupType\":\"Nope.Missing\"," + rows + "}", out _, out var plainTyped, out _);
            Check("unknown group type -> plain item lists", !plainTyped && plain.Count == 2 && plain[0] is List<object> { Count: 2 } && plain[1] is List<object> { Count: 1 },
                plain.FirstOrDefault()?.GetType().Name);

            // Project watcher: only the project's own sources, never build output.
            var proj = Directory.CreateTempSubdirectory("wxp-proj-").FullName;
            Check("IsBuildOutput: bin\\", SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, "bin", "Debug", "x.cs")), null);
            Check("IsBuildOutput: obj\\", SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, "obj", "x.g.cs")), null);
            Check("IsBuildOutput: nested Sub\\obj\\", SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, "Sub", "OBJ", "x.cs")), null);
            Check("IsBuildOutput: .vs\\", SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, ".vs", "x.cs")), null);
            Check("IsBuildOutput: Objects\\ is source", !SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, "Objects", "x.cs")), null);
            Check("IsBuildOutput: root file is source", !SampleTypeModel.IsBuildOutput(proj, Path.Combine(proj, "Binary.cs")), null);
            try
            {
                File.WriteAllText(Path.Combine(proj, "Watch.csproj"), "<Project><PropertyGroup><UseWinUI>true</UseWinUI></PropertyGroup></Project>");
                File.WriteAllText(Path.Combine(proj, "Alpha.cs"), "namespace W { public class Alpha { public string Name { get; set; } } }");
                Directory.CreateDirectory(Path.Combine(proj, "obj"));
                File.WriteAllText(Path.Combine(proj, "obj", "Gen.g.cs"), "namespace W { public class Generated { } }");
                var page = Path.Combine(proj, "MainPage.xaml");
                var first = SampleTypeModel.ForDocument(page, TimeSpan.FromSeconds(5));
                Check("first build resolves project types within caller wait", first?.FindType("W.Alpha") is not null, first is null ? "null model" : "no Alpha");
                Check("obj\\ sources excluded", first is not null && first.FindType("W.Generated") is null, null);

                File.WriteAllText(Path.Combine(proj, "Beta.cs"), "namespace W { public class Beta { } }");
                SampleTypeModel? next = null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.Elapsed < TimeSpan.FromSeconds(5) && next?.FindType("W.Beta") is null)
                {
                    Thread.Sleep(100);
                    next = SampleTypeModel.ForDocument(page, TimeSpan.FromSeconds(2));
                }
                Check("watcher picks up a new .cs file", next?.FindType("W.Beta") is not null, $"after {sw.ElapsedMilliseconds} ms");

                File.WriteAllText(Path.Combine(proj, "obj", "Later.g.cs"), "namespace W { public class Later { } }");
                Thread.Sleep(500);
                var after = SampleTypeModel.ForDocument(page, TimeSpan.FromSeconds(2));
                Check("watcher ignores later obj\\ writes", after?.FindType("W.Later") is null && after?.FindType("W.Beta") is not null, null);
            }
            finally
            {
                try { Directory.Delete(proj, true); } catch (IOException) { }
            }

            // Chart helpers.
            Check("HasEmptyData: Series filled, ItemsSource empty -> has data", !SampleChartFiller.HasEmptyData(new Fixtures.SeriesFilledChart()), null);
            Check("HasEmptyData: all data properties empty -> empty", SampleChartFiller.HasEmptyData(new Fixtures.EmptyChart()), null);
            Check("HasEmptyData: no data properties -> not a chart", !SampleChartFiller.HasEmptyData(new Fixtures.NotAChart()), null);
            foreach (var round in new[] { "PieChart", "DonutChart", "DoughnutSeries", "RadialGauge", "SunburstChart", "piechart" })
            {
                Check($"IsRoundChart({round})", SampleChartFiller.IsRoundChart(round), null);
            }
            foreach (var flat in new[] { "LineChart", "BarChart", "Sparkline", "CartesianChart", "Chart" })
            {
                Check($"!IsRoundChart({flat})", !SampleChartFiller.IsRoundChart(flat), null);
            }
        }

        private static void SampleDataCharts()
        {
            var types = SampleTypeModel.FromSources(
                "using System.Collections.Generic; using Microsoft.UI.Xaml;\n" +
                "namespace App1 {\n" +
                "public sealed partial class ChartsPage {\n" +
                "  public string[] Months { get; } = [\"Jan\", \"Feb\", \"Mar\"];\n" +
                "  public double[] Profits { get; } = new[] { 1.5, 2, 3.25 };\n" +
                "  public List<double> Coded { get; } = new();\n" +
                "  public List<string> Regions { get; } = new();\n" +
                "  public bool ShowTrend { get; set; }\n" +
                "  public bool ShowLive { get; set; }\n" +
                "  public bool ShowInit { get; set; } = true;\n" +
                "  public Visibility HiddenVis { get; } = Visibility.Collapsed;\n" +
                "  public bool ShowLabel { get; set; }\n" +
                "  public ChartsPage() { ShowLive = Compute(); Coded.Add(1); }\n" +
                "}\n" +
                "}");
            var fixups = new List<ChartFixup>();
            var xaml = Doc(
                "<StackPanel>" +
                "<charts:Chart x:Name=\"R1\" Visibility=\"{x:Bind ShowInit}\">" +
                "<charts:Chart.Data>" +
                "<charts:Samples x:Name=\"Month\" ItemsSource=\"{x:Bind Months}\" />" +
                "<charts:Samples x:Name=\"Profit\" ItemsSource=\"{x:Bind Profits}\" />" +
                "<charts:Samples ItemsSource=\"{x:Bind Coded}\" />" +
                "<charts:Samples x:Name=\"Region\" ItemsSource=\"{x:Bind Regions}\" />" +
                "</charts:Chart.Data>" +
                "<charts:Chart.Axes><charts:CategoryAxis x:Name=\"MonthX\" /><charts:LinearAxis x:Name=\"ProfitY\" /></charts:Chart.Axes>" +
                "<charts:Chart.Series><charts:LineSeries x:Name=\"Line\" XAxis=\"{x:Bind MonthX}\" YAxis=\"{x:Bind ProfitY}\" " +
                "XValues=\"{x:Bind Month}\" YValues=\"{x:Bind Profit}\" Title=\"{x:Bind Missing}\" />" +
                "<charts:LineSeries XValues=\"{x:Bind Month}\" />" +
                "</charts:Chart.Series></charts:Chart>" +
                "<charts:Chart x:Name=\"Trend\" Visibility=\"{x:Bind ShowTrend}\" />" +
                "<charts:Chart x:Name=\"Live\" Visibility=\"{x:Bind ShowLive}\" />" +
                "<charts:Chart x:Name=\"Hidden\" Visibility=\"{x:Bind HiddenVis}\" />" +
                "<charts:Chart x:Name=\"Conv\" Visibility=\"{x:Bind ShowTrend, Converter={StaticResource C}}\" />" +
                "<TextBlock x:Name=\"Label\" Visibility=\"{x:Bind ShowLabel}\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.ChartsPage\" xmlns:charts=\"using:Microsoft.UI.Xaml.Controls.Charts\"");
            var r = XDocument.Parse(XamlCleaner.Clean(xaml, sampleData: true, sampleTypes: types, chartFixups: fixups)).Root!;
            ChartFixup? Fix(string element, string prop) => fixups.FirstOrDefault(f => f.Element == element && f.Property == prop);

            Eq("axis reference -> fixup", "MonthX", Fix("Line", "XAxis")?.RefName);
            Eq("samples reference -> fixup", "Profit", Fix("Line", "YValues")?.RefName);
            Check("reference attributes dropped", Attr(Named(r, "Line"), "XAxis") is null && Attr(Named(r, "Line"), "YValues") is null);
            Check("non-reference scalar falls through (dropped/placeholdered, not a fixup)", Fix("Line", "Title") is null);
            var month = Fix("Month", "ItemsSource");
            Check("string[] literal kept", month is { Numeric: false } && string.Join(",", month.Values!) == "Jan,Feb,Mar", string.Join(",", month?.Values ?? []));
            var profit = Fix("Profit", "ItemsSource");
            Check("double[] literal kept", profit is { Numeric: true } && string.Join(",", profit.Values!) == "1.5,2,3.25", string.Join(",", profit?.Values ?? []));
            Check("samples ItemsSource attribute dropped", Attr(Named(r, "Month"), "ItemsSource") is null);
            var coded = fixups.FirstOrDefault(f => f.Element.StartsWith("__wxpChart", StringComparison.Ordinal) && f.Property == "ItemsSource");
            Check("unnamed samples gets a generated name", coded is not null && Named(r, coded.Element) is { Name.LocalName: "Samples" }, coded?.Element);
            Check("code-filled List<double> -> typed wave", coded is { Numeric: true } && coded.Values!.Count == SamplePlanner.ChartPoints);
            var region = Fix("Region", "ItemsSource");
            Check("List<string> -> month categories", region is { Numeric: false } && region.Values!.Count == SamplePlanner.ChartPoints && region.Values[0] == "Jan", string.Join(",", region?.Values ?? []));
            var unnamedSeries = fixups.Where(f => f.Element.StartsWith("__wxpChart", StringComparison.Ordinal) && f.Property == "XValues").ToList();
            Check("unnamed series reference gets its own generated name", unnamedSeries.Count == 1 && unnamedSeries[0].Element != coded?.Element);

            Eq("bool with true initializer -> Visible", "Visible", Attr(Named(r, "R1"), "Visibility"));
            Eq("never-assigned bool -> Collapsed (default false)", "Collapsed", Attr(Named(r, "Trend"), "Visibility"));
            Eq("bool assigned in code -> shown", "Visible", Attr(Named(r, "Live"), "Visibility") ?? "Visible");
            Eq("Visibility.Collapsed initializer", "Collapsed", Attr(Named(r, "Hidden"), "Visibility"));
            Check("converter -> not planned as hidden", Attr(Named(r, "Conv"), "Visibility") != "Collapsed", Attr(Named(r, "Conv"), "Visibility"));
            Eq("non-chart Visibility follows its never-assigned bool", "Collapsed", Attr(Named(r, "Label"), "Visibility"));

            var noSample = new List<ChartFixup>();
            XamlCleaner.Clean(xaml, sampleData: false, sampleTypes: types, chartFixups: noSample);
            Check("sample data off -> no fixups", noSample.Count == 0, noSample.Count.ToString());

            var noTypes = new List<ChartFixup>();
            XamlCleaner.Clean(Doc(
                "<charts:Chart><charts:Chart.Data><charts:Samples x:Name=\"X\" ItemsSource=\"{x:Bind Xs}\" /><charts:Samples x:Name=\"Y\" ItemsSource=\"{x:Bind Ys}\" /></charts:Chart.Data>" +
                "<charts:Chart.Axes><charts:CategoryAxis x:Name=\"Cat\" /></charts:Chart.Axes>" +
                "<charts:Chart.Series><charts:BarSeries XAxis=\"{x:Bind Cat}\" XValues=\"{x:Bind X}\" YValues=\"{x:Bind Y}\" /></charts:Chart.Series></charts:Chart>",
                rootAttrs: "xmlns:charts=\"using:Microsoft.UI.Xaml.Controls.Charts\""), sampleData: true, chartFixups: noTypes);
            Check("untyped samples on a category axis -> month labels", noTypes.FirstOrDefault(f => f.Element == "X") is { Numeric: false } x && x.Values![0] == "Jan");
            Check("untyped Y samples -> numbers", noTypes.FirstOrDefault(f => f.Element == "Y") is { Numeric: true });

            Check("series values deterministic", SamplePlanner.ChartSeriesValues("A").SequenceEqual(SamplePlanner.ChartSeriesValues("A")));
            Check("series values in 20..80", SamplePlanner.ChartSeriesValues("B").All(v => v is >= 20 and <= 80));
            var pinned = SamplePlanner.ChartSeriesValues("C", 30, 94, 100);
            Check("series values scale into a pinned range", pinned.Length == 30 && pinned.All(v => v is >= 94 and <= 100), string.Join(",", pinned));
            var twelve = SamplePlanner.ChartSeriesValues("D", 12);
            var line = SamplePlanner.ChartSeriesValues("D", SamplePlanner.ChartLinePoints);
            Check("12 and 24 points trace the same wave", twelve[0] == line[0] && twelve[^1] == line[^1]);
            Check("twelve month categories", string.Join(",", SamplePlanner.ChartCategories()) == "Jan,Feb,Mar,Apr,May,Jun,Jul,Aug,Sep,Oct,Nov,Dec");
        }

        private static void SampleDataObjects()
        {
            var types = SampleTypeModel.FromSources(
                "using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class MainPage { public List<Order> Orders { get; } = new(); }\n" +
                "public class Order { public string Customer { get; set; } public Order Parent { get; set; } }\n" +
                "public class Tile { public Order Item { get; set; } public string Caption { get; set; } }\n" +
                "public class Outer { public class Inner { } }\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<local:Tile x:Name=\"PageTile\" Item=\"{x:Bind Orders}\" />" +
                "<ListView x:Name=\"List\" ItemsSource=\"{x:Bind Orders}\"><ListView.ItemTemplate>" +
                "<DataTemplate x:DataType=\"local:Order\"><StackPanel>" +
                "<local:Tile x:Name=\"Whole\" Item=\"{x:Bind Mode=OneWay}\" />" +
                "<local:Tile x:Name=\"Member\" Item=\"{x:Bind Parent}\" />" +
                "<local:Tile x:Name=\"Call\" Item=\"{x:Bind Pick(Parent)}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.MainPage\" xmlns:local=\"using:App1\""), sample: true, types: types);
            Eq("template whole-row object binding -> {Binding}", "{Binding}", Attr(Named(r, "Whole"), "Item"));
            Eq("template member object binding -> {Binding path}", "{Binding Parent}", Attr(Named(r, "Member"), "Item"));
            Check("template function object binding dropped", Attr(Named(r, "Call"), "Item") is null, Attr(Named(r, "Call"), "Item"));
            Check("page-level object binding dropped", Attr(Named(r, "PageTile"), "Item") is null, Attr(Named(r, "PageTile"), "Item"));
            var tag = Attr(Named(r, "List"), "Tag") ?? "";
            Check("list marker names the item type", tag.Contains("\"type\":\"App1.Order\"") && tag.Contains("\"rows\":["), tag);
            var rows = SampleListFiller.BuildRows(tag[SampleListFiller.TagPrefix.Length..], 3, out var label, out var typeName);
            Check("typed payload parses", label == "Orders" && typeName == "App1.Order" && rows.Count == 3, $"{label} {typeName} {rows.Count}");
            Eq("nested type reflection name", "App1.Outer+Inner", SamplePlanner.ReflectionName(types.FindType("App1.Outer.Inner")!));

            Check("resolve type across loaded assemblies", SampleObjects.ResolveType(typeof(Fixtures.Asset).FullName!) == typeof(Fixtures.Asset));
            var row = new Dictionary<string, object> { ["Code"] = "AB-123" };
            var assets = Enumerable.Range(0, 3).Select(i => SampleObjects.Create(typeof(Fixtures.Asset), i == 0 ? row : null, i) as Fixtures.Asset).ToList();
            var p0 = assets[0]!;
            Eq("row string wins", "AB-123", p0.Code);
            Eq("generated identifier by name", "C-1042", assets[1]!.Code);
            Check("init int generated", p0.Uses > 0, p0.Uses.ToString());
            Eq("type's own default kept", "Standard", p0.Tier);
            Check("enum varies by row", p0.State == Fixtures.AssetState.Healthy && assets[1]!.State == Fixtures.AssetState.Attention, $"{p0.State} {assets[1]!.State}");
            Check("DateTime generated", p0.LastSeen != default, p0.LastSeen.ToString("o"));
            Check("nested object via parameterized ctor", p0.Part is { Serial: "Serial", Hours: > 0 }, p0.Part?.Serial);
            Check("list property generated", p0.Notes is { Count: 3 } && p0.Notes[0].Length > 0 && p0.Notes[0] != p0.Notes[1], string.Join(",", p0.Notes ?? new()));
            Check("get-only collection filled", p0.Spares.Count == 3);
            Check("throwing ctor -> null, no throw", SampleObjects.Create(typeof(Fixtures.Exploding), null, 0) is null);

            var types2 = SampleTypeModel.FromSources(
                "namespace App1 {\n" +
                "public sealed partial class MainPage { public MainPage() { Coded.ItemsSource = Unknown.Wrap(null); } }\n" +
                "public class Order { public string Customer { get; set; } }\n" +
                "}");
            const string Tmpl = "<DataTemplate x:DataType=\"local:Order\"><TextBlock Text=\"{x:Bind Customer}\" /></DataTemplate>";
            var u = CleanRoot(Doc(
                "<StackPanel>" +
                $"<ListView x:Name=\"Coded\"><ListView.ItemTemplate>{Tmpl}</ListView.ItemTemplate></ListView>" +
                $"<ListView x:Name=\"Unbound\"><ListView.ItemTemplate>{Tmpl}</ListView.ItemTemplate></ListView>" +
                $"<ListView x:Name=\"Inline\"><ListView.ItemTemplate>{Tmpl}</ListView.ItemTemplate><ListViewItem /></ListView>" +
                "<ListView x:Name=\"Untyped\" />" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.MainPage\" xmlns:local=\"using:App1\""), sample: true, types: types2);
            var coded = Attr(Named(u, "Coded"), "Tag") ?? "";
            Check("code-behind source of unknown type -> rows typed by template", coded.Contains("\"type\":\"App1.Order\"") && coded.Contains("\"Customer\""), coded);
            var unbound = Attr(Named(u, "Unbound"), "Tag") ?? "";
            Check("no ItemsSource -> rows typed by template", unbound.StartsWith(SampleListFiller.TagPrefix + "Unbound|", StringComparison.Ordinal) && unbound.Contains("\"type\":\"App1.Order\""), unbound);
            Check("inline items left alone", Attr(Named(u, "Inline"), "Tag") is null, Attr(Named(u, "Inline"), "Tag"));
            Check("untyped list left alone", Attr(Named(u, "Untyped"), "Tag") is null, Attr(Named(u, "Untyped"), "Tag"));
        }

        private static void BindParsing()
        {
            Check("positional path", XamlCleaner.TryParseBind("{x:Bind Vm.Name, Mode=OneWay}", out var p, out var n) && p == "Vm.Name" && n["Mode"] == "OneWay");
            Check("Path= named", XamlCleaner.TryParseBind("{x:Bind Path=Vm.Name}", out p, out _) && p == "Vm.Name");
            Check("quoted value with comma and escaped quote",
                XamlCleaner.TryParseBind(@"{x:Bind Name, FallbackValue='it\'s, ok'}", out _, out n) && n["FallbackValue"] == "it's, ok",
                n.TryGetValue("FallbackValue", out var fv) ? fv : "<missing>");
            Check("nested braces in a named arg",
                XamlCleaner.TryParseBind("{x:Bind Name, Converter={StaticResource C}}", out p, out n) && p == "Name" && n["Converter"] == "{StaticResource C}");
            Check("function call path with commas", XamlCleaner.TryParseBind("{x:Bind Fmt(A, B), Mode=OneWay}", out p, out _) && p == "Fmt(A, B)");
            Check("empty binding parses with null path", XamlCleaner.TryParseBind("{x:Bind}", out p, out _) && p is null);
            Check("second positional argument rejected", !XamlCleaner.TryParseBind("{x:Bind A, B}", out _, out _));
            Check("unbalanced rejected", !XamlCleaner.TryParseBind("{x:Bind Fmt(A}", out _, out _));
            Check("not a markup extension rejected", !XamlCleaner.TryParseBind("Hello", out _, out _));

            Eq("label: simple", "{Name}", XamlCleaner.BindPathLabel("Name"));
            Eq("label: dotted -> last segment", "{Name}", XamlCleaner.BindPathLabel("Vm.User.Name"));
            Eq("label: indexer stripped", "{Items}", XamlCleaner.BindPathLabel("Vm.Items[0]"));
            Eq("label: leading cast stripped", "{Title}", XamlCleaner.BindPathLabel("(local:Item)Data.Title"));
            Eq("label: function", "Format(…)", XamlCleaner.BindPathLabel("Helpers.Format(Value)"));
            Eq("label: bare attached path -> null", null, XamlCleaner.BindPathLabel("(Grid.Row)"));
            Eq("label: null -> null", null, XamlCleaner.BindPathLabel(null));
            Eq("label: whitespace -> null", null, XamlCleaner.BindPathLabel("  "));
        }

        // ------------------------------------------------------------ R3

        private static void Rule3()
        {
            var r = CleanRoot(Doc(
                "<Page.Resources><DataTemplate x:Key=\"T\" x:DataType=\"x:String\"><TextBlock x:Phase=\"1\" /></DataTemplate></Page.Resources>" +
                "<Grid x:Name=\"G\" x:FieldModifier=\"public\" x:Load=\"False\" x:DeferLoadStrategy=\"Lazy\" x:Uid=\"Greeting\" />",
                rootAttrs: "x:ClassModifier=\"internal\""));
            var g = Named(r, "G")!;
            foreach (var d in new[] { "FieldModifier", "Load", "DeferLoadStrategy", "Uid" })
            {
                Check($"x:{d} removed", g.Attribute(X + d) is null);
            }
            Check("x:ClassModifier removed", r.Attribute(X + "ClassModifier") is null);
            Check("x:DataType removed", First(r, "DataTemplate")!.Attribute(X + "DataType") is null);
            Check("x:Phase removed", First(r, "TextBlock")!.Attribute(X + "Phase") is null);
            Check("x:Name kept", g.Attribute(X + "Name") is not null);
            Eq("x:Key kept", "T", (string?)First(r, "DataTemplate")!.Attribute(X + "Key"));

            // Rule 3a (BB-071): x:Uid strings from the project's .resw.
            var strings = new Dictionary<string, string>
            {
                ["Title.Text"] = "Localized title",
                ["Go.Content"] = "{Start}",
                ["Go.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"] = "Start button",
                ["Go.NotAProperty"] = "x",
                ["Inline.Text"] = "ignored",
            };
            var u = XDocument.Parse(XamlCleaner.Clean(Doc(
                "<StackPanel><TextBlock x:Name=\"T\" x:Uid=\"Title\" Text=\"Design text\" />" +
                "<Button x:Name=\"B\" x:Uid=\"/Other/Go\" /><TextBlock x:Name=\"I\" x:Uid=\"Inline\">inline</TextBlock></StackPanel>"),
                uidStrings: f => f == "Resources" || f == "Other" ? strings : null)).Root!;
            Eq("x:Uid string overrides markup", "Localized title", Attr(Named(u, "T"), "Text"));
            Eq("x:Uid=\"/File/Key\" reads that file; '{' escaped", "{}{Start}", Attr(Named(u, "B"), "Content"));
            Check("x:Uid attached and unknown properties skipped", Attr(Named(u, "B"), "NotAProperty") is null &&
                !Named(u, "B")!.Attributes().Any(a => a.Name.LocalName.Contains("AutomationProperties")));
            Check("x:Uid skipped when inline text sets the content", Attr(Named(u, "I"), "Text") is null);
            Check("x:Uid removed after applying", Named(u, "T")!.Attribute(X + "Uid") is null);

            var proj = Path.Combine(Path.GetTempPath(), "uid-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(Path.Combine(proj, "Strings", "fr-FR"));
            Directory.CreateDirectory(Path.Combine(proj, "Strings", "de-DE"));
            File.WriteAllText(Path.Combine(proj, "App.csproj"), "<Project><PropertyGroup><DefaultLanguage>fr-FR</DefaultLanguage></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(proj, "Strings", "fr-FR", "Resources.resw"), "<root><data name=\"Title.Text\"><value>Bonjour</value></data></root>");
            File.WriteAllText(Path.Combine(proj, "Strings", "de-DE", "Resources.resw"), "<root><data name=\"Title.Text\"><value>Hallo</value></data></root>");
            File.WriteAllText(Path.Combine(proj, "MainPage.xaml"), "<Page/>");
            try
            {
                var found = UidStrings.For(Path.Combine(proj, "MainPage.xaml"));
                Eq("resw: project DefaultLanguage", "Bonjour", found?.Get("Resources")?["Title.Text"]);
                Check("resw: missing file -> null", found?.Get("Nope") is null);
            }
            finally
            {
                Directory.Delete(proj, true);
            }
        }

        // ------------------------------------------------------------ R4

        private static void Rule4()
        {
            var r = CleanRoot(Doc(
                "<StackPanel x:Name=\"Panel\" Loaded=\"OnLoaded\" SizeChanged=\"OnSize\" UIElement.Tapped=\"OnTap\" Grid.Row=\"1\">" +
                "<Button x:Name=\"Btn\" Click=\"OnClick\" Content=\"Go\" />" +
                "<TextBox x:Name=\"Box\" TextChanged=\"OnText\" Text=\"Hi\" />" +
                "<f:Widget x:Name=\"Widget\" Closed=\"yes\" Pinged=\"OnPing\" Loaded=\"OnLoaded\" />" +
                "<bad:Unknown x:Name=\"Unknown\" Click=\"OnClick\" Foo=\"bar\" Closed=\"x\" />" +
                "</StackPanel>"));
            var panel = Named(r, "Panel");
            Check("Loaded removed", Attr(panel, "Loaded") is null);
            Check("SizeChanged removed", Attr(panel, "SizeChanged") is null);
            Check("attached event (UIElement.Tapped) removed", Attr(panel, "UIElement.Tapped") is null);
            Eq("attached property (Grid.Row) kept", "1", Attr(panel, "Grid.Row"));
            Check("Button.Click removed", Attr(Named(r, "Btn"), "Click") is null);
            Eq("Button.Content kept", "Go", Attr(Named(r, "Btn"), "Content"));
            Check("TextBox.TextChanged removed", Attr(Named(r, "Box"), "TextChanged") is null);
            Eq("TextBox.Text kept", "Hi", Attr(Named(r, "Box"), "Text"));

            var w = Named(r, "Widget");
            Eq("custom type: property named like a curated event kept", "yes", Attr(w, "Closed"));
            Check("custom type: own event removed via reflection", Attr(w, "Pinged") is null);
            Check("custom type: inherited event removed", Attr(w, "Loaded") is null);

            var u = Named(r, "Unknown");
            Check("unresolved type: curated event removed", Attr(u, "Click") is null);
            Check("unresolved type: curated name removed even if a property (documented trade-off)", Attr(u, "Closed") is null);
            Eq("unresolved type: other attribute kept", "bar", Attr(u, "Foo"));
        }

        // ------------------------------------------------------------ R5

        private static void Rule5()
        {
            var raw = Doc(
                "<d:DesignProperties><Grid /></d:DesignProperties>" +
                "<StackPanel d:DesignWidth=\"50\" d:DataContext=\"{d:DesignInstance Type=local:Vm}\" d:LayoutOverrides=\"Width\">" +
                "<TextBlock x:Name=\"T1\" d:Text=\"Sample\" />" +
                "<TextBlock x:Name=\"T2\" Text=\"Real\" d:Text=\"Sample\" />" +
                "<TextBlock x:Name=\"T3\" d:Text=\"{d:DesignData Foo}\" />" +
                "<TextBlock x:Name=\"T4\" d:NotAProperty=\"1\" />" +
                "</StackPanel>",
                rootAttrs: "d:DesignWidth=\"800\" d:DesignHeight=\"600\" Height=\"100\"");
            var text = XamlCleaner.Clean(raw);
            var r = XDocument.Parse(text).Root!;
            Check("mc:Ignorable removed", !r.Attributes().Any(a => a.Name.NamespaceName.Contains("markup-compatibility")));
            Check("no d: attributes or elements remain",
                !r.DescendantsAndSelf().Any(e => e.Name.NamespaceName.Contains("expression/blend") ||
                                                  e.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName.Contains("expression/blend"))));
            Check("d:/mc: namespace declarations removed", !text.Contains("expression/blend") && !text.Contains("markup-compatibility"), text);
            Eq("root d:DesignWidth -> Width", "800", Attr(r, "Width"));
            Eq("root d:DesignHeight does not overwrite Height", "100", Attr(r, "Height"));
            var sp = First(r, "StackPanel")!;
            Check("non-root d:DesignWidth not mapped", Attr(sp, "Width") is null);
            Check("d:DataContext DesignInstance not promoted", Attr(sp, "DataContext") is null);
            Check("d:LayoutOverrides (not a property) not promoted", Attr(sp, "LayoutOverrides") is null);
            Eq("d:Text -> Text", "Sample", Attr(Named(r, "T1"), "Text"));
            Eq("d:Text replaces a real Text", "Sample", Attr(Named(r, "T2"), "Text"));
            Check("d:Text with design extension not promoted", Attr(Named(r, "T3"), "Text") is null);
            Check("d:NotAProperty not promoted", Attr(Named(r, "T4"), "NotAProperty") is null);
            Check("design elements removed", First(r, "DesignProperties") is null);

            var sized = new HashSet<string>();
            XamlCleaner.Clean(raw, designSizedRoot: sized);
            Check("design size: d:DesignWidth reported as design-only", sized.Contains("Width"));
            Check("design size: real Height not reported", !sized.Contains("Height"));
            sized.Clear();
            XamlCleaner.Clean(Doc("<Grid />", rootAttrs: "d:Width=\"300\" d:Height=\"500\""), designSizedRoot: sized);
            Check("design size: d:Width/d:Height reported", sized.SetEquals(new[] { "Width", "Height" }));
            sized.Clear();
            XamlCleaner.Clean(Doc("<Grid />", rootAttrs: "Width=\"300\" Height=\"500\""), designSizedRoot: sized);
            Check("design size: real Width/Height not reported", sized.Count == 0);

            // d: values win over any real value, and only apply with design values on.
            var wins = Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"B\" Text=\"{Binding Name}\" d:Text=\"Bound\" />" +
                "<TextBlock x:Name=\"R\" Foreground=\"{StaticResource NoSuchKey}\" d:Foreground=\"Red\" />" +
                "<TextBlock x:Name=\"V\" Visibility=\"Collapsed\" d:Visibility=\"Visible\" />" +
                "<TextBlock x:Name=\"Plain\" Text=\"Real\" />" +
                "</StackPanel>",
                rootAttrs: "Width=\"300\" d:Width=\"500\" d:DesignHeight=\"700\"");
            var missingKeys = new HashSet<string>();
            var promoted = new HashSet<string>();
            sized.Clear();
            var w = XDocument.Parse(XamlCleaner.Clean(wins, isKnownResourceKey: _ => false, missingResourceKeys: missingKeys, designSizedRoot: sized, designPromotions: promoted)).Root!;
            Eq("d:Text replaces a {Binding}", "Bound", Attr(Named(w, "B"), "Text"));
            Eq("d:Foreground replaces a {StaticResource}", "Red", Attr(Named(w, "R"), "Foreground"));
            Check("replaced resource reference isn't reported missing", missingKeys.Count == 0, string.Join(",", missingKeys));
            Eq("d:Visibility replaces Visibility", "Visible", Attr(Named(w, "V"), "Visibility"));
            Eq("element without d: keeps its value", "Real", Attr(Named(w, "Plain"), "Text"));
            Eq("root d:Width replaces Width", "500", Attr(w, "Width"));
            Check("root d:Width reported as design size", sized.Contains("Width"));
            Check("promotions recorded", promoted.Contains("TextBlock.Text") && promoted.Contains("TextBlock.Foreground"), string.Join(",", promoted));

            promoted.Clear();
            var off = XDocument.Parse(XamlCleaner.Clean(wins, designValues: false, designPromotions: promoted)).Root!;
            Eq("design values off: {Binding} kept", "{Binding Name}", Attr(Named(off, "B"), "Text"));
            Eq("design values off: Visibility kept", "Collapsed", Attr(Named(off, "V"), "Visibility"));
            Check("design values off: no d: attributes remain",
                !off.DescendantsAndSelf().Any(e => e.Attributes().Any(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName.Contains("expression/blend"))));
            Eq("design values off: root d:Width still sizes", "500", Attr(off, "Width"));
            Eq("design values off: root d:DesignHeight still sizes", "700", Attr(off, "Height"));
            Check("design values off: only root size promoted", promoted.Count == 1 && promoted.All(p => p.EndsWith(".Width")), string.Join(",", promoted));
        }

        // ------------------------------------------------------------ R6

        private static void Rule6()
        {
            var missing = new HashSet<string>();
            var r = CleanRoot(Doc(
                "<Page.Resources><SolidColorBrush x:Key=\"Local\" Color=\"Red\" /></Page.Resources>" +
                "<StackPanel>" +
                "<Border x:Name=\"InDoc\" Background=\"{StaticResource Local}\" />" +
                "<Border x:Name=\"InApp\" Background=\"{ThemeResource AppBrush}\" />" +
                "<Border x:Name=\"Missing\" Background=\"{StaticResource Nope}\" />" +
                "<Border x:Name=\"Named\" Background=\"{ThemeResource ResourceKey=AlsoNope}\" />" +
                "<TextBlock x:Name=\"Text\" Text=\"{StaticResource Greeting}\" />" +
                "</StackPanel>"),
                known: k => k == "AppBrush", missing: missing);
            Eq("document key kept", "{StaticResource Local}", Attr(Named(r, "InDoc"), "Background"));
            Eq("app-scope key kept", "{ThemeResource AppBrush}", Attr(Named(r, "InApp"), "Background"));
            Check("unknown key dropped", Attr(Named(r, "Missing"), "Background") is null);
            Check("ResourceKey= form dropped", Attr(Named(r, "Named"), "Background") is null);
            Check("sample off: missing text resource dropped", Attr(Named(r, "Text"), "Text") is null);
            Check("missing keys reported (incl. ResourceKey= form)",
                missing.SetEquals(new[] { "Nope", "AlsoNope", "Greeting" }), string.Join(",", missing));

            var r2 = CleanRoot(Doc("<TextBlock x:Name=\"T\" Text=\"{StaticResource Greeting}\" />"), sample: true);
            Eq("sample on: missing text resource -> {Key} placeholder", "{}{Greeting}", Attr(Named(r2, "T"), "Text"));
            Check("null missing-set tolerated", Attr(Named(CleanRoot(Doc("<Border x:Name=\"B\" Background=\"{StaticResource Z}\" />")), "B"), "Background") is null);

            // A resource entry with only x:Name is keyed by its name (ItemsRepeater pages: <StackLayout x:Name=…>).
            var missing3 = new HashSet<string>();
            var rn = CleanRoot(Doc(
                "<Page.Resources><StackLayout x:Name=\"VStack\" /></Page.Resources>" +
                "<StackPanel><ItemsRepeater x:Name=\"Rep\" Layout=\"{StaticResource VStack}\" />" +
                "<Border x:Name=\"NotRes\" /><Border x:Name=\"Ref\" Tag=\"{StaticResource NotRes}\" /></StackPanel>"),
                missing: missing3);
            Eq("x:Name-only resource kept", "{StaticResource VStack}", Attr(Named(rn, "Rep"), "Layout"));
            Check("x:Name of a non-resource element is not a key", Attr(Named(rn, "Ref"), "Tag") is null && missing3.SetEquals(new[] { "NotRes" }), string.Join(",", missing3));

            // Rule 8: a Setter left without a value by Rule 6 is dropped (it would fail the whole document).
            var r3 = CleanRoot(Doc(
                "<Page.Resources><Style x:Key=\"S\" TargetType=\"Button\">" +
                "<Setter Property=\"CornerRadius\" Value=\"{StaticResource Nope}\" />" +
                "<Setter Property=\"Padding\" Value=\"4\" />" +
                "<Setter Property=\"Template\"><Setter.Value><ControlTemplate /></Setter.Value></Setter>" +
                "</Style></Page.Resources><Grid />"), sample: true);
            var props = r3.Descendants().Where(e => e.Name.LocalName == "Setter").Select(e => Attr(e, "Property")).ToList();
            Eq("valueless Setter dropped; others kept", "Padding,Template", string.Join(",", props));

            // BB TX4: the same for a conditional-namespace Setter.
            var r4 = CleanRoot(Doc(
                "<Page.Resources><Style x:Key=\"S\" TargetType=\"Button\">" +
                "<c8:Setter Property=\"CornerRadius\" Value=\"{StaticResource Nope}\" />" +
                "<c8:Setter Property=\"Padding\" Value=\"4\" />" +
                "</Style></Page.Resources><Grid />",
                rootAttrs: "xmlns:c8=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation?IsApiContractPresent(Windows.Foundation.UniversalApiContract,8)\""),
                sample: true);
            Eq("conditional-namespace valueless Setter dropped", "Padding",
                string.Join(",", r4.Descendants().Where(e => e.Name.LocalName == "Setter").Select(e => Attr(e, "Property"))));

            // BB TX1: a custom mc:Ignorable prefix's elements and attributes go with mc:Ignorable itself.
            var r5 = CleanRoot(Doc(
                "<Grid xmlns:ignore=\"http://example.com/tooling\" mc:Ignorable=\"ignore\" ignore:Hint=\"x\"><ignore:Note /><TextBlock x:Name=\"T\" ignore:Tag=\"y\" Text=\"hi\" /></Grid>"));
            Check("custom ignorable elements/attributes dropped",
                !r5.DescendantsAndSelf().Any(e => e.Name.NamespaceName == "http://example.com/tooling" ||
                    e.Attributes().Any(a => a.Name.NamespaceName == "http://example.com/tooling" || a.Value == "http://example.com/tooling")));
            Eq("custom ignorable: real content kept", "hi", Attr(Named(r5, "T"), "Text"));
        }

        // ------------------------------------------------------------ R7

        private static readonly Func<string, bool> GoodOnly = n => n.StartsWith("Good.", StringComparison.Ordinal);

        private static void Rule7()
        {
            var raw = Doc(
                "<Grid x:Name=\"Host\">" +
                "<bad:Chart x:Name=\"C\" Grid.Row=\"2\" Grid.Column=\"1\" Width=\"120\" Margin=\"4\" Foo=\"x\" bad:Ext.Prop=\"y\"><TextBlock /></bad:Chart>" +
                "<good:Card x:Name=\"Kept\" />" +
                "<good:CameraPreview x:Name=\"Cam\" />" +
                "<good:Thrower x:Name=\"Thrower\" />" +
                "<good:Other x:Name=\"BySimpleName\" />" +
                "<bad:Interaction.Behaviors><bad:Behavior /></bad:Interaction.Behaviors>" +
                "<bad:Outer x:Name=\"Outer\"><bad:Inner x:Name=\"Inner\" /></bad:Outer>" +
                "</Grid>");
            var r = CleanRoot(raw, provider: GoodOnly, force: new HashSet<string> { "Good.Thrower", "Other" });

            var c = Named(r, "C")!;
            Eq("unmapped custom -> Border placeholder", Pres + "Border", c.Name.ToString());
            Eq("placeholder tagged", XamlCleaner.PlaceholderTag, Attr(c, "Tag"));
            Eq("placeholder labelled with type name", "Chart", Attr(c.Element(Pres + "TextBlock"), "Text"));
            Eq("placeholder keeps Grid.Row", "2", Attr(c, "Grid.Row"));
            Eq("placeholder keeps Grid.Column", "1", Attr(c, "Grid.Column"));
            Eq("placeholder keeps Width", "120", Attr(c, "Width"));
            Eq("placeholder keeps Margin", "4", Attr(c, "Margin"));
            Check("placeholder drops custom properties", Attr(c, "Foo") is null && !c.Attributes().Any(a => a.Name.NamespaceName == "using:Bad"));
            Check("placeholder drops original children", c.Elements().Count() == 1);

            Eq("provider-mapped custom kept", "{using:Good}Card", Named(r, "Kept")?.Name.ToString());
            Eq("pre-swap list (CameraPreview) forced even when mapped", Pres + "Border", Named(r, "Cam")?.Name.ToString());
            Eq("forcePlaceholderTypes full name", Pres + "Border", Named(r, "Thrower")?.Name.ToString());
            Eq("forcePlaceholderTypes simple name", Pres + "Border", Named(r, "BySimpleName")?.Name.ToString());
            Check("unmapped-owner property element removed", First(r, "Interaction.Behaviors") is null && First(r, "Behavior") is null);
            Check("nested unmapped: outer replaced, inner gone with it",
                Named(r, "Outer")?.Name == Pres + "Border" && Named(r, "Inner") is null);

            var off = CleanRoot(raw);
            Eq("no provider: Rule 7 is a no-op", "{using:Bad}Chart", Named(off, "C")?.Name.ToString());

            var throwing = CleanRoot(raw, provider: _ => throw new InvalidOperationException("boom"));
            Eq("throwing provider treated as mapped (kept)", "{using:Bad}Chart", Named(throwing, "C")?.Name.ToString());

            // Safety-net backstop: the wildcard retires every custom element but keeps custom resource
            // entries (a converter) and framework elements.
            var all = CleanRoot(Doc(
                "<Grid x:Name=\"Host\"><Grid.Resources><good:Conv x:Key=\"K\" /></Grid.Resources>" +
                "<good:Card x:Name=\"Mapped\" /><TextBlock x:Name=\"Fw\" /></Grid>"),
                provider: GoodOnly, force: new HashSet<string> { XamlCleaner.ForceAllCustomTypes });
            Eq("wildcard force: mapped custom -> placeholder", Pres + "Border", Named(all, "Mapped")?.Name.ToString());
            Check("wildcard force: custom resource entry kept", First(all, "Conv") is not null);
            Eq("wildcard force: framework element kept", Pres + "TextBlock", Named(all, "Fw")?.Name.ToString());

            var clr = CleanRoot(Doc("<legacy:Gauge x:Name=\"G\" xmlns:legacy=\"clr-namespace:Bad.Legacy;assembly=Bad\" />"),
                provider: n => n != "Bad.Legacy.Gauge");
            Eq("clr-namespace: custom type resolved by full name", Pres + "Border", Named(clr, "G")?.Name.ToString());

            // Unmapped-type report (drives the extension's "project not built" hint): every custom type the
            // provider can't map, including forced and property-element owners; mapped+forced types excluded.
            var unmapped = new SortedSet<string>(StringComparer.Ordinal);
            XamlCleaner.Clean(raw, providerMapsFullName: GoodOnly, forcePlaceholderTypes: new HashSet<string> { "Good.Thrower", "Other" }, unmappedTypes: unmapped);
            Eq("unmappedTypes: only provider-unmappable types", "Bad.Chart,Bad.Interaction,Bad.Outer", string.Join(",", unmapped));
            var none = new SortedSet<string>(StringComparer.Ordinal);
            XamlCleaner.Clean(Doc("<Grid><good:Card /></Grid>"), providerMapsFullName: GoodOnly, unmappedTypes: none);
            Check("unmappedTypes: empty when everything maps", none.Count == 0, string.Join(",", none));

            // Forced-placeholder report (F04): mapped types placeholdered anyway are named, unmapped ones aren't.
            var forced = new SortedSet<string>(StringComparer.Ordinal);
            XamlCleaner.Clean(raw, providerMapsFullName: GoodOnly, forcePlaceholderTypes: new HashSet<string> { "Good.Thrower", "Other" }, forcedTypes: forced);
            Eq("forcedTypes: mapped but placeholdered", "Good.CameraPreview,Good.Other,Good.Thrower", string.Join(",", forced));
        }

        private static void Rule1cDictionaries()
        {
            var root = Path.Combine(Path.GetTempPath(), "wxp-r1c-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "Pages"));
                Directory.CreateDirectory(Path.Combine(root, "Themes"));
                File.WriteAllText(Path.Combine(root, "App.csproj"), "<Project />");
                var page = Path.Combine(root, "Pages", "P.xaml");
                File.WriteAllText(page, "<Page />");
                File.WriteAllText(Path.Combine(root, "Themes", "Brushes.xaml"),
                    $"<ResourceDictionary {Ns}><SolidColorBrush x:Key=\"AccentBrush\" Color=\"Red\" />" +
                    "<ResourceDictionary.MergedDictionaries><ResourceDictionary Source=\"Nested.xaml\" /></ResourceDictionary.MergedDictionaries>" +
                    "</ResourceDictionary>");
                File.WriteAllText(Path.Combine(root, "Themes", "Nested.xaml"),
                    $"<ResourceDictionary {Ns}><x:Double x:Key=\"PillRadius\">8</x:Double></ResourceDictionary>");

                var dicts = PageDictionaries.For(page);
                Check("project found from the page's folder", dicts is not null);
                var xaml = Doc(
                    "<Page.Resources><ResourceDictionary><ResourceDictionary.MergedDictionaries>" +
                    "<ResourceDictionary x:Name=\"Rel\" Source=\"../Themes/Brushes.xaml\" />" +
                    "<ResourceDictionary x:Name=\"Abs\" Source=\"ms-appx:///Themes/Nested.xaml\" />" +
                    "<ResourceDictionary x:Name=\"Gone\" Source=\"../Themes/Missing.xaml\" />" +
                    "</ResourceDictionary.MergedDictionaries></ResourceDictionary></Page.Resources>" +
                    "<Border x:Name=\"B\" Background=\"{StaticResource AccentBrush}\" CornerRadius=\"{StaticResource PillRadius}\" />");
                var missing = new SortedSet<string>(StringComparer.Ordinal);
                var r = XDocument.Parse(XamlCleaner.Clean(xaml, _ => false, missingResourceKeys: missing, resolveDictionarySource: dicts!.Resolve)).Root!;
                Eq("relative Source -> project ms-appx", "ms-appx:///Themes/Brushes.xaml", Attr(Named(r, "Rel"), "Source"));
                Eq("ms-appx Source kept", "ms-appx:///Themes/Nested.xaml", Attr(Named(r, "Abs"), "Source"));
                Eq("unresolvable Source kept as written", "../Themes/Missing.xaml", Attr(Named(r, "Gone"), "Source"));
                Eq("dictionary key kept", "{StaticResource AccentBrush}", Attr(Named(r, "B"), "Background"));
                Eq("nested dictionary key kept", "{StaticResource PillRadius}", Attr(Named(r, "B"), "CornerRadius"));
                Check("no keys reported missing", missing.Count == 0, string.Join(",", missing));

                var without = XDocument.Parse(XamlCleaner.Clean(xaml, _ => false)).Root!;
                Check("without the resolver the keys are stripped (baseline)", Attr(Named(without, "B"), "Background") is null);
                Check("loose file: no project -> no resolver", PageDictionaries.For(Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid() + ".xaml")) is null);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static void Rule7abc()
        {
            var missing = new HashSet<string>();
            var r = CleanRoot(Doc(
                "<Page.Resources>" +
                "<bad:BoolToVis x:Key=\"Conv\" />" +
                "<good:KeptConv x:Key=\"Kept\" />" +
                "<ResourceDictionary><bad:Brushy x:Key=\"InDict\" /></ResourceDictionary>" +
                "</Page.Resources>" +
                "<StackPanel x:Name=\"P\" bad:Implicit.ShowAnimations=\"x\" good:Attached.Prop=\"y\" Grid.Row=\"3\">" +
                "<TextBlock x:Name=\"Only\" Text=\"{Binding V, Converter={StaticResource Conv}}\" />" +
                "<TextBlock x:Name=\"Middle\" Text=\"{Binding V, Converter={StaticResource Conv}, Mode=OneWay}\" />" +
                "<TextBlock x:Name=\"First\" Text=\"{Binding Converter={StaticResource Conv}, Path=V}\" />" +
                "<TextBlock x:Name=\"KeptConv\" Text=\"{Binding V, Converter={StaticResource Kept}}\" />" +
                "<Border x:Name=\"Ref\" Background=\"{StaticResource Conv}\" />" +
                "<Border x:Name=\"DictRef\" Background=\"{StaticResource InDict}\" />" +
                "<Button x:Name=\"Ext\" Content=\"{bad:FontIcon Glyph=&#xE700;}\" />" +
                "<Button x:Name=\"GoodExt\" Content=\"{good:Icon Glyph=x}\" />" +
                "<Button x:Name=\"GoodExtSuffix\" Content=\"{good2:Icon Glyph=x}\" xmlns:good2=\"using:Suffixed\" />" +
                "<Button x:Name=\"Framework\" Content=\"{Binding X}\" />" +
                "</StackPanel>"),
                provider: n => GoodOnly(n) || n == "Suffixed.IconExtension", missing: missing);

            Check("unmapped resource entry dropped", First(r, "BoolToVis") is null);
            Check("unmapped entry inside ResourceDictionary dropped", First(r, "Brushy") is null);
            Check("mapped resource entry kept", First(r, "KeptConv") is not null);

            var p = Named(r, "P");
            Check("R7a: unmapped custom attached property stripped", !p!.Attributes().Any(a => a.Name.LocalName == "Implicit.ShowAnimations"));
            Check("R7a: mapped custom attached property kept", p.Attributes().Any(a => a.Name.LocalName == "Attached.Prop"));
            Eq("R7a: framework attached property kept", "3", Attr(p, "Grid.Row"));

            Eq("R7c: converter clause (only trailing arg) stripped", "{Binding V}", Attr(Named(r, "Only"), "Text"));
            Eq("R7c: converter clause between args keeps one separator", "{Binding V, Mode=OneWay}", Squash(Attr(Named(r, "Middle"), "Text")));
            Eq("R7c: converter clause as first arg stripped", "{Binding Path=V}", Squash(Attr(Named(r, "First"), "Text")));
            Eq("R7c: converter not dropped -> untouched", "{Binding V, Converter={StaticResource Kept}}", Attr(Named(r, "KeptConv"), "Text"));
            Check("R6+R7: direct reference to dropped key removed", Attr(Named(r, "Ref"), "Background") is null);
            Check("R6+R7: reference into dropped dictionary entry removed", Attr(Named(r, "DictRef"), "Background") is null);
            Check("dropped keys reported missing", missing.Contains("Conv") && missing.Contains("InDict"), string.Join(",", missing));

            Check("R7b: unmapped custom markup extension stripped", Attr(Named(r, "Ext"), "Content") is null);
            Eq("R7b: mapped custom extension kept", "{good:Icon Glyph=x}", Attr(Named(r, "GoodExt"), "Content"));
            Eq("R7b: ...Extension-suffixed mapping kept", "{good2:Icon Glyph=x}", Attr(Named(r, "GoodExtSuffix"), "Content"));
            Eq("R7b: framework extension kept", "{Binding X}", Attr(Named(r, "Framework"), "Content"));
        }

        private static void Bb043NameIssues()
        {
            var issues = XamlCleaner.NameIssues(
                "<Page xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">\n" +
                "<StackPanel>\n" +
                "<TextBlock x:Name=\"Dup\" />\n" +
                "<Button Name=\"Dup\" />\n" +
                "<TextBlock x:Name=\"😀\" />\n" +
                "<TextBlock x:Name=\"Été_1\" />\n" +
                "<ListView><ListView.ItemTemplate><DataTemplate><TextBlock x:Name=\"Dup\" /></DataTemplate></ListView.ItemTemplate></ListView>\n" +
                "<ListView><ListView.ItemTemplate><DataTemplate><TextBlock x:Name=\"Dup\" /></DataTemplate></ListView.ItemTemplate></ListView>\n" +
                "</StackPanel></Page>");
            Eq("two issues", "2", issues.Count.ToString());
            Check("duplicate with lines", issues.Any(i => i.Contains("\"Dup\" is used more than once (lines 3, 4)")), string.Join(" | ", issues));
            Check("emoji invalid", issues.Any(i => i.Contains("\"😀\" isn't a valid identifier (line 5)")), string.Join(" | ", issues));
            Eq("malformed XML -> none", "0", XamlCleaner.NameIssues("<Page><Oops></Page>").Count.ToString());
        }

        private static void Bb051WebViewPlaceholder()
        {
            var r = CleanRoot(Doc(
                "<Grid><WebView2 x:Name=\"Web\" Grid.Row=\"1\" Margin=\"8\" Source=\"https://www.bing.com/search?q=secret\" />" +
                "<WebView2 x:Name=\"Bound\" Source=\"{x:Bind Url}\" /></Grid>"));
            var web = Named(r, "Web");
            Eq("WebView2 -> placeholder", "Border", web?.Name.LocalName);
            Eq("layout kept", "1", Attr(web, "Grid.Row"));
            var label = web?.Descendants().FirstOrDefault(e => e.Name.LocalName == "TextBlock")?.Attribute("Text")?.Value ?? "";
            Check("label is host only", label.StartsWith("WebView2 · bing.com") && !label.Contains("secret"), label);
            Check("bound source -> type only", (Named(r, "Bound")?.Descendants().First().Attribute("Text")?.Value ?? "").StartsWith("WebView2\n"), Named(r, "Bound")?.ToString());
            Check("no WebView2 left", !r.Descendants().Any(e => e.Name.LocalName == "WebView2"), r.ToString());
        }

        private static void Bb023ClassicBindingSamples()
        {
            var xaml = Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"Title\" Text=\"{Binding Title}\" />" +
                "<TextBlock x:Name=\"Fallback\" Text=\"{Binding Title, FallbackValue=Hi}\" />" +
                "<TextBlock x:Name=\"Elem\" Text=\"{Binding Text, ElementName=Title}\" />" +
                "<TextBox x:Name=\"Input\" Text=\"{Binding Query}\" />" +
                "<ProgressBar x:Name=\"Bar\" Value=\"{Binding Progress}\" />" +
                "<Border Visibility=\"{Binding IsBusy, Converter={StaticResource B2V}}\" x:Name=\"Conv\" />" +
                "<StackPanel DataContext=\"{Binding Child}\"><TextBlock x:Name=\"Scoped\" Text=\"{Binding Name}\" /></StackPanel>" +
                "<StackPanel d:DataContext=\"{d:DesignInstance Type=f:Vm}\"><TextBlock x:Name=\"DesignScoped\" Text=\"{Binding Name}\" /></StackPanel>" +
                "</StackPanel>");
            var r = CleanRoot(xaml, sample: true);
            Check("page {Binding} text -> sample", Attr(Named(r, "Title"), "Text") is { Length: > 0 } t && !t.StartsWith('{'), Attr(Named(r, "Title"), "Text"));
            Eq("FallbackValue kept", "{Binding Title, FallbackValue=Hi}", Attr(Named(r, "Fallback"), "Text"));
            Eq("ElementName kept", "{Binding Text, ElementName=Title}", Attr(Named(r, "Elem"), "Text"));
            Eq("input box kept", "{Binding Query}", Attr(Named(r, "Input"), "Text"));
            Eq("number -> sample", "72.5", Attr(Named(r, "Bar"), "Value"));
            Check("converted bool kept", (Attr(Named(r, "Conv"), "Visibility") ?? "{").StartsWith('{') || Attr(Named(r, "Conv"), "Visibility") is null, Attr(Named(r, "Conv"), "Visibility"));
            Eq("explicit DataContext scope kept", "{Binding Name}", Attr(Named(r, "Scoped"), "Text"));
            // SD3: a nested d:DataContext is never applied, so its scope would render blank — it gets samples.
            Check("nested d:DataContext scope -> sample", Attr(Named(r, "DesignScoped"), "Text") is { Length: > 0 } ds && !ds.StartsWith('{'),
                Attr(Named(r, "DesignScoped"), "Text"));
            var off = CleanRoot(xaml, sample: false);
            Eq("sample data off -> binding kept", "{Binding Title}", Attr(Named(off, "Title"), "Text"));

            // SD3: a root d:DataContext only suppresses samples when the preview will really construct it.
            const string body = "<TextBlock x:Name=\"T\" Text=\"{Binding Title}\" />";
            string RootText(string dc) =>
                Attr(Named(CleanRoot(Doc(body, rootAttrs: $"xmlns:sys=\"using:System\" d:DataContext=\"{dc}\""), sample: true), "T"), "Text") ?? "";
            Check("root: unresolvable type -> sample", !RootText("{d:DesignInstance Type=f:NoSuchVm, IsDesignTimeCreatable=True}").StartsWith('{'));
            Check("root: not IsDesignTimeCreatable -> sample", !RootText("{d:DesignInstance Type=sys:Object}").StartsWith('{'));
            Check("root: no parameterless ctor -> sample", !RootText("{d:DesignInstance Type=sys:Uri, IsDesignTimeCreatable=True}").StartsWith('{'));
            Check("root: missing DesignData file -> sample", !RootText("{d:DesignData Source=NoSuchSample.xaml}").StartsWith('{'));
            Eq("root: creatable type -> binding kept", "{Binding Title}", RootText("{d:DesignInstance Type=sys:Object, IsDesignTimeCreatable=True}"));

            // SD2: a nested d:DataContext the preview can construct is applied, so its bindings stay live.
            var nested = CleanRoot(Doc(
                "<StackPanel><StackPanel d:DataContext=\"{d:DesignInstance Type={x:Type sys:Object}, IsDesignTimeCreatable=True}\">" +
                "<TextBlock x:Name=\"N\" Text=\"{Binding Title}\" /></StackPanel>" +
                "<TextBlock x:Name=\"Outside\" Text=\"{Binding Title}\" /></StackPanel>",
                rootAttrs: "xmlns:sys=\"using:System\""), sample: true);
            Eq("nested creatable d:DataContext -> binding kept", "{Binding Title}", Attr(Named(nested, "N"), "Text"));
            Check("outside the nested scope -> sample", !(Attr(Named(nested, "Outside"), "Text") ?? "{").StartsWith('{'), Attr(Named(nested, "Outside"), "Text"));
            var scope = Named(nested, "N")?.Parent;
            Check("nested scope gets a generated name to apply to", ((string?)scope?.Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name"))?.StartsWith("__wxpDc", StringComparison.Ordinal) == true,
                scope?.ToString());
        }

        private static void P2SampleValues()
        {
            // SD4: count-like words match whole words only.
            Check("SD4: Country is not a count", SamplePlanner.TextByName("Country", 0) == "United States", SamplePlanner.TextByName("Country", 0));
            Check("SD4: Account/Discount are not counts", !SamplePlanner.IsCountName("Account") && !SamplePlanner.IsCountName("Discount"));
            Check("SD4: ItemCount, TotalPrice, NumberOfSeats are counts",
                SamplePlanner.IsCountName("ItemCount") && SamplePlanner.IsCountName("TotalPrice") && SamplePlanner.IsCountName("NumberOfSeats"));
            // SD12
            Eq("SD12: Serial is an identifier", "DS-1001", SamplePlanner.TextByName("DeviceSerial", 0));
            // SD10
            Check("SD10: byte Id fits", SampleObjects.ValueFor(typeof(byte), "Id", 0, 0) is byte b1 && b1 == 1);
            var ticket = SampleObjects.Create(typeof(Fixtures.Ticket),
                new Dictionary<string, object> { ["Title"] = "T", ["Count"] = "7", ["Done"] = false, ["Id"] = "1001" }, 0) as Fixtures.Ticket;
            Check("SD10: record takes the row's typed values", ticket is { Title: "T", Count: 7, Done: false } && ticket.Id <= byte.MaxValue, ticket?.ToString());

            var types = SampleTypeModel.FromSources(
                "using System; using System.Collections.Generic;\n" +
                "namespace App1 {\n" +
                "public sealed partial class P2Page {\n" +
                "  public byte Id { get; set; }\n" +
                "  public string PhotoUrl { get; set; }\n" +
                "  public string Customer { get; set; }\n" +
                "  public decimal Total { get; set; }\n" +
                "  public int Count { get; set; }\n" +
                "  public Dictionary<string, string> Values { get; } = new();\n" +
                "  public P2Page() { Fmt.Text = $\"{Total:N2} {{x}}\"; Fmt2.Text = string.Format(\"{0:N1}{{\", Total); }\n" +
                "}\n" +
                "}");
            var r = CleanRoot(Doc(
                "<StackPanel>" +
                "<TextBlock x:Name=\"IdText\" Text=\"{x:Bind Id}\" />" +
                "<TextBlock x:Name=\"Photo\" Text=\"{x:Bind PhotoUrl}\" />" +
                "<TextBlock x:Name=\"Upper\" Text=\"{x:Bind Customer.ToUpper()}\" />" +
                "<TextBlock x:Name=\"Fmt3\" Text=\"{x:Bind sys:String.Format('{0} items', Customer)}\" />" +
                "<TextBlock x:Name=\"Idx\" Text=\"{x:Bind Values['Title']}\" />" +
                "<TextBlock x:Name=\"Fmt\" /><TextBlock x:Name=\"Fmt2\" />" +
                "<ProgressBar x:Name=\"Small\" Maximum=\"5\" Value=\"{x:Bind Total}\" />" +
                "<ListView x:Name=\"Rows\" ItemsSource=\"{Binding Things}\"><ListView.ItemTemplate><DataTemplate><StackPanel>" +
                "<Border Visibility=\"{Binding Note}\" /><TextBlock Text=\"{Binding Note}\" />" +
                "</StackPanel></DataTemplate></ListView.ItemTemplate></ListView>" +
                "</StackPanel>",
                rootAttrs: "x:Class=\"App1.P2Page\" xmlns:local=\"using:App1\" xmlns:sys=\"using:System\""), sample: true, types: types);
            Eq("SD10: byte Id text fits", "1", Attr(Named(r, "IdText"), "Text"));
            Eq("SD11: image-like text slot is not a file URI", "image.png", Attr(Named(r, "Photo"), "Text"));
            Eq("SD7: Name.ToUpper() shows the receiver", "Avery Chen", Attr(Named(r, "Upper"), "Text"));
            Eq("SD7: String.Format(literal, X) shows X", "Avery Chen", Attr(Named(r, "Fmt3"), "Text"));
            Eq("SD14: Values['Title'] reads as a Title", "Title", Attr(Named(r, "Idx"), "Text"));
            var total = SamplePlanner.DoubleByName("Total", 0);
            Eq("SD6: interpolation honors :N2 and {{ }}", ((decimal)total).ToString("N2") + " {x}", Attr(Named(r, "Fmt"), "Text"));
            Eq("SD6: string.Format honors :N1 and {{", ((decimal)total).ToString("N1") + "{", Attr(Named(r, "Fmt2"), "Text"));
            Check("SD13: Value stays within Maximum", double.TryParse(Attr(Named(r, "Small"), "Value"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) && v is > 0 and <= 5, Attr(Named(r, "Small"), "Value"));
            var rowsTag = Attr(Named(r, "Rows"), "Tag") ?? "";
            Check("SD14: text slot beats an earlier visibility slot", rowsTag.Contains("\"Note\":\"") && !rowsTag.Contains("\"Note\":true"), rowsTag);
        }

        private static void Bb018UnresolvedConverters()
        {
            var missing = new HashSet<string>();
            var r = CleanRoot(Doc(
                "<Page.Resources><SolidColorBrush x:Key=\"Local\" /></Page.Resources>" +
                "<StackPanel>" +
                "<TextBlock x:Name=\"AppConv\" Text=\"{Binding V, Converter={StaticResource AppUpperConverter}, Mode=OneWay}\" />" +
                "<TextBlock x:Name=\"Known\" Text=\"{Binding V, Converter={StaticResource FromApp}}\" />" +
                "<TextBlock x:Name=\"DocConv\" Text=\"{Binding V, Converter={StaticResource Local}}\" />" +
                "<TextBlock x:Name=\"Custom\" Text=\"{CustomResource Greeting}\" Tag=\"x\" />" +
                "</StackPanel>"),
                known: k => k == "FromApp", missing: missing);

            Eq("BB-018: unresolvable converter clause stripped", "{Binding V, Mode=OneWay}", Squash(Attr(Named(r, "AppConv"), "Text")));
            Eq("BB-018: app-resolvable converter kept", "{Binding V, Converter={StaticResource FromApp}}", Attr(Named(r, "Known"), "Text"));
            Eq("BB-018: document converter kept", "{Binding V, Converter={StaticResource Local}}", Attr(Named(r, "DocConv"), "Text"));
            Check("BB-018: {CustomResource} attribute dropped", Attr(Named(r, "Custom"), "Text") is null);
            Eq("BB-018: sibling attribute kept", "x", Attr(Named(r, "Custom"), "Tag"));
            Check("BB-018: stripped keys reported missing",
                missing.Contains("AppUpperConverter") && missing.Contains("Greeting") && !missing.Contains("FromApp"),
                string.Join(",", missing));
        }

        // ------------------------------------------------------------ design-time data grammar

        private const string DtdNs =
            "xmlns=\"" + PresNs + "\" xmlns:d=\"http://schemas.microsoft.com/expression/blend/2008\" " +
            "xmlns:f=\"using:My.Vms\" xmlns:c=\"clr-namespace:Legacy.Vms;assembly=Legacy\" xmlns:g=\"using:\"";

        private static DesignTimeData.Spec? DtdSpec(string dataContext) =>
            DesignTimeData.ExtractRootSpec($"<Page {DtdNs} d:DataContext=\"{dataContext}\"/>");

        private static void DtdGrammar()
        {
            // Never throws, and anything it can't understand is null.
            Check("null / blank markup -> null", DesignTimeData.ExtractRootSpec(null) is null && DesignTimeData.ExtractRootSpec("  ") is null);
            Check("malformed XML -> null", DesignTimeData.ExtractRootSpec("<Page d:DataContext=\"{d:DesignInstance f:Vm}\"") is null);
            Check("no d:DataContext -> null", DesignTimeData.ExtractRootSpec($"<Page {DtdNs}/>") is null);
            Check("plain (non-design) DataContext ignored",
                DesignTimeData.ExtractRootSpec($"<Page {DtdNs} DataContext=\"{{d:DesignInstance f:Vm}}\"/>") is null);
            Check("only the root's d:DataContext counts",
                DesignTimeData.ExtractRootSpec($"<Page {DtdNs}><Grid d:DataContext=\"{{d:DesignInstance f:Vm}}\"/></Page>") is null);
            foreach (var bad in new[] { "Hello", "{d:DesignInstance f:Vm", "d:DesignInstance f:Vm}", "{}", "{d:DesignInstance}",
                                        "{d:DesignInstance Type=}", "{d:DesignInstance Type=nope:Vm}", "{d:DesignInstance Vm}",
                                        "{d:Unknown Type=f:Vm}", "{d:DesignData}", "{d:DesignData Source=}", "{d:DesignData Source=''}" })
            {
                Check($"'{bad}' -> null", DtdSpec(bad) is null);
            }

            // DesignInstance type tokens.
            var s = DtdSpec("{d:DesignInstance Type=f:Vm}");
            Check("Type= with using: prefix", s is { Kind: DesignTimeData.SpecKind.DesignInstance, TypeFullName: "My.Vms.Vm", IsDesignTimeCreatable: false, CreateList: false },
                s?.TypeFullName);
            Eq("Raw keeps the original text", "{d:DesignInstance Type=f:Vm}", s?.Raw);
            Eq("positional type", "My.Vms.Vm", DtdSpec("{d:DesignInstance f:Vm}")?.TypeFullName);
            Eq("named Type wins over positional", "My.Vms.Vm", DtdSpec("{d:DesignInstance f:Other, Type=f:Vm}")?.TypeFullName);
            Eq("clr-namespace with assembly", "Legacy.Vms.Vm", DtdSpec("{d:DesignInstance Type=c:Vm}")?.TypeFullName);
            Eq("empty using: namespace -> bare name", "Vm", DtdSpec("{d:DesignInstance Type=g:Vm}")?.TypeFullName);
            Eq("quoted value", "My.Vms.Vm", DtdSpec("{d:DesignInstance Type='f:Vm'}")?.TypeFullName);
            Eq("keys are case-insensitive", "My.Vms.Vm", DtdSpec("{d:DesignInstance type=f:Vm}")?.TypeFullName);
            Eq("whitespace around '=' and ','", "My.Vms.Vm", DtdSpec("{d:DesignInstance   Type = f:Vm ,  CreateList = True }")?.TypeFullName);
            Eq("tab after the extension name", "My.Vms.Vm", DtdSpec("{d:DesignInstance\tType=f:Vm}")?.TypeFullName);
            Eq("extension without a prefix", "My.Vms.Vm", DtdSpec("{DesignInstance Type=f:Vm}")?.TypeFullName);
            Eq("SD8: Type={x:Type f:Vm}", "My.Vms.Vm", DtdSpec("{d:DesignInstance Type={x:Type f:Vm}}")?.TypeFullName);
            Eq("SD8: positional {x:Type TypeName=f:Vm}", "My.Vms.Vm", DtdSpec("{d:DesignInstance {x:Type TypeName=f:Vm}}")?.TypeFullName);
            var specs = DesignTimeData.ExtractNestedSpecs(
                $"<Page {DtdNs}><Grid x:Name=\"Mine\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" d:DataContext=\"{{d:DesignInstance f:A}}\"/>" +
                "<Grid d:DataContext=\"{d:DesignInstance f:B}\"/></Page>");
            Eq("SD2: nested specs keep x:Name, else generated", "Mine=My.Vms.A,__wxpDc0=My.Vms.B",
                string.Join(",", specs.Select(s => $"{s.Name}={s.Spec.TypeFullName}")));

            // Named booleans.
            foreach (var (text, want) in new[] { ("True", true), ("true", true), ("TRUE", true), ("1", true), (" True ", true),
                                                 ("False", false), ("false", false), ("0", false), ("yes", false), ("", false) })
            {
                var b = DtdSpec($"{{d:DesignInstance Type=f:Vm, IsDesignTimeCreatable={text}, CreateList={text}}}");
                Check($"bool '{text}' -> {want}", b != null && b.IsDesignTimeCreatable == want && b.CreateList == want,
                    b == null ? "null spec" : $"{b.IsDesignTimeCreatable}/{b.CreateList}");
            }
            var both = DtdSpec("{d:DesignInstance f:Vm, CreateList=True}");
            Check("positional type + named CreateList", both is { TypeFullName: "My.Vms.Vm", CreateList: true, IsDesignTimeCreatable: false });
            Check("unknown named args ignored", DtdSpec("{d:DesignInstance Type=f:Vm, Foo=Bar}")?.TypeFullName == "My.Vms.Vm");

            // DesignData sources.
            var dd = DtdSpec("{d:DesignData Source=Sample.xaml}");
            Check("DesignData Source=", dd is { Kind: DesignTimeData.SpecKind.DesignData, Source: "Sample.xaml" }, dd?.Source);
            Eq("DesignData positional source", "Data/Sample.xaml", DtdSpec("{d:DesignData Data/Sample.xaml}")?.Source);
            Eq("DesignData quoted source with spaces", "My Data/Sample.xaml", DtdSpec("{d:DesignData Source='My Data/Sample.xaml'}")?.Source);
            Eq("DesignData leading slash kept for the resolver", "/Data/Sample.xaml", DtdSpec("{d:DesignData Source=/Data/Sample.xaml}")?.Source);
            Eq("DesignData absolute path", @"C:\data\Sample.xaml", DtdSpec(@"{d:DesignData Source=C:\data\Sample.xaml}")?.Source);
        }

        private static void DtdPaths()
        {
            var root = Path.Combine(Path.GetTempPath(), "wxp-dtd-" + Guid.NewGuid().ToString("N"));
            var sub = Path.Combine(root, "Data");
            Directory.CreateDirectory(sub);
            try
            {
                var top = Path.Combine(root, "Top.xaml");
                var nested = Path.Combine(sub, "Nested.xaml");
                File.WriteAllText(top, "x");
                File.WriteAllText(nested, "x");

                Eq("relative to baseDir", top, DesignTimeData.ResolveSourcePath("Top.xaml", root));
                Eq("leading '/' is baseDir-relative", top, DesignTimeData.ResolveSourcePath("/Top.xaml", root));
                Eq("leading '\\' is baseDir-relative", top, DesignTimeData.ResolveSourcePath("\\Top.xaml", root));
                Eq("forward-slash subfolder", Path.GetFullPath(nested), Path.GetFullPath(DesignTimeData.ResolveSourcePath("Data/Nested.xaml", root) ?? "?"));
                Eq("backslash subfolder", nested, DesignTimeData.ResolveSourcePath("Data\\Nested.xaml", root));
                Eq("surrounding whitespace trimmed", top, DesignTimeData.ResolveSourcePath("  Top.xaml  ", root));
                Eq("absolute path without a baseDir", nested, DesignTimeData.ResolveSourcePath(nested, null));
                Eq("absolute path wins over baseDir", nested, DesignTimeData.ResolveSourcePath(nested, Path.GetTempPath()));
                Check("missing file -> null", DesignTimeData.ResolveSourcePath("Gone.xaml", root) is null);
                Check("missing absolute file -> null", DesignTimeData.ResolveSourcePath(Path.Combine(root, "Gone.xaml"), null) is null);
                Check("relative with no baseDir and not beside the exe -> null", DesignTimeData.ResolveSourcePath("Top.xaml", null) is null);
                Check("blank source -> null", DesignTimeData.ResolveSourcePath("   ", root) is null);
                Check("a directory is not a file", DesignTimeData.ResolveSourcePath("Data", root) is null);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }

            const string tb = "<TextBlock/>";
            Eq("plain markup unchanged", tb, DesignTimeData.PrepareForXamlReader(tb));
            Eq("empty unchanged", "", DesignTimeData.PrepareForXamlReader(""));
            Eq("BOM stripped", tb, DesignTimeData.PrepareForXamlReader("\uFEFF" + tb));
            Eq("XML declaration stripped", tb, DesignTimeData.PrepareForXamlReader("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + tb));
            Eq("BOM + whitespace + declaration stripped", tb, DesignTimeData.PrepareForXamlReader("\uFEFF \r\n<?XML version=\"1.0\"?>" + tb));
            Eq("comment kept", "<!-- c -->" + tb, DesignTimeData.PrepareForXamlReader("<?xml version=\"1.0\"?><!-- c -->" + tb));
            Eq("unterminated declaration left alone", "<?xml version", DesignTimeData.PrepareForXamlReader("<?xml version"));
        }
    }
}

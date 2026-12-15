#nullable enable

using System;
using System.Globalization;
using System.Threading;
using WinUIXamlPreview.Editor;

namespace WinUIXamlPreview.UnitTests;

// PreviewSettingsParser: the rules PreviewOptions applies to values read from (and written to) the VS
// settings store. A hand-edited or corrupted store must never produce an unusable pane or canvas size.
internal static partial class Program
{
    private static void PreviewSettingsTests()
    {
        const double lo = PreviewSettingsParser.MinWidth, hi = PreviewSettingsParser.MaxWidth, dflt = PreviewSettingsParser.DefaultWidth;

        // Pane sizes: in range kept, out of range clamped, garbage -> default.
        Eq("size: in range kept", 600.0, PreviewSettingsParser.ParseSize("600", dflt, lo, hi));
        Eq("size: fractional kept", 612.5, PreviewSettingsParser.ParseSize("612.5", dflt, lo, hi));
        Eq("size: below min clamps", lo, PreviewSettingsParser.ParseSize("10", dflt, lo, hi));
        Eq("size: negative clamps", lo, PreviewSettingsParser.ParseSize("-500", dflt, lo, hi));
        Eq("size: above max clamps", hi, PreviewSettingsParser.ParseSize("99999", dflt, lo, hi));
        Eq("size: Infinity clamps to max", hi, PreviewSettingsParser.ParseSize("Infinity", dflt, lo, hi));
        Eq("size: -Infinity clamps to min", lo, PreviewSettingsParser.ParseSize("-Infinity", dflt, lo, hi));
        Eq("size: NaN -> default (was passed through to layout)", dflt, PreviewSettingsParser.ParseSize("NaN", dflt, lo, hi));
        foreach (var bad in new[] { null, "", "   ", "wide", "12px", "1e999" })
            Eq($"size: '{bad ?? "<null>"}' -> default", dflt, PreviewSettingsParser.ParseSize(bad, dflt, lo, hi));
        Eq("size: surrounding whitespace tolerated", 700.0, PreviewSettingsParser.ParseSize(" 700 ", dflt, lo, hi));

        // Clamp (also used by the drag handler and the setters).
        Eq("clamp: NaN -> lo", lo, PreviewSettingsParser.Clamp(double.NaN, lo, hi));
        Eq("clamp: edges inclusive", lo, PreviewSettingsParser.Clamp(lo, lo, hi));
        Eq("clamp: edges inclusive (hi)", hi, PreviewSettingsParser.Clamp(hi, lo, hi));

        // Persisted values are invariant-culture, so a comma-decimal UI culture must not change them.
        var saved = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
            var text = PreviewSettingsParser.FormatDouble(612.5);
            Eq("format: invariant under de-DE", "612.5", text);
            Eq("round-trip under de-DE", 612.5, PreviewSettingsParser.ParseSize(text, dflt, lo, hi));
        }
        finally { Thread.CurrentThread.CurrentCulture = saved; }

        // Canvas override: 0 = auto, anything non-positive/NaN/garbage is auto, capped at MaxCanvas.
        Eq("canvas: preset kept", 1920.0, PreviewSettingsParser.ParseCanvas("1920"));
        Eq("canvas: 0 is auto", 0.0, PreviewSettingsParser.ParseCanvas("0"));
        Eq("canvas: negative -> auto", 0.0, PreviewSettingsParser.ParseCanvas("-1"));
        Eq("canvas: NaN -> auto", 0.0, PreviewSettingsParser.ParseCanvas("NaN"));
        Eq("canvas: garbage -> auto", 0.0, PreviewSettingsParser.ParseCanvas("big"));
        Eq("canvas: null -> auto", 0.0, PreviewSettingsParser.ParseCanvas(null));
        Eq("canvas: huge capped", PreviewSettingsParser.MaxCanvas, PreviewSettingsParser.ParseCanvas("100000"));
        Eq("canvas: Infinity capped", PreviewSettingsParser.MaxCanvas, PreviewSettingsParser.ParseCanvas("Infinity"));
        Eq("canvas setter: NaN -> auto", 0.0, PreviewSettingsParser.NormalizeCanvas(double.NaN));
        Eq("canvas setter: huge capped (matches load)", PreviewSettingsParser.MaxCanvas, PreviewSettingsParser.NormalizeCanvas(1e9));

        // Location: Right / Bottom / Left / Top (case-insensitive), anything else falls back to Right.
        Eq("location: Bottom", PreviewLocation.Bottom, PreviewSettingsParser.ParseLocation("Bottom"));
        Eq("location: case-insensitive Bottom", PreviewLocation.Bottom, PreviewSettingsParser.ParseLocation("bOTTOM"));
        Eq("location: Right", PreviewLocation.Right, PreviewSettingsParser.ParseLocation("Right"));
        Eq("location: Left", PreviewLocation.Left, PreviewSettingsParser.ParseLocation("Left"));
        Eq("location: case-insensitive Left", PreviewLocation.Left, PreviewSettingsParser.ParseLocation("lEfT"));
        Eq("location: Top", PreviewLocation.Top, PreviewSettingsParser.ParseLocation("Top"));
        Eq("location: case-insensitive Top", PreviewLocation.Top, PreviewSettingsParser.ParseLocation("tOp"));
        Eq("location: garbage -> Right", PreviewLocation.Right, PreviewSettingsParser.ParseLocation("Center"));
        Eq("location: null -> Right", PreviewLocation.Right, PreviewSettingsParser.ParseLocation(null));
        foreach (PreviewLocation l in Enum.GetValues(typeof(PreviewLocation)))
            Eq($"location round-trip {l}", l, PreviewSettingsParser.ParseLocation(PreviewSettingsParser.FormatLocation(l)));

        // Location helpers: IsSideDock, SwapLocation (Right<->Left, Bottom<->Top), ToggleOrientation (Right<->Bottom, Left<->Top).
        Eq("side dock: Right", true, PreviewSettingsParser.IsSideDock(PreviewLocation.Right));
        Eq("side dock: Left", true, PreviewSettingsParser.IsSideDock(PreviewLocation.Left));
        Eq("side dock: Bottom", false, PreviewSettingsParser.IsSideDock(PreviewLocation.Bottom));
        Eq("side dock: Top", false, PreviewSettingsParser.IsSideDock(PreviewLocation.Top));
        Eq("swap: Right -> Left", PreviewLocation.Left, PreviewSettingsParser.SwapLocation(PreviewLocation.Right));
        Eq("swap: Left -> Right", PreviewLocation.Right, PreviewSettingsParser.SwapLocation(PreviewLocation.Left));
        Eq("swap: Bottom -> Top", PreviewLocation.Top, PreviewSettingsParser.SwapLocation(PreviewLocation.Bottom));
        Eq("swap: Top -> Bottom", PreviewLocation.Bottom, PreviewSettingsParser.SwapLocation(PreviewLocation.Top));
        Eq("orientation: Right -> Bottom", PreviewLocation.Bottom, PreviewSettingsParser.ToggleOrientation(PreviewLocation.Right));
        Eq("orientation: Bottom -> Right", PreviewLocation.Right, PreviewSettingsParser.ToggleOrientation(PreviewLocation.Bottom));
        Eq("orientation: Left -> Top", PreviewLocation.Top, PreviewSettingsParser.ToggleOrientation(PreviewLocation.Left));
        Eq("orientation: Top -> Left", PreviewLocation.Left, PreviewSettingsParser.ToggleOrientation(PreviewLocation.Top));

        // Per-file hidden paths: parse, deduplicate case-insensitively, normalize, and cap at MaxHiddenFiles.
        Eq("hiddenFiles: null -> empty", 0, PreviewSettingsParser.ParseHiddenFiles(null).Count);
        Eq("hiddenFiles: blank -> empty", 0, PreviewSettingsParser.ParseHiddenFiles("  \r\n  ").Count);
        var parsedHidden = PreviewSettingsParser.ParseHiddenFiles("C:\\App\\MainPage.xaml\r\nc:\\app\\mainpage.xaml\nC:\\App\\Styles.xaml\n");
        Eq("hiddenFiles: dedup count", 2, parsedHidden.Count);
        Eq("hiddenFiles: first path", @"C:\App\MainPage.xaml", parsedHidden[0]);
        Eq("hiddenFiles: second path", @"C:\App\Styles.xaml", parsedHidden[1]);
        var formattedHidden = PreviewSettingsParser.FormatHiddenFiles(new[] { @"C:\App\A.xaml", @"c:\app\a.xaml", @"C:\App\B.xaml" });
        Eq("hiddenFiles: round-trip", 2, PreviewSettingsParser.ParseHiddenFiles(formattedHidden).Count);
        var many = new string[PreviewSettingsParser.MaxHiddenFiles + 10];
        for (int i = 0; i < many.Length; i++) many[i] = $@"C:\App\Page{i}.xaml";
        var capped = PreviewSettingsParser.ParseHiddenFiles(PreviewSettingsParser.FormatHiddenFiles(many));
        Eq("hiddenFiles: capped at max", PreviewSettingsParser.MaxHiddenFiles, capped.Count);
        Eq("hiddenFiles: keeps most recent", $@"C:\App\Page{many.Length - 1}.xaml", capped[capped.Count - 1]);

        // Theme: exactly Light | Dark | Default; anything else (including wrong case) is Light.
        Eq("theme: Dark", "Dark", PreviewSettingsParser.NormalizeTheme("Dark"));
        Eq("theme: Default", "Default", PreviewSettingsParser.NormalizeTheme("Default"));
        Eq("theme: Light", "Light", PreviewSettingsParser.NormalizeTheme("Light"));
        Eq("theme: wrong case -> Light", "Light", PreviewSettingsParser.NormalizeTheme("dark"));
        Eq("theme: garbage -> Light", "Light", PreviewSettingsParser.NormalizeTheme("HighContrast"));
        Eq("theme: null -> Light", "Light", PreviewSettingsParser.NormalizeTheme(null));

        // Flags: default-off needs an explicit "1"; default-on needs an explicit "0" to turn off.
        Eq("flag: 1 on", true, PreviewSettingsParser.ParseFlag("1"));
        Eq("flag: 0 off", false, PreviewSettingsParser.ParseFlag("0"));
        foreach (var bad in new[] { null, "", "true", "yes", " 1" })
        {
            Eq($"flag: '{bad ?? "<null>"}' off", false, PreviewSettingsParser.ParseFlag(bad));
            Eq($"flag(default on): '{bad ?? "<null>"}' on", true, PreviewSettingsParser.ParseFlagDefaultOn(bad));
        }
        Eq("flag(default on): 0 off", false, PreviewSettingsParser.ParseFlagDefaultOn("0"));
        foreach (var b in new[] { true, false })
        {
            Eq($"flag round-trip {b}", b, PreviewSettingsParser.ParseFlag(PreviewSettingsParser.FormatFlag(b)));
            Eq($"flag(default on) round-trip {b}", b, PreviewSettingsParser.ParseFlagDefaultOn(PreviewSettingsParser.FormatFlag(b)));
        }
    }
}

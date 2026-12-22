using System.Text.RegularExpressions;
using System.Xml;

namespace Surface;

/// <summary>
/// Readable text for XAML load failures. WinUI's <c>XamlReader.Load</c> usually loses the real message at the
/// native boundary and reports only "The text associated with this error code could not be found." plus a
/// line/position. When that happens we build our own message from the authored text: the System.Xml parser's
/// message for malformed XML, otherwise a description of the element or attribute at the reported position.
/// Pure (no WinUI types) so it is unit-tested in Surface.Tests.
/// </summary>
internal static class XamlErrorText
{
    internal const string OpaqueWinUiText = "The text associated with this error code could not be found.";

    private const int MaxValueLength = 60;

    private static readonly Regex Noise = new(
        @"\[Line:\s*\d+\s+Position:\s*\d+\]|\b\w*Exception:|->",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // XML-spec constraint codes ("wfc: element type match", "vc: …") that WinUI sometimes reports as the only text.
    private static readonly Regex SpecCode = new(@"^(wfc|vc):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Names WinUI cites in an error: a resource key, or a 'quoted' identifier (property, type, member).
    private static readonly Regex CitedName = new(
        @"Name/Key (?<key>[^\s\[\]]+)|'(?<quoted>[A-Za-z_][\w.]*)'", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex XmlPositionSuffix = new(
        @"\s*Line \d+, position \d+\.\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// The useful part of a flattened exception message (e.g. "XamlParseException: The text associated… The
    /// property 'X' was not found in type 'Button'. [Line: 3 Position: 13]" -> "The property 'X' was not found in
    /// type 'Button'."), or null when nothing useful is left: only WinUI's placeholder, exception type names, a
    /// position suffix, or a bare XML-spec code like "wfc: element type match".
    /// </summary>
    public static string? Informative(string? flattened)
    {
        if (string.IsNullOrWhiteSpace(flattened))
        {
            return null;
        }

        var rest = flattened.Replace(OpaqueWinUiText, " ", StringComparison.Ordinal);
        rest = Noise.Replace(rest, " ");
        rest = Whitespace.Replace(rest, " ").Trim();
        return rest.Length == 0 || SpecCode.IsMatch(rest) ? null : rest;
    }

    /// <summary>
    /// <see cref="Informative(string?)"/>, but null when the text names something absent from <paramref name="xaml"/>.
    /// WinUI keeps the text of an earlier failed load and can attach it to a later, unrelated failure (e.g. a
    /// "Cannot find a Resource … Key X" from the previous document); citing a name the document never mentions
    /// is the tell, and the caller should describe the failure itself instead.
    /// </summary>
    public static string? Informative(string? flattened, string? xaml) => Informative(flattened, xaml, null);

    /// <summary>
    /// TX10: like <see cref="Informative(string?, string?)"/>, but a name is also accepted when it is the root element
    /// of <paramref name="cleaned"/> (the document WinUI really loaded). A custom base-class root is rebased to its
    /// framework base (e.g. <c>&lt;local:ShellBase&gt;</c> loads as <c>UserControl</c>), so WinUI's message names a
    /// type the user's file never mentions.
    /// </summary>
    public static string? Informative(string? flattened, string? xaml, string? cleaned)
    {
        var text = Informative(flattened);
        if (text is null || string.IsNullOrEmpty(xaml))
        {
            return text;
        }

        string? loadedRoot = null;
        foreach (Match m in CitedName.Matches(text))
        {
            var name = m.Groups["key"].Success ? m.Groups["key"].Value : m.Groups["quoted"].Value;
            var shortName = name.Substring(name.LastIndexOf('.') + 1);
            if (shortName.Length > 0 && !xaml!.Contains(shortName, StringComparison.Ordinal) &&
                shortName != (loadedRoot ??= RootLocalName(cleaned) ?? ""))
            {
                return null;
            }
        }

        return text;
    }

    private static string? RootLocalName(string? xaml)
    {
        if (string.IsNullOrEmpty(xaml))
        {
            return null;
        }
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xaml), settings);
            return reader.MoveToContent() == XmlNodeType.Element ? reader.LocalName : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// BB-061: stderr text the surface logs when a layout cycle is about to end the process. The extension matches it
    /// (vs-extension\WinUIXamlPreview\Protocol\AppFatal.cs; keep in sync) to show the cause instead of auto-restarting.
    /// </summary>
    internal const string LayoutCycleMarker = "page layout never settled (layout cycle)";

    /// <summary>
    /// BB-061: names the suspected control right after <see cref="LayoutCycleMarker"/> as " [control: X]"; the
    /// extension parses it (AppFatal.ControlFromStderr; keep in sync). Empty when there is no suspect.
    /// </summary>
    internal static string ControlTag(string? control) =>
        string.IsNullOrWhiteSpace(control) ? "" : $" [control: {control!.Replace("]", "")}]";

    internal const string LayoutCycleMessage =
        "Layout cycle: the page's layout never settled. A control keeps changing its size on every layout pass " +
        "(for example a custom panel's MeasureOverride/ArrangeOverride, or a SizeChanged handler that resizes it).";

    // E_LAYOUTCYCLE as WinUI reports it from UpdateLayout/Measure, and the WinRT XAML form.
    private const int LayoutCycleHResult = unchecked((int)0x88000FA8);
    private const int LayoutCycleHResultWinRt = unchecked((int)0x802B0014);

    /// <summary>True when <paramref name="ex"/> (or an inner exception) is WinUI's layout-cycle error.</summary>
    public static bool IsLayoutCycle(Exception? ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e.HResult is LayoutCycleHResult or LayoutCycleHResultWinRt ||
                e.Message.Contains("Layout cycle", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>BB SF8: how long after a render recorded E_LAYOUTCYCLE a CLASS_E_CLASSNOTAVAILABLE fatal is still
    /// attributed to it. Short (was 10 s), so unrelated host crashes aren't reported as a layout cycle.</summary>
    internal const long LayoutCycleWindowMs = 3_000;

    // CLASS_E_CLASSNOTAVAILABLE ("ClassFactory cannot supply requested class").
    private const int ClassNotAvailableHResult = unchecked((int)0x80040111);

    internal const string LayoutCycleFatalEventText = "Windows.ApplicationModel.LimitedAccessFeatures";

    /// <summary>
    /// BB SF8: true when a fatal UnhandledException with no layout-cycle code of its own is the one WinUI raises
    /// for a layout cycle. Measured with WinAppSDK 2.2 (ARM64, unpackaged Surface.exe) on a custom panel whose
    /// ArrangeOverride toggles its Width and on a SizeChanged handler that toggles Width: the cycle never reaches the
    /// render's try/catch. ~8-15 s after the load WinUI raises UnhandledException with HRESULT 0x80040111, exception
    /// message "ClassFactory cannot supply requested class" and event message
    /// "Windows.ApplicationModel.LimitedAccessFeatures", then the process exits with 0xC000027B. The same control
    /// toggling only 9 times renders normally, and a throwing MeasureOverride doesn't raise it. So this needs
    /// 0x80040111 AND either that event text or a render that recorded E_LAYOUTCYCLE within
    /// <see cref="LayoutCycleWindowMs"/> (<paramref name="msSinceLayoutCycle"/>).
    /// </summary>
    public static bool IsLayoutCycleFollowUp(Exception? ex, string? eventMessage, long msSinceLayoutCycle)
    {
        bool classNotAvailable = false;
        for (var x = ex; x != null && !classNotAvailable; x = x.InnerException)
        {
            classNotAvailable = x.HResult == ClassNotAvailableHResult;
        }

        return classNotAvailable &&
               ((msSinceLayoutCycle >= 0 && msSinceLayoutCycle < LayoutCycleWindowMs) ||
                (eventMessage ?? "").Contains(LayoutCycleFatalEventText, StringComparison.Ordinal));
    }

    /// <summary>True when <see cref="Informative"/> finds nothing useful in the message.</summary>
    public static bool IsOpaque(string? flattened) => Informative(flattened) is null;

    /// <summary>
    /// Element nesting depth at which a failed load may be attributed to WinUI's parser depth limit (LV1).
    /// Measured (WinAppSDK 2.2): 256 levels parse; 257 fail with E_UNKNOWN_ERROR at a position.
    /// </summary>
    internal const int DeepNestingThreshold = 257;

    /// <summary>
    /// The deepest element nesting in <paramref name="xaml"/> (root = 1), or 0 when it isn't well-formed.
    /// Property elements (<c>&lt;Border.Child&gt;</c>) count: WinUI's limit is on XML nesting (a 200-object chain
    /// wrapped in property elements, 399 levels, fails the same way).
    /// </summary>
    public static int MaxElementDepth(string? xaml)
    {
        if (string.IsNullOrEmpty(xaml))
        {
            return 0;
        }
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xaml), settings);
            int max = 0;
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    max = Math.Max(max, reader.Depth + 1);
                }
            }
            return max;
        }
        catch (XmlException)
        {
            return 0;
        }
    }

    private static readonly Regex DepthFailure = new(
        @"stack\s*overflow|recursion|recursive|too\s+deep|nest(ed|ing)\s+too|0x800703E9|0xC00000FD",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// LV1: WinUI's parser fails on very deep trees with an opaque error (E_UNKNOWN_ERROR at some line/column).
    /// Prefixes <paramref name="message"/> with that likely cause only when <paramref name="xaml"/> is nested at
    /// least <see cref="DeepNestingThreshold"/> levels deep AND the raw failure (<paramref name="rawError"/>, the
    /// flattened exception) looks depth-related: a stack-overflow/recursion/"too deep" failure, or one WinUI
    /// didn't explain at all. A real, explained error (a typo'd type or property) is returned unchanged.
    /// </summary>
    public static string WithDepthHint(string message, string? xaml, string? rawError)
    {
        if (!LooksDepthRelated(rawError))
        {
            return message;
        }
        int depth = MaxElementDepth(xaml);
        return depth < DeepNestingThreshold
            ? message
            : $"The XAML is nested {depth} levels deep; WinUI's parser fails on very deep trees. Reduce nesting. ({message})";
    }

    private static bool LooksDepthRelated(string? rawError) =>
        string.IsNullOrWhiteSpace(rawError) || DepthFailure.IsMatch(rawError) || IsOpaque(rawError) ||
        Informative(rawError) is { } text && text.Replace("E_UNKNOWN_ERROR", "", StringComparison.Ordinal).Trim().Length == 0;

    private static readonly Regex ChartsResourceKey = new(
        @"Name/Key (?<key>Charts\w*)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// A message for a page using the WinAppSDK charts whose app never merged the chart styles: WinUI reports a
    /// missing <c>Charts…</c> resource key (which <see cref="Informative(string?, string?)"/> rejects, since the page
    /// never names it) or nothing at all. Null when the page doesn't use charts, the styles are loaded, or the failure
    /// cites some other resource.
    /// </summary>
    public static string? ChartsHint(string? flattened, string? xaml, bool chartsResourcesLoaded)
    {
        if (chartsResourcesLoaded || string.IsNullOrEmpty(xaml) ||
            !xaml.Contains("Microsoft.UI.Xaml.Controls.Charts", StringComparison.Ordinal))
        {
            return null;
        }
        var key = flattened is null ? null : ChartsResourceKey.Match(flattened);
        if (key is { Success: false } && !IsOpaque(flattened))
        {
            return null;
        }
        var missing = key is { Success: true } ? $" (missing resource '{key.Groups["key"].Value}')" : "";
        return $"Chart styles aren't loaded{missing}. Add <charts:XamlChartsResources /> to the MergedDictionaries " +
               "of Application.Resources in App.xaml (xmlns:charts=\"using:Microsoft.UI.Xaml.Controls.Charts\").";
    }

    /// <summary>
    /// A replacement message (and possibly a more precise position) for an opaque failure loading
    /// <paramref name="xaml"/>. <paramref name="line"/>/<paramref name="column"/> are 1-based, as WinUI reports them.
    /// </summary>
    public static (string Message, int? Line, int? Column) Describe(string? xaml, int? line, int? column)
    {
        if (MalformedXml(xaml) is var (xmlMessage, xl, xc))
        {
            return (xmlMessage, xl ?? line, xc ?? column);
        }

        if (!string.IsNullOrEmpty(xaml) && line is int l && column is int c && DescribeAt(xaml, l, c) is string at)
        {
            return (at, line, column);
        }

        return ("WinUI couldn't load this XAML and didn't report why.", line, column);
    }

    /// <summary>
    /// The XML syntax error in <paramref name="xaml"/>, or null when it is well-formed. Takes precedence over
    /// whatever WinUI reported: on malformed markup the cleaner can't run, so WinUI often trips first over
    /// something the cleaner would have tolerated (e.g. an unresolved resource key) and reports that instead.
    /// </summary>
    public static (string Message, int? Line, int? Column)? MalformedXml(string? xaml) =>
        !string.IsNullOrEmpty(xaml) && TryXmlError(xaml!, out var m, out var l, out var c)
            ? ("XML error: " + m, l, c)
            : null;

    private static bool TryXmlError(string xaml, out string message, out int? line, out int? column)
    {
        message = "";
        line = null;
        column = null;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xaml), settings);
            while (reader.Read())
            {
            }

            return false;
        }
        catch (XmlException xe)
        {
            message = XmlPositionSuffix.Replace(xe.Message, "").Trim();
            if (xe.LineNumber > 0)
            {
                line = xe.LineNumber;
                column = xe.LinePosition;
            }

            return message.Length > 0;
        }
    }

    /// <summary>Describes the element or attribute at a 1-based line/column, or null if nothing recognisable is there.</summary>
    internal static string? DescribeAt(string xaml, int line, int column)
    {
        int offset = new LineIndex(xaml).OffsetOf(line, column);
        if (offset < 0 || offset >= xaml.Length)
        {
            return null;
        }

        // WinUI points either at the '<' or at the name after it; normalise to the name.
        if (xaml[offset] == '<')
        {
            offset++;
        }

        if (offset < xaml.Length && xaml[offset] == '/')
        {
            offset++;
        }

        string name = ReadName(xaml, offset);
        if (name.Length == 0)
        {
            return null;
        }

        int before = offset - 1;
        if (before >= 0 && (xaml[before] == '<' || (xaml[before] == '/' && before > 0 && xaml[before - 1] == '<')))
        {
            return $"WinUI couldn't create <{name}>. Check the element name and that its namespace is mapped.";
        }

        int i = offset + name.Length;
        while (i < xaml.Length && char.IsWhiteSpace(xaml[i])) i++;
        if (i >= xaml.Length || xaml[i] != '=')
        {
            return null;
        }

        i++;
        while (i < xaml.Length && char.IsWhiteSpace(xaml[i])) i++;
        string value = "";
        if (i < xaml.Length && (xaml[i] == '"' || xaml[i] == '\''))
        {
            int close = xaml.IndexOf(xaml[i], i + 1);
            value = close > i ? xaml.Substring(i + 1, close - i - 1) : "";
        }

        if (value.Length > MaxValueLength)
        {
            value = value.Substring(0, MaxValueLength) + "…";
        }

        string owner = OwningElement(xaml, offset);
        string where = owner.Length > 0 ? $" on <{owner}>" : "";
        return $"WinUI couldn't set {name}=\"{value}\"{where}. Check the property name and value.";
    }

    private static string OwningElement(string xaml, int offset)
    {
        int lt = xaml.LastIndexOf('<', offset);
        return lt < 0 ? "" : ReadName(xaml, lt + 1);
    }

    private static string ReadName(string text, int start)
    {
        int i = start;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == ':' || text[i] == '.' || text[i] == '-'))
        {
            i++;
        }

        return text.Substring(start, i - start);
    }

    /// <summary>
    /// Maps a 1-based position WinUI reported in <paramref name="cleaned"/> (the document the preview really
    /// loaded) to the same element, and attribute when there is one, in <paramref name="raw"/> (the user's
    /// file). The cleaner drops elements and attributes and adds placeholders, so line numbers drift. Null when
    /// nothing changed or nothing matches, in which case the caller keeps the reported position.
    /// </summary>
    public static (int Line, int Column)? MapToSource(string? cleaned, string? raw, int line, int column)
    {
        if (string.IsNullOrEmpty(cleaned) || string.IsNullOrEmpty(raw) || string.Equals(cleaned, raw, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var cleanedDoc = System.Xml.Linq.XDocument.Parse(cleaned, System.Xml.Linq.LoadOptions.SetLineInfo);
            var rawDoc = System.Xml.Linq.XDocument.Parse(raw, System.Xml.Linq.LoadOptions.SetLineInfo);
            if (cleanedDoc.Root is null || rawDoc.Root is null)
            {
                return null;
            }

            // TX12: one line index per text, so each element's offset is O(1) instead of a scan from the start.
            var cleanedLines = new LineIndex(cleaned!);
            var rawLines = new LineIndex(raw!);
            int target = cleanedLines.ClampedOffset(line, column);
            var cleanedEls = cleanedDoc.Root.DescendantsAndSelf().ToList();
            System.Xml.Linq.XElement? at = null;
            foreach (var el in cleanedEls)
            {
                if (StartOffset(cleanedLines, el) is int start && start <= target + 1)
                {
                    at = el;
                }
            }

            var rawEls = rawDoc.Root.DescendantsAndSelf().ToList();
            var rename = RootRename(cleanedDoc.Root.Name, rawDoc.Root.Name);
            for (var probe = at; probe is not null; probe = probe.Parent)
            {
                if (BestMatch(probe, cleanedEls, rawEls, rename) is not { } match)
                {
                    continue;
                }

                // Only an attribute of the element WinUI pointed at is meaningful; an ancestor fallback points at the tag.
                string token = ReferenceEquals(probe, at) ? ReadName(cleaned!, SkipTagStart(cleaned!, target)) : "";
                int rawOffset = AttributeOffset(raw!, rawLines, match, token) ?? StartOffset(rawLines, match) ?? -1;
                return rawOffset < 0 ? null : rawLines.PositionOf(rawOffset);
            }

            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// TX10: the cleaner rebases a custom root (e.g. <c>&lt;local:MyPageBase&gt;</c>) to its framework base
    /// (<c>Page</c>) and renames the root's property elements with it. Maps those cleaned names back to the user's,
    /// so errors on the root or its property elements still find their element. Identity when the roots match.
    /// </summary>
    private static Func<System.Xml.Linq.XName, System.Xml.Linq.XName> RootRename(
        System.Xml.Linq.XName cleanedRoot, System.Xml.Linq.XName rawRoot)
    {
        if (cleanedRoot == rawRoot)
        {
            return n => n;
        }

        var prefix = cleanedRoot.LocalName + ".";
        return n =>
            n == cleanedRoot ? rawRoot
            : n.Namespace == cleanedRoot.Namespace && n.LocalName.StartsWith(prefix, StringComparison.Ordinal)
                ? rawRoot.Namespace + (rawRoot.LocalName + n.LocalName.Substring(cleanedRoot.LocalName.Length))
                : n;
    }

    private static System.Xml.Linq.XElement? BestMatch(
        System.Xml.Linq.XElement el, List<System.Xml.Linq.XElement> cleanedEls, List<System.Xml.Linq.XElement> rawEls,
        Func<System.Xml.Linq.XName, System.Xml.Linq.XName> rename)
    {
        var rawName = rename(el.Name);
        var sameName = rawEls.Where(r => r.Name == rawName).ToList();
        if (sameName.Count == 0 && rawName != el.Name)
        {
            sameName = rawEls.Where(r => r.Name == el.Name).ToList();
        }

        if (sameName.Count == 0)
        {
            return null;
        }

        int index = cleanedEls.Where(c => c.Name == el.Name).ToList().IndexOf(el);
        var xName = el.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value;
        var attrs = el.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => (a.Name, a.Value)).ToHashSet();

        System.Xml.Linq.XElement? best = null;
        double bestScore = double.MinValue;
        for (int i = 0; i < sameName.Count; i++)
        {
            var r = sameName[i];
            double score = -Math.Abs(i - index) * 0.01;
            if (xName is not null && r.Attribute(System.Xml.Linq.XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Value == xName)
            {
                score += 1000;
            }
            score += r.Attributes().Count(a => attrs.Contains((a.Name, a.Value)));
            if (score > bestScore)
            {
                (best, bestScore) = (r, score);
            }
        }

        return best;
    }

    /// <summary>Offset of the element's name (just after its '&lt;'), from the parser's line info.</summary>
    private static int? StartOffset(LineIndex lines, System.Xml.Linq.XElement el)
    {
        var info = (IXmlLineInfo)el;
        if (!info.HasLineInfo())
        {
            return null;
        }

        int offset = lines.OffsetOf(info.LineNumber, info.LinePosition);
        return offset < 0 ? null : offset;
    }

    /// <summary>Offset of attribute <paramref name="name"/> in <paramref name="el"/>'s start tag, or null.</summary>
    private static int? AttributeOffset(string text, LineIndex lines, System.Xml.Linq.XElement el, string name)
    {
        if (name.Length == 0 || name == el.Name.LocalName || StartOffset(lines, el) is not int start)
        {
            return null;
        }

        int end = TagEnd(text, start);
        if (end < 0)
        {
            return null;
        }

        var m = Regex.Match(text[start..end], @"\s(?<n>" + Regex.Escape(name) + @")\s*=");
        return m.Success ? start + m.Groups["n"].Index : null;
    }

    /// <summary>TX6: index of the '&gt;' ending the tag that contains <paramref name="from"/>, skipping quoted values.</summary>
    internal static int TagEnd(string text, int from)
    {
        char quote = '\0';
        for (int i = from; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c == '"' || c == '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static int SkipTagStart(string text, int offset)
    {
        if (offset < text.Length && text[offset] == '<') offset++;
        if (offset < text.Length && text[offset] == '/') offset++;
        return offset;
    }
}

/// <summary>
/// Start offsets of the lines of a text, for 1-based line/column &lt;-&gt; offset conversion. TX5/TX11: "\r\n", "\n"
/// and a lone "\r" are each one line break, as the XML parser (whose line info WinUI and System.Xml report) and the
/// VS editor count them. TX12: built once in O(n); lookups are O(1) / O(log n).
/// </summary>
internal sealed class LineIndex
{
    private readonly int[] _starts;
    private readonly int _length;

    public LineIndex(string text)
    {
        var starts = new List<int> { 0 };
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            if (c == '\n' || c == '\r')
            {
                starts.Add(i + 1);
            }
        }

        _starts = starts.ToArray();
        _length = text.Length;
    }

    public int LineCount => _starts.Length;

    /// <summary>The offset of a 1-based line/column, or -1 when the line doesn't exist or the column is past its break.</summary>
    public int OffsetOf(int line, int column)
    {
        if (line < 1 || column < 1 || line > _starts.Length)
        {
            return -1;
        }

        int offset = _starts[line - 1] + column - 1;
        return line < _starts.Length && offset >= _starts[line] ? -1 : offset;
    }

    /// <summary>Like <see cref="OffsetOf"/>, but a column past the end of the line clamps to the line's end.</summary>
    public int ClampedOffset(int line, int column)
    {
        if (line < 1 || line > _starts.Length)
        {
            return _length - 1;
        }

        int lineEnd = line < _starts.Length ? _starts[line] - 1 : _length - 1;
        return Math.Min(_starts[line - 1] + Math.Max(column, 1) - 1, lineEnd);
    }

    /// <summary>The 1-based line/column of <paramref name="offset"/>.</summary>
    public (int Line, int Column) PositionOf(int offset)
    {
        int index = Array.BinarySearch(_starts, offset);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, offset - _starts[index] + 1);
    }
}

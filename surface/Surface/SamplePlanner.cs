using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Surface;

/// <summary>What the cleaner does with one <c>{x:Bind}</c> attribute when sample data is on.</summary>
/// <param name="Value">Replacement attribute value; null drops the attribute.</param>
/// <param name="Tag">Sample-rows marker for <see cref="SampleListFiller"/> to add as <c>Tag</c>; null for none.</param>
internal sealed record BindSample(string? Value, string? Tag);

/// <summary>Generated sample data for one document, consumed by <see cref="XamlCleaner"/>.</summary>
internal sealed class SamplePlan
{
    public Dictionary<XAttribute, BindSample> Binds { get; } = new();

    /// <summary>Attributes to add for values the code-behind assigns to named elements.</summary>
    public List<(XElement element, XName name, string value)> Adds { get; } = new();

    /// <summary>Property elements to append for content the code-behind builds (e.g. <c>&lt;TreeView.RootNodes&gt;</c>).</summary>
    public List<(XElement parent, XElement child)> Elements { get; } = new();

    /// <summary>Chart properties the host restores after load (see <see cref="ChartFixup"/>).</summary>
    public List<ChartFixup> ChartFixups { get; } = new();
}

/// <summary>
/// Generates sample values for a page from types alone — nothing in the app is executed or read at runtime.
/// For each <c>{x:Bind}</c> it resolves the binding path against the page class or the template's
/// <c>x:DataType</c> through <see cref="SampleTypeModel"/> (when available), then produces a value from the
/// type, falling back to name conventions and finally to the humanized member name. Bound lists get
/// generated rows (dictionaries keyed by the template's binding paths), and the template's <c>{x:Bind}</c>s
/// become <c>{Binding}</c>s so each row shows its own values. Assignments to named elements in the page's
/// code-behind (outside event handlers) are typed the same way. Deterministic; never throws.
/// </summary>
internal static partial class SamplePlanner
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Design = "http://schemas.microsoft.com/expression/blend/2008";

    internal const int Rows = 3;

    /// <summary>Object-typed properties that display text (string-typed properties always qualify).</summary>
    private static readonly HashSet<string> TextObjectProperties = new(StringComparer.Ordinal)
    {
        "Content", "Header", "Title", "Subtitle", "Description", "Label", "OnContent", "OffContent", "Message",
        "Footer", "PlaceholderText", "Text",
    };

    /// <summary>Boolean properties worth turning on in a preview; others keep their defaults.</summary>
    private static readonly HashSet<string> PreviewBoolProperties = new(StringComparer.Ordinal)
    {
        "IsChecked", "IsOn", "IsEnabled", "IsActive", "IsExpanded", "IsSelected",
    };

    /// <summary>Function names that just format their argument; the argument names the value instead.</summary>
    private static readonly HashSet<string> FormatterNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Format", "ToString", "Convert", "Display", "Show", "Hide", "Text", "Str", "ToText", "Visible", "Collapsed",
    };

    /// <summary><c>Object</c>: a property typed as one of the app's own classes (a control's <c>Customer</c>, <c>Order</c>).</summary>
    internal enum TargetKind { None, Text, Bool, Number, Visibility, Items, Object, Image }

    /// <summary>A resolved binding path: its type (null when unknown) and the member name that labels it.</summary>
    private readonly record struct Resolved(ITypeSymbol? Type, string Name, bool IsFunction, bool IsSimple, bool IsElementRef, ITypeSymbol? Owner = null);

    private sealed class Context
    {
        public required XElement Root { get; init; }
        public SampleTypeModel? Model { get; init; }
        public INamedTypeSymbol? RootType { get; init; }
        public required Dictionary<string, XElement> Named { get; init; }
    }

    public static SamplePlan Plan(XElement root, SampleTypeModel? model)
    {
        var plan = new SamplePlan();
        DesignTimeData.ResetBuilt();
        try
        {
            var rootClass = (string?)root.Attribute(Xaml + "Class");
            var named = new Dictionary<string, XElement>(StringComparer.Ordinal);
            foreach (var el in root.DescendantsAndSelf())
            {
                var name = (string?)el.Attribute(Xaml + "Name") ?? (string?)el.Attribute("Name");
                if (!string.IsNullOrEmpty(name))
                {
                    named.TryAdd(name, el);
                }
            }

            var ctx = new Context
            {
                Root = root,
                Model = model,
                RootType = rootClass is null ? null : model?.FindType(rootClass),
                Named = named,
            };

            var designContexts = new Dictionary<XElement, bool>();
            bool DesignContextApplies(XElement x) =>
                designContexts.TryGetValue(x, out var v) ? v : designContexts[x] = DesignTimeData.ContextApplies(x);
            foreach (var el in root.DescendantsAndSelf().ToList())
            {
                foreach (var a in el.Attributes().ToList())
                {
                    if (!a.IsNamespaceDeclaration && IsXBind(el, a.Value))
                    {
                        try
                        {
                            plan.Binds[a] = PlanChartBind(ctx, el, a, plan) ?? PlanBind(ctx, el, a);
                        }
                        catch (Exception ex)
                        {
                            App.Log($"SAMPLE: {el.Name.LocalName}.{a.Name.LocalName}: {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                    else if (!a.IsNamespaceDeclaration && ClassicBindingHead.IsMatch(a.Value))
                    {
                        try
                        {
                            if (TargetKindOf(ctx, el, a.Name.LocalName) == TargetKind.Image && ImageSharesTextPath(ctx, el, a))
                            {
                                plan.Binds[a] = new BindSample(SampleImage.Uri, null); // BB SD11, as for {x:Bind}
                            }
                            else if (PlanClassicBinding(el, a, DesignContextApplies) is { } literal)
                            {
                                plan.Binds[a] = new BindSample(literal, null);
                            }
                        }
                        catch (Exception ex)
                        {
                            App.Log($"SAMPLE: {el.Name.LocalName}.{a.Name.LocalName}: {ex.GetType().Name}: {ex.Message}");
                        }
                    }
                }
            }

            if (model is not null && rootClass is not null)
            {
                PlanCodeBehind(ctx, rootClass, plan);
                PlanTreeNodes(ctx, rootClass, plan);
            }

            if (model is not null)
            {
                PlanUnboundLists(ctx, plan);
            }
            PlanBindingLists(ctx, plan);
        }
        catch (Exception ex)
        {
            App.Log($"SAMPLE: planning failed: {ex.GetType().Name}: {ex.Message}");
        }
        return plan;
    }

    // ---- {x:Bind} ---------------------------------------------------------------------------------------

    private static BindSample PlanBind(Context ctx, XElement el, XAttribute a)
    {
        var drop = new BindSample(null, null);
        if (a.Name.Namespace != XNamespace.None || a.Name.LocalName.Contains('.') ||
            el.Attribute(Design + a.Name.LocalName) is not null ||
            !XamlCleaner.TryParseBind(a.Value, out var path, out var named))
        {
            return drop; // attached property, d: value wins, or unparsable
        }

        var (kind, propName) = (TargetKindOf(ctx, el, a.Name.LocalName), a.Name.LocalName);
        if (kind == TargetKind.None)
        {
            return drop;
        }

        var template = NearestTemplate(el);
        var scope = template is null ? ctx.RootType : TemplateType(ctx, template);
        var r = Resolve(ctx, el, scope, template is null, path);
        if (r.IsElementRef)
        {
            return drop;
        }

        if (kind == TargetKind.Items)
        {
            if (el.Attribute("Tag") is not null)
            {
                return drop;
            }
            var itemType = r.Type is null ? null : SampleTypeModel.ElementType(r.Type);
            var marker = ListMarker(ctx, el, itemType, r.Name,
                r.IsSimple && !r.IsFunction ? SourceRowsOf(SourceInitializer(r.Owner, r.Name)) : null);
            if (template is not null && !r.IsFunction && RowBindingPath(path, r) is { } listPath)
            {
                // A list inside a row: the row is a real object (SampleObjects fills its collections), so bind its
                // own list and keep the marker for rows that aren't (the filler skips a list the binding filled).
                return new BindSample($"{{Binding {listPath}}}", marker);
            }
            return new BindSample(null, marker);
        }

        if (kind == TargetKind.Image)
        {
            // Image slots get a local placeholder picture: the app's assets aren't reachable and a word renders nothing.
            // Inside a template the row's own member is set to it (ListRows), so bind the row.
            if (template is not null && !r.IsFunction && RowBindingPath(path, r) is { } imagePath && !ImageSharesTextPath(ctx, el, a))
            {
                return new BindSample($"{{Binding {imagePath}}}", null);
            }
            return new BindSample(SampleImage.Uri, null);
        }

        if (kind == TargetKind.Object)
        {
            // Inside an item template the row is a real instance of the item type (see SampleObjects) when the
            // app is built, so hand the row (or a simple member path into it) to the control.
            if (template is null || r.IsFunction)
            {
                return drop;
            }
            var p = path?.Trim() ?? "";
            if (p.Length == 0 || p == ".")
            {
                return new BindSample("{Binding}", null);
            }
            return Regex.IsMatch(p, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$") ? new BindSample($"{{Binding {p}}}", null) : drop;
        }

        if (kind == TargetKind.Text)
        {
            foreach (var key in new[] { "FallbackValue", "TargetNullValue" })
            {
                // BB-045: an explicit empty literal (FallbackValue='') means "show nothing" and is honored too.
                if (named.TryGetValue(key, out var literal) && (literal.Length == 0 || literal[0] != '{'))
                {
                    return new BindSample(literal, null);
                }
            }

            if (template is null && IsInputBox(el))
            {
                // An input box starts with what the page puts in it, usually nothing (its PlaceholderText shows):
                // a generated "Query" or "Draft" reads as typed-in text.
                return !r.IsFunction && r.IsSimple && InitialOfPath(ctx, path) is { IsDefault: false, Value: string { Length: > 0 } s }
                    ? new BindSample(EscapeLiteral(s), null)
                    : drop;
            }

            var text = GlyphSample(el, propName) ?? Shown(TextValue(r.Type, r.Name, 0, r.Owner?.Name));
            if (template is not null && RowBindingPath(path, r) is { } rowPath)
            {
                return new BindSample($"{{Binding {rowPath}, FallbackValue='{QuoteSafe(text)}'}}", null);
            }
            if (template is not null && !r.IsFunction && (path?.Trim() ?? "") is "" or ".")
            {
                // {x:Bind} of the row itself (a list of strings): show the row.
                return new BindSample("{Binding}", null);
            }
            return new BindSample(EscapeLiteral(text), null);
        }

        if (template is null && !r.IsFunction && r.IsSimple && kind is TargetKind.Bool or TargetKind.Visibility or TargetKind.Number &&
            InitialOfPath(ctx, path) is { } initial && InitialLiteral(initial, kind, el, propName) is { } known)
        {
            return new BindSample(known, null);
        }

        if (template is not null && kind is TargetKind.Bool or TargetKind.Visibility && RowBindingPath(path, r) is { } boolPath &&
            (r.Type is null || IsBoolLike(r.Type)))
        {
            // The row varies it (true, false, true), so templates show both states.
            return new BindSample(kind == TargetKind.Bool
                ? $"{{Binding {boolPath}}}"
                : $"{{Binding {boolPath}, Converter={{StaticResource {SampleConverters.VisibilityKey}}}}}", null);
        }

        var literalValue = ScalarValue(kind, propName, r.Type, r.Name, el);
        return new BindSample(literalValue, null);
    }

    private static bool IsInputBox(XElement el) =>
        el.Name.LocalName is "TextBox" or "AutoSuggestBox" or "PasswordBox" or "RichEditBox" or "NumberBox";

    // ---- classic {Binding} (BB-023) ---------------------------------------------------------------------

    private static readonly Regex ClassicBindingHead = new(@"^\s*\{\s*Binding\b", RegexOptions.CultureInvariant);

    /// <summary>
    /// A literal sample for a page-scope classic <c>{Binding}</c> whose data context the preview can't have (none is
    /// set in markup, so at design time it renders empty), or null to leave the binding as written. Bindings that
    /// read another element or an explicit source, carry their own FallbackValue, sit in a template (the row filler
    /// covers those), or fill an input box (which starts empty, as with <c>{x:Bind}</c>) are left alone. A
    /// <c>d:DataContext</c> only counts when it will really be applied (<paramref name="designContextApplies"/>:
    /// producible, on the root or a nested element the preview can find) — otherwise its scope would render blank (BB SD2/SD3).
    /// </summary>
    internal static string? PlanClassicBinding(XElement el, XAttribute a, Func<XElement, bool> designContextApplies)
    {
        var property = a.Name.LocalName;
        if (a.Name.Namespace != XNamespace.None || property.Contains('.') ||
            el.Attribute(Design + property) is not null ||
            !XamlCleaner.TryParseBind(a.Value, out var path, out var named) ||
            named.Keys.Any(k => k is "ElementName" or "RelativeSource" or "Source" or "FallbackValue" or "TargetNullValue") ||
            el.AncestorsAndSelf().Any(x => x.Name.LocalName is "DataTemplate" or "ControlTemplate" or "Setter" ||
                x.Attributes().Any(xa => xa.Name.LocalName == "DataContext" &&
                    (xa.Name.Namespace != Design || designContextApplies(x))) ||
                x.Elements().Any(c => c.Name.LocalName.EndsWith(".DataContext", StringComparison.Ordinal))))
        {
            return null;
        }

        var p = (path ?? string.Empty).Trim();
        if (p.Length > 0 && p != "." && !Regex.IsMatch(p, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$"))
        {
            return null;
        }

        var name = LastIdentifier(p) is { Length: > 0 } last ? last : property;
        switch (TargetKindOf(el, property))
        {
            case TargetKind.Text:
                return IsInputBox(el) ? null : EscapeLiteral(GlyphSample(el, property) ?? Shown(TextValue(null, name, 0)));
            case TargetKind.Number:
                return ScalarValue(TargetKind.Number, property, null, name, el);
            case TargetKind.Bool:
            case TargetKind.Visibility:
                // A converter may invert the value, so only a direct binding gets the sample state.
                return named.ContainsKey("Converter") ? null : ScalarValue(TargetKindOf(el, property), property, null, name, el);
            default:
                return null;
        }
    }

    /// <summary>A neutral Segoe Fluent Icons glyph (Page) for icon slots: generated words render as tofu boxes in an icon font.</summary>
    internal const string SampleGlyph = "\uE7C3";

    /// <summary>
    /// The sample for an icon slot — <see cref="SampleGlyph"/>, or "" when the icon font is the app's own (its code
    /// points are unknown) — or null when <paramref name="property"/> of <paramref name="el"/> isn't an icon slot.
    /// </summary>
    internal static string? GlyphSample(XElement el, string property)
    {
        var font = el.Attribute("FontFamily")?.Value;
        bool appFont = font is not null && (font.Contains("ms-appx", StringComparison.OrdinalIgnoreCase) ||
                                            font.Contains(".ttf", StringComparison.OrdinalIgnoreCase) ||
                                            font.Contains(".otf", StringComparison.OrdinalIgnoreCase));
        if (property == "Glyph" && IsGlyphElement(el))
        {
            return appFont ? "" : SampleGlyph;
        }
        if (property is "Text" or "Content" && font is not null &&
            Regex.IsMatch(font, @"SymbolThemeFontFamily|Segoe Fluent Icons|Segoe MDL2 Assets", RegexOptions.IgnoreCase))
        {
            return SampleGlyph;
        }
        return null;
    }

    private static bool IsGlyphElement(XElement el)
    {
        if (el.Name.LocalName is "FontIcon" or "FontIconSource")
        {
            return true;
        }
        var t = XamlCleaner.ResolveElementType(el);
        return t is not null && (typeof(Microsoft.UI.Xaml.Controls.FontIcon).IsAssignableFrom(t) ||
                                 typeof(Microsoft.UI.Xaml.Controls.FontIconSource).IsAssignableFrom(t));
    }

    private static bool IsBoolLike(ITypeSymbol t)
    {
        if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n) t = n.TypeArguments[0];
        return t.SpecialType == SpecialType.System_Boolean || t.Name == "Visibility";
    }

    /// <summary>A literal for <paramref name="kind"/> from a proven initial value, or null when it doesn't fit.</summary>
    private static string? InitialLiteral(Initial initial, TargetKind kind, XElement el, string property)
    {
        switch (kind)
        {
            case TargetKind.Bool:
                return initial.Value switch
                {
                    bool b => b ? "True" : "False",
                    null when initial.EnumMember is null => "False", // unset bool?
                    _ => null,
                };
            case TargetKind.Visibility:
                if (initial.EnumMember is "Visible" or "Collapsed") return initial.EnumMember;
                return initial.Value switch
                {
                    bool b => b ? "Visible" : "Collapsed",
                    null when initial.EnumMember is null => "Collapsed", // x:Bind of a null bool? or object
                    _ => null,
                };
            case TargetKind.Number when !initial.IsDefault && initial.Value is not null and not bool and not string:
            {
                var d = System.Convert.ToDouble(initial.Value, CultureInfo.InvariantCulture);
                if (d == 0 && property is "Width" or "Height" or "MaxWidth" or "MaxHeight" or "FontSize")
                {
                    return null; // an unset size, not a real zero
                }
                return (IsIntegerTarget(el, property) ? Math.Round(d) : d).ToString(CultureInfo.InvariantCulture);
            }
        }
        return null;
    }

    private static bool IsIntegerTarget(XElement el, string property)
    {
        try
        {
            var t = XamlCleaner.ResolveElementType(el)?.GetProperty(property, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
            t = t is null ? null : Nullable.GetUnderlyingType(t) ?? t;
            return t == typeof(int) || t == typeof(long);
        }
        catch (AmbiguousMatchException)
        {
            return false;
        }
    }

    /// <summary>The <c>{Binding}</c> path for a template text binding that reads its value from the row, or null.</summary>
    private static string? RowBindingPath(string? path, Resolved r)
    {
        if (r.IsFunction || !r.IsSimple || string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        var p = path.Trim();
        return Regex.IsMatch(p, @"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$") ? p : null;
    }

    private static XElement? NearestTemplate(XElement el) =>
        el.AncestorsAndSelf().FirstOrDefault(x => x.Name.LocalName == "DataTemplate");

    private static ITypeSymbol? TemplateType(Context ctx, XElement template)
    {
        var dataType = (string?)template.Attribute(Xaml + "DataType");
        return dataType is null ? null : ResolveXamlType(ctx, template, dataType);
    }

    /// <summary>Resolves a XAML type reference (<c>local:Order</c>, <c>x:String</c>) to a source type.</summary>
    private static ITypeSymbol? ResolveXamlType(Context ctx, XElement scope, string reference)
    {
        if (ctx.Model is null)
        {
            return null;
        }

        var (prefix, local) = reference.Contains(':') ? (reference[..reference.IndexOf(':')], reference[(reference.IndexOf(':') + 1)..]) : ("", reference);
        var ns = scope.GetNamespaceOfPrefix(prefix.Length == 0 ? "xmlns" : prefix)?.NamespaceName ?? (prefix.Length == 0 ? scope.GetDefaultNamespace().NamespaceName : "");
        if (ns == Xaml.NamespaceName)
        {
            var special = local switch
            {
                "String" => SpecialType.System_String,
                "Int32" => SpecialType.System_Int32,
                "Double" => SpecialType.System_Double,
                "Boolean" => SpecialType.System_Boolean,
                _ => SpecialType.None,
            };
            return special == SpecialType.None ? null : ctx.Model.Compilation.GetSpecialType(special);
        }

        var clr = ClrNamespace(ns);
        return clr is null ? null : ctx.Model.FindType(clr + "." + local);
    }

    private static string? ClrNamespace(string xmlns)
    {
        if (xmlns.StartsWith("using:", StringComparison.Ordinal))
        {
            return xmlns[6..];
        }
        if (xmlns.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            var rest = xmlns[14..];
            int semi = rest.IndexOf(';');
            return semi < 0 ? rest : rest[..semi];
        }
        return null;
    }

    private static Resolved Resolve(Context ctx, XElement el, ITypeSymbol? scope, bool atPage, string? path)
    {
        var p = path?.Trim() ?? "";
        // Leading casts: (local:Order)Selected.Name
        while (p.StartsWith('('))
        {
            int close = MatchingParen(p, 0);
            if (close < 0 || close == p.Length - 1)
            {
                return new Resolved(null, "Value", false, false, false);
            }
            p = p[(close + 1)..].TrimStart('.', ' ');
        }

        if (p.Length == 0)
        {
            return new Resolved(scope, scope?.Name ?? "Item", false, true, false);
        }

        int call = XamlCleaner.IndexOfTopLevel(p, '(');
        if (call > 0)
        {
            return ResolveFunction(ctx, el, scope, p, call);
        }

        var segments = XamlCleaner.SplitTopLevel(p, '.') ?? new List<string> { p };
        var first = StripIndexer(segments[0].Trim());
        // {x:Bind SomeElement.Prop} at page scope reads another named element, not data: leave it alone.
        if (atPage && ctx.Named.ContainsKey(first) && (scope is null || SampleTypeModel.MemberType(scope, first) is null))
        {
            return new Resolved(null, first, false, false, true);
        }

        ITypeSymbol? cur = scope;
        ITypeSymbol? owner = scope;
        string last = first;
        bool simple = true;
        foreach (var raw in segments)
        {
            var seg = raw.Trim();
            bool indexed = seg.EndsWith(']');
            simple &= !indexed && !seg.Contains('(');
            last = StripIndexer(seg);
            if (cur is null)
            {
                continue;
            }

            owner = cur;
            var next = SampleTypeModel.MemberType(cur, last);
            if (indexed)
            {
                // BB SD14: Values['Title'] reads the dictionary's value, and is about a Title.
                var key = Regex.Match(seg, @"\[\s*['""]([A-Za-z_]\w*)['""]\s*\]$");
                if (key.Success)
                {
                    last = key.Groups[1].Value;
                }
                if (next is not null)
                {
                    next = DictionaryValueType(next) ?? SampleTypeModel.ElementType(next) ?? next;
                }
            }
            cur = next;
        }

        return new Resolved(cur is { TypeKind: TypeKind.Error } ? null : cur, last, false, simple, false, owner);
    }

    private static ITypeSymbol? DictionaryValueType(ITypeSymbol type) =>
        type is INamedTypeSymbol named
            ? named.AllInterfaces.Append(named).FirstOrDefault(i =>
                i.OriginalDefinition.ToDisplayString() is "System.Collections.Generic.IDictionary<TKey, TValue>"
                    or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")?.TypeArguments[1]
            : null;

    private static Resolved ResolveFunction(Context ctx, XElement el, ITypeSymbol? scope, string p, int call)
    {
        var head = p[..call].Trim();
        int close = MatchingParen(p, call);
        var args = p[(call + 1)..(close > 0 ? close : p.Length)];
        var argList = (XamlCleaner.SplitTopLevel(args, ',') ?? new List<string>()).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
        // BB SD7: the data is the first argument that isn't a literal (String.Format('{0:C}', Price) is about Price).
        var firstArg = argList.FirstOrDefault(x => !IsLiteralArg(x)) ?? "";
        string argName = LastIdentifier(firstArg) ?? BareMethod(head);

        // BB SD7: Name.ToUpper(), Count.ToString('N0'): a transform of the receiver, so show the receiver.
        int lastDot = head.LastIndexOf('.');
        if (lastDot > 0 && !head.Contains(':') && ReceiverTransforms.Contains(head[(lastDot + 1)..]))
        {
            var receiver = Resolve(ctx, el, scope, false, head[..lastDot]);
            return receiver with { IsFunction = true, IsSimple = false };
        }

        ITypeSymbol? owner = scope;
        string method;
        int colon = head.IndexOf(':');
        if (colon > 0)
        {
            // helpers:Format.Hours(...) — a static method on a class in an xmlns-mapped namespace.
            var prefix = head[..colon];
            var rest = head[(colon + 1)..];
            int dot = rest.LastIndexOf('.');
            method = dot < 0 ? rest : rest[(dot + 1)..];
            var ns = ClrNamespace(el.GetNamespaceOfPrefix(prefix)?.NamespaceName ?? "");
            owner = dot < 0 || ns is null ? null : ctx.Model?.FindType(ns + "." + rest[..dot]);
        }
        else
        {
            var parts = head.Split('.');
            method = parts[^1];
            foreach (var part in parts[..^1])
            {
                owner = owner is null ? null : SampleTypeModel.MemberType(owner, part.Trim());
            }
        }

        var type = owner is null ? null : SampleTypeModel.MemberType(owner, method);
        if (type is { TypeKind: TypeKind.Error })
        {
            type = null;
        }
        if (firstArg.Length == 0)
        {
            // GetTitle() reads as its Title.
            return new Resolved(type, BareMethod(method), true, false, false);
        }
        if (Regex.IsMatch(method, "Initials?$") && type is null or { SpecialType: SpecialType.System_String })
        {
            return new Resolved(null, "__initials", true, false, false);
        }
        if (type is null or { SpecialType: SpecialType.System_String } || FormatterNames.Contains(method))
        {
            // FormatPrice(Price), Describe(Order): text about the argument, so show the argument.
            var arg = Regex.IsMatch(firstArg, @"^[A-Za-z_][\w.]*$") ? Resolve(ctx, el, scope, false, firstArg) : default;
            return new Resolved(arg.Name is null ? null : arg.Type, argName, true, false, false, arg.Owner);
        }
        return new Resolved(type, argName, true, false, false);
    }

    /// <summary>String transforms that keep their receiver's meaning: <c>Name.ToUpper()</c> still shows a name.</summary>
    private static readonly HashSet<string> ReceiverTransforms = new(StringComparer.Ordinal)
    {
        "ToUpper", "ToLower", "ToUpperInvariant", "ToLowerInvariant", "Trim", "TrimStart", "TrimEnd", "ToString",
        "Substring", "PadLeft", "PadRight", "Replace", "Normalize",
    };

    /// <summary>A quoted string, number, bool, or null argument: it says nothing about the bound data.</summary>
    private static bool IsLiteralArg(string arg) =>
        arg.Length > 0 && (arg[0] is '\'' or '"' || char.IsDigit(arg[0]) || arg[0] == '-' ||
                           arg is "x:True" or "x:False" or "x:Null" or "true" or "false" or "null");

    /// <summary>GetTitle -> Title, String.Format -> Format; never empty.</summary>
    private static string BareMethod(string head)
    {
        var method = head[(Math.Max(head.LastIndexOf('.'), head.LastIndexOf(':')) + 1)..].Trim();
        var bare = Regex.Replace(method, "^(Get|Format|Compute|Calc|Calculate|Build|Make|To)(?=[A-Z])", "");
        return bare.Length > 0 ? bare : method.Length > 0 ? method : "Value";
    }

    private static string? LastIdentifier(string expr)
    {
        var m = Regex.Match(expr, @"([A-Za-z_]\w*)\s*(\[[^\]]*\])?\s*$");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string StripIndexer(string seg)
    {
        int b = seg.IndexOf('[');
        return (b >= 0 ? seg[..b] : seg).Trim();
    }

    private static int MatchingParen(string s, int open)
    {
        int depth = 0;
        for (int i = open; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')' && --depth == 0) return i;
        }
        return -1;
    }

    // ---- target property ----------------------------------------------------------------------------------

    internal static TargetKind TargetKindOf(XElement el, string property) => TargetKindOf(null, el, property);

    private static TargetKind TargetKindOf(Context? ctx, XElement el, string property)
    {
        if (property is "TabItemsSource" or "MenuItemsSource")
        {
            return XamlCleaner.ResolveElementType(el)?.GetProperty(property, BindingFlags.Public | BindingFlags.Instance) is not null
                ? TargetKind.Items
                : TargetKind.None;
        }
        if (property == "ItemsSource")
        {
            var t = XamlCleaner.ResolveElementType(el);
            if (t is not null)
            {
                return typeof(Microsoft.UI.Xaml.FrameworkElement).IsAssignableFrom(t) &&
                       t.GetProperty("ItemsSource", BindingFlags.Public | BindingFlags.Instance) is not null
                    ? TargetKind.Items
                    : TargetKind.None;
            }
            return ctx?.Model is not null && SourcePropertyType(ctx, el, property) is not null ? TargetKind.Items : TargetKind.None;
        }

        var type = XamlCleaner.ResolveElementType(el);
        if (type is not null)
        {
            PropertyInfo? prop;
            try
            {
                prop = type.GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            }
            catch (AmbiguousMatchException)
            {
                return TargetKind.None;
            }

            if (prop is null || !prop.CanWrite)
            {
                return TargetKind.None;
            }
            return KindOf(prop.PropertyType, property);
        }

        if (ctx?.Model is null)
        {
            return TargetKind.None;
        }

        var sym = SourcePropertyType(ctx, el, property);
        return sym is null ? TargetKind.None : KindOf(sym, property);
    }

    private static ITypeSymbol? SourcePropertyType(Context ctx, XElement el, string property)
    {
        var clr = ClrNamespace(el.Name.NamespaceName);
        var owner = clr is null ? null : ctx.Model!.FindType(clr + "." + el.Name.LocalName);
        return owner is null ? null : SampleTypeModel.MemberType(owner, property);
    }

    private static TargetKind KindOf(Type t, string property)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(Uri) && property == "UriSource") return TargetKind.Image; // <BitmapImage UriSource="{x:Bind Photo}" />
        if (t == typeof(string)) return TargetKind.Text;
        if (t == typeof(object)) return TextObjectProperties.Contains(property) ? TargetKind.Text : TargetKind.None;
        if (t == typeof(bool)) return TargetKind.Bool;
        if (t == typeof(double) || t == typeof(float) || t == typeof(int) || t == typeof(long)) return TargetKind.Number;
        if (t.FullName == "Microsoft.UI.Xaml.Visibility") return TargetKind.Visibility;
        for (var b = t; b is not null; b = b.BaseType)
        {
            if (b.FullName == "Microsoft.UI.Xaml.Media.ImageSource") return TargetKind.Image;
        }
        if ((t.IsClass || t.IsInterface) && !IsPlatformNamespace(t.Namespace)) return TargetKind.Object;
        return TargetKind.None;
    }

    private static bool IsPlatformNamespace(string? ns) =>
        ns is null || ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) ||
        ns.StartsWith("Microsoft.", StringComparison.Ordinal) || ns.StartsWith("Windows.", StringComparison.Ordinal) ||
        ns.StartsWith("WinRT", StringComparison.Ordinal);

    private static TargetKind KindOf(ITypeSymbol t, string property)
    {
        if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n) t = n.TypeArguments[0];
        if (property == "ItemsSource") return TargetKind.Items;
        switch (t.SpecialType)
        {
            case SpecialType.System_String: return TargetKind.Text;
            case SpecialType.System_Object: return TextObjectProperties.Contains(property) ? TargetKind.Text : TargetKind.None;
            case SpecialType.System_Boolean: return TargetKind.Bool;
            case SpecialType.System_Double: case SpecialType.System_Single: case SpecialType.System_Int32: case SpecialType.System_Int64:
            case SpecialType.System_Decimal:
                return TargetKind.Number;
        }
        if (t.Name == "Visibility") return TargetKind.Visibility;
        for (var b = t; b is not null; b = b.BaseType)
        {
            if (b.Name == "ImageSource" && b.ContainingNamespace?.ToDisplayString() == "Microsoft.UI.Xaml.Media") return TargetKind.Image;
        }
        return t.TypeKind is TypeKind.Class or TypeKind.Interface && t.Locations.Any(l => l.IsInSource)
            ? TargetKind.Object
            : TargetKind.None;
    }

    // ---- lists --------------------------------------------------------------------------------------------

    /// <summary>The member path a classic <c>{Binding X}</c> reads from its row, or null.</summary>
    private static string? ClassicRowPath(string value) =>
        Regex.Match(value, @"^\{\s*Binding\s+(?:Path\s*=\s*)?([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s*[,}]") is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>
    /// BB SD11: whether a template image's <paramref name="source"/> binding reads a row member that the same template
    /// also shows as text. One value can't be both a loadable image location (the placeholder's file path) and text a
    /// reader should see, so the image shows the placeholder directly and the row member gets text ("image.png").
    /// </summary>
    private static bool ImageSharesTextPath(Context ctx, XElement image, XAttribute source)
    {
        if (NearestTemplate(image) is not { } template)
        {
            return false;
        }
        string? PathOf(XElement el, XAttribute a) =>
            IsXBind(el, a.Value) ? (XamlCleaner.TryParseBind(a.Value, out var p, out _) ? p?.Trim() : null) : ClassicRowPath(a.Value);
        if (PathOf(image, source) is not { Length: > 0 } path || path == ".")
        {
            return false;
        }
        foreach (var el in template.Descendants())
        {
            if (NearestTemplate(el) != template)
            {
                continue;
            }
            foreach (var a in el.Attributes())
            {
                if (!a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && PathOf(el, a) == path &&
                    TargetKindOf(ctx, el, a.Name.LocalName) == TargetKind.Text && GlyphSample(el, a.Name.LocalName) is null)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Generated rows for a list of <paramref name="itemType"/>, and the type the filler should build them as.</summary>
    private static List<object> ListRows(Context ctx, XElement list, ITypeSymbol? itemType, string label, out string? typeName, SourceRows? source = null)
    {
        var paths = new Dictionary<string, (ITypeSymbol? type, string name, TargetKind kind, string? owner, string? glyph)>(StringComparer.Ordinal);
        foreach (var template in TemplatesFor(ctx, list, itemType))
        {
            var scope = TemplateType(ctx, template) ?? itemType;
            foreach (var el in template.Descendants())
            {
                if (NearestTemplate(el) != template)
                {
                    continue;
                }
                foreach (var a in el.Attributes())
                {
                    if (a.IsNamespaceDeclaration || a.Name.Namespace != XNamespace.None)
                    {
                        continue;
                    }
                    string? path;
                    if (IsXBind(el, a.Value))
                    {
                        if (!XamlCleaner.TryParseBind(a.Value, out path, out _)) continue;
                    }
                    else if (ClassicRowPath(a.Value) is { } classic)
                    {
                        path = classic; // a classic {Binding} reads the same row
                    }
                    else
                    {
                        continue;
                    }
                    var kind = TargetKindOf(ctx, el, a.Name.LocalName);
                    if (kind is not (TargetKind.Text or TargetKind.Bool or TargetKind.Visibility or TargetKind.Image) ||
                        (kind == TargetKind.Image && ImageSharesTextPath(ctx, el, a)))
                    {
                        continue; // BB SD11: that image shows the placeholder directly; the row member is text
                    }
                    var r = Resolve(ctx, el, scope, false, path);
                    if (RowBindingPath(path, r) is { } rowPath && (kind is TargetKind.Text or TargetKind.Image || r.Type is null || IsBoolLike(r.Type)))
                    {
                        var glyph = kind == TargetKind.Text ? GlyphSample(el, a.Name.LocalName) : null;
                        if (glyph is not null && paths.TryGetValue(rowPath, out var seen) && seen.glyph is null)
                        {
                            paths[rowPath] = seen with { glyph = glyph }; // an icon slot wins: text in an icon font is tofu
                        }
                        else if (kind is TargetKind.Text or TargetKind.Image && paths.TryGetValue(rowPath, out var flag) &&
                                 (flag.kind is TargetKind.Bool or TargetKind.Visibility || (kind == TargetKind.Text && flag.kind == TargetKind.Image && glyph is null)))
                        {
                            // BB SD14: a member shown as text and also gating visibility is text, not True/False.
                            // BB SD11: one shown as text anywhere is a file name, never the placeholder's file path.
                            paths[rowPath] = (r.Type, r.Name, kind, r.Owner?.Name, glyph);
                        }
                        paths.TryAdd(rowPath, (r.Type, r.Name, kind, r.Owner?.Name, glyph));
                    }
                }
            }
        }

        int count = source?.Count ?? Rows;
        var rows = new List<object>(count);
        var rowName = itemType is null || itemType.SpecialType != SpecialType.None || !itemType.Locations.Any(l => l.IsInSource)
            ? Singular(label) // a list of strings or numbers: name its rows after the list ("Tag", "Tag 2")
            : itemType.Name;
        for (int i = 0; i < count; i++)
        {
            if (paths.Count == 0)
            {
                rows.Add(source?.Values is { } values && i < values.Count ? values[i] : Shown(TextValue(itemType, rowName, i)));
                continue;
            }

            var row = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var (path, (type, name, kind, owner, glyph)) in paths)
            {
                var segs = path.Split('.');
                var node = row;
                bool ok = true;
                for (int s = 0; s < segs.Length - 1 && ok; s++)
                {
                    if (!node.TryGetValue(segs[s], out var child))
                    {
                        child = new Dictionary<string, object>(StringComparer.Ordinal);
                        node[segs[s]] = child;
                    }
                    if (child is Dictionary<string, object> d) node = d; else ok = false;
                }
                if (ok && !node.ContainsKey(segs[^1]))
                {
                    node[segs[^1]] = kind switch
                    {
                        TargetKind.Text => glyph ?? Shown(TextValue(type, name, i, owner)),
                        TargetKind.Image => SampleImage.Uri,
                        _ => i % 2 == 0,
                    };
                }
            }
            rows.Add(row);
        }

        // A platform list with no template shows each row's ToString(): readable text beats "App.Order".
        bool showsToString = paths.Count == 0 && IsPlatformElement(list) && !TemplatesFor(ctx, list, null).Any() &&
            !list.Attributes().Any(a => a.Name.LocalName is "ItemTemplate" or "ItemTemplateSelector" or "DisplayMemberPath") &&
            !list.Elements().Any(e => e.Name.LocalName.EndsWith(".ItemTemplate", StringComparison.Ordinal) ||
                                      e.Name.LocalName.EndsWith(".ItemTemplateSelector", StringComparison.Ordinal));
        typeName = itemType is not null && !showsToString ? ReflectionName(itemType) : null;
        return rows;
    }

    /// <summary><c>__wxp-sample:{label}|{rows JSON}</c> for a list of <paramref name="itemType"/>.</summary>
    private static string ListMarker(Context ctx, XElement list, ITypeSymbol? itemType, string label, SourceRows? source = null)
    {
        // The template's x:DataType is what the rows are rendered as; when it is unrelated to the source's element
        // type (a same-named class in another namespace), build rows the template can actually bind.
        if (itemType is not null && TemplateItemType(ctx, list) is { } templateType &&
            !Derives(itemType, templateType) && !Derives(templateType, itemType))
        {
            itemType = templateType;
        }
        var rows = ListRows(ctx, list, itemType, label, out var typeName, source);
        var glyphs = typeName is null ? null : GlyphMembers(list);
        var json = typeName is null
            ? JsonSerializer.Serialize(rows)
            : JsonSerializer.Serialize(glyphs is { Count: > 0 }
                ? new Dictionary<string, object> { ["type"] = typeName, ["rows"] = rows, ["glyphs"] = glyphs }
                : new Dictionary<string, object> { ["type"] = typeName, ["rows"] = rows });
        return SampleListFiller.TagPrefix + label + "|" + json;
    }

    /// <summary>
    /// Members bound to an icon slot anywhere in <paramref name="list"/>'s templates, nested lists included: typed
    /// rows (<see cref="SampleObjects"/>) fill them with a glyph, since a generated word in an icon font is tofu.
    /// </summary>
    private static List<string> GlyphMembers(XElement list)
    {
        var names = new List<string>();
        foreach (var el in list.Descendants())
        {
            foreach (var a in el.Attributes())
            {
                if (a.IsNamespaceDeclaration || a.Name.Namespace != XNamespace.None || GlyphSample(el, a.Name.LocalName) is null)
                {
                    continue;
                }
                string? path = null;
                if (IsXBind(el, a.Value))
                {
                    XamlCleaner.TryParseBind(a.Value, out path, out _);
                }
                else if (Regex.Match(a.Value, @"^\{\s*Binding\s+(?:Path\s*=\s*)?([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\s*[,}]") is { Success: true } m)
                {
                    path = m.Groups[1].Value;
                }
                if (path is not null && Regex.Match(path.Trim(), @"([A-Za-z_]\w*)$") is { Success: true } last &&
                    !names.Contains(last.Groups[1].Value))
                {
                    names.Add(last.Groups[1].Value);
                }
            }
        }
        return names;
    }

    /// <summary>True when <paramref name="type"/> is, derives from, or implements <paramref name="baseType"/>.</summary>
    private static bool Derives(ITypeSymbol type, ITypeSymbol baseType)
    {
        for (var cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur, baseType)) return true;
        }
        return type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, baseType));
    }

    /// <summary>
    /// <c>Ns.Outer+Inner</c> for an app-defined class or struct (what <see cref="Type.GetType(string)"/> expects),
    /// or null for framework, generic, enum and special types, which rows never need to construct.
    /// </summary>
    internal static string? ReflectionName(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named || named.IsGenericType || type.SpecialType != SpecialType.None ||
            type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || !type.Locations.Any(l => l.IsInSource))
        {
            return null;
        }
        var name = named.MetadataName;
        for (var outer = named.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            if (outer.IsGenericType) return null;
            name = outer.MetadataName + "+" + name;
        }
        var ns = named.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() + "." : "";
        return ns + name;
    }

    /// <summary>The item templates that render <paramref name="list"/>'s rows.</summary>
    private static IEnumerable<XElement> TemplatesFor(Context ctx, XElement list, ITypeSymbol? itemType)
    {
        var found = new List<XElement>();
        foreach (var t in list.Descendants().Where(d => d.Name.LocalName == "DataTemplate"))
        {
            var owner = t.Ancestors().FirstOrDefault(x => x.Attribute("ItemsSource") is not null || x == list);
            if (owner == list)
            {
                found.Add(t);
            }
        }

        foreach (var attr in new[] { "ItemTemplate", "ContentTemplate", "TabItemTemplate", "MenuItemTemplate" })
        {
            var v = (string?)list.Attribute(attr);
            var m = v is null ? null : Regex.Match(v, @"^\{\s*(?:Static|Theme)Resource\s+([^}\s]+)\s*\}$");
            if (m is { Success: true })
            {
                var key = m.Groups[1].Value;
                found.AddRange(ctx.Root.DescendantsAndSelf().Where(e =>
                    e.Name.LocalName == "DataTemplate" &&
                    ((string?)e.Attribute(Xaml + "Key") ?? (string?)e.Attribute(Xaml + "Name")) == key));
            }
        }

        if (itemType is not null)
        {
            found.AddRange(ctx.Root.Descendants().Where(e =>
                e.Name.LocalName == "DataTemplate" &&
                SymbolEqualityComparer.Default.Equals(TemplateType(ctx, e), itemType)));
        }
        return found.Distinct();
    }

    /// <summary>The first app-defined <c>x:DataType</c> among <paramref name="list"/>'s own item/cell templates.</summary>
    private static ITypeSymbol? TemplateItemType(Context ctx, XElement list) =>
        TemplatesFor(ctx, list, null)
            .Select(t => TemplateType(ctx, t))
            .FirstOrDefault(t => t is not null && t.SpecialType == SpecialType.None && t.Locations.Any(l => l.IsInSource));

    /// <summary>
    /// Items controls with no <c>ItemsSource</c> in markup (filled from code the planner can't follow) still get
    /// sample rows when their templates declare an app-defined row type. Lists with inline items are left alone.
    /// </summary>
    private static void PlanUnboundLists(Context ctx, SamplePlan plan)
    {
        var tagged = new HashSet<XElement>(plan.Adds.Where(a => a.name == "Tag").Select(a => a.element));
        foreach (var el in ctx.Root.Descendants())
        {
            try
            {
                if (el.Attribute("ItemsSource") is not null || el.Attribute("Tag") is not null || tagged.Contains(el) ||
                    el.Name.LocalName == "DataTemplate" || NearestTemplate(el) is not null ||
                    el.Elements().Any(c => !c.Name.LocalName.Contains('.')) ||
                    TargetKindOf(ctx, el, "ItemsSource") != TargetKind.Items ||
                    TemplateItemType(ctx, el) is not { } itemType)
                {
                    continue;
                }
                var label = (string?)el.Attribute(Xaml + "Name") ?? (string?)el.Attribute("Name") ?? itemType.Name + "s";
                plan.Adds.Add((el, "Tag", ListMarker(ctx, el, itemType, label)));
            }
            catch (Exception ex)
            {
                App.Log($"SAMPLE: unbound list {el.Name.LocalName}: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private static string Singular(string label)
    {
        var l = label.Trim('{', '}');
        if (l.EndsWith("ies", StringComparison.Ordinal)) return l[..^3] + "y";
        if (l.EndsWith("s", StringComparison.Ordinal) && !l.EndsWith("ss", StringComparison.Ordinal)) return l[..^1];
        return l;
    }

    // ---- code-behind --------------------------------------------------------------------------------------

    private static void PlanCodeBehind(Context ctx, string rootClass, SamplePlan plan)
    {
        var done = new HashSet<(XElement, string)>();
        foreach (var (target, prop, value, model, method) in ctx.Model!.Assignments(rootClass))
        {
            try
            {
                if (!ctx.Named.TryGetValue(target, out var el) || IsEventHandlerCode(value, method) ||
                    el.Attribute(prop) is not null || el.Attribute(Design + prop) is not null ||
                    MarkupSetsAsElement(el, prop) || !done.Add((el, prop)))
                {
                    continue;
                }

                // Add-only: code-behind may give an element content (text, list rows) but never change its state.
                // Visibility/bool/number writes are usually conditional (`else Card.Visibility = Collapsed` when data
                // is missing), and applying them hides or disables exactly what sample data is meant to show.
                var kind = TargetKindOf(ctx, el, prop);
                if (kind is not (TargetKind.Text or TargetKind.Items or TargetKind.Image))
                {
                    continue;
                }
                if (kind == TargetKind.Text && IsInputBox(el) && value is not LiteralExpressionSyntax { Token.ValueText.Length: > 0 })
                {
                    continue; // SetQuery(query) => Box.Text = query: the box starts empty, not with "Query"
                }
                string? literal = kind switch
                {
                    TargetKind.Text => EscapeLiteral(value is not LiteralExpressionSyntax && GlyphSample(el, prop) is { } glyph ? glyph : TextOf(value, model, target)),
                    TargetKind.Image => SampleImage.Uri, // Img.Source = new BitmapImage(...): the app's picture isn't reachable
                    _ => null,
                };

                if (kind == TargetKind.Items && el.Attribute("Tag") is null)
                {
                    var t = model.GetTypeInfo(value).Type;
                    var itemType = (t is null or { TypeKind: TypeKind.Error } ? null : SampleTypeModel.ElementType(t))
                        ?? TemplateItemType(ctx, el);
                    if (itemType is not null)
                    {
                        var init = value is IdentifierNameSyntax or MemberAccessExpressionSyntax
                            ? model.GetSymbolInfo(value).Symbol is (IPropertySymbol or IFieldSymbol) and { ContainingType: { } owner } member
                                ? SourceInitializer(owner, member.Name)
                                : null
                            : value;
                        plan.Adds.Add((el, "Tag", ListMarker(ctx, el, itemType, LastName(value) ?? target, SourceRowsOf(init))));
                    }
                    continue;
                }

                if (literal is not null)
                {
                    plan.Adds.Add((el, prop, literal));
                }
            }
            catch (Exception ex)
            {
                App.Log($"SAMPLE: code-behind {target}.{prop}: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // Members a XAML element's implicit (child) content commonly lands in.
    private static readonly HashSet<string> ImplicitContentMembers = new(StringComparer.Ordinal) { "Content", "Child", "Text" };

    /// <summary>
    /// True when markup already sets <paramref name="prop"/> without an attribute: a <c>&lt;Type.Prop&gt;</c> property
    /// element, or — for a content-like member — child elements or text. Adding the attribute too fails Load with
    /// "property is set more than once".
    /// </summary>
    internal static bool MarkupSetsAsElement(XElement el, string prop)
    {
        string suffix = "." + prop;
        bool hasImplicit = false;
        foreach (var child in el.Elements())
        {
            if (child.Name.LocalName.Contains('.'))
            {
                if (child.Name.LocalName.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else
            {
                hasImplicit = true;
            }
        }

        if (!ImplicitContentMembers.Contains(prop))
        {
            return false;
        }
        return hasImplicit || el.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value));
    }

    /// <summary>
    /// True for code that runs in response to user input (a handler with an <c>…EventArgs</c> parameter, or a lambda
    /// subscribed to an event) — such values describe an interaction, not the page's initial state. Load and
    /// navigation handlers are kept.
    /// </summary>
    private static bool IsEventHandlerCode(SyntaxNode node, BaseMethodDeclarationSyntax? method)
    {
        // RefreshButton_Click is a click, whatever it refreshes.
        static bool InitialState(string name) =>
            !Regex.IsMatch(name, "Click|Tapped|Changed|Changing|Pressed|Released|Toggled|Checked|Invoked|Submitted|Selected|KeyDown|KeyUp|Drop|Drag",
                RegexOptions.IgnoreCase) &&
            Regex.IsMatch(name, "Load|Navigat|Activat|Init|Construct|Refresh|Populate|Render|Update|Bind", RegexOptions.IgnoreCase);

        foreach (var lambda in node.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (lambda.Parent is AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.AddAssignmentExpression } sub)
            {
                var ev = sub.Left is MemberAccessExpressionSyntax ma ? ma.Name.Identifier.Text : sub.Left.ToString();
                if (!InitialState(ev)) return true;
            }
        }

        if (method is MethodDeclarationSyntax m &&
            (m.ParameterList.Parameters.Any(p => p.Type?.ToString().EndsWith("EventArgs", StringComparison.Ordinal) == true) ||
             m.ParameterList.Parameters is [{ Type: var first, Identifier.Text: "sender" }, ..] && first?.ToString().TrimEnd('?') == "object"))
        {
            return !InitialState(m.Identifier.Text); // (object sender, …): an event handler, typed args or not
        }
        return false;
    }

    /// <summary>Display text for a code-behind string expression, generating every non-literal part.</summary>
    private static string TextOf(ExpressionSyntax expr, SemanticModel model, string target)
    {
        switch (expr)
        {
            case LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression):
                return lit.Token.ValueText;
            case InterpolatedStringExpressionSyntax interp:
            {
                var sb = new StringBuilder();
                foreach (var part in interp.Contents)
                {
                    sb.Append(part switch
                    {
                        InterpolatedStringTextSyntax t => interp.StringStartToken.Text.StartsWith("$$", StringComparison.Ordinal)
                            ? t.TextToken.ValueText
                            : t.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}"),
                        InterpolationSyntax h => Hole(h.Expression, model,
                            h.AlignmentClause?.Value.ToString(), h.FormatClause?.FormatStringToken.ValueText),
                        _ => "",
                    });
                }
                return sb.ToString();
            }
            case ParenthesizedExpressionSyntax p:
                return TextOf(p.Expression, model, target);
            case ConditionalExpressionSyntax c:
                return TextOf(c.WhenTrue, model, target);
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.AddExpression):
                return TextOf(b.Left, model, target) + TextOf(b.Right, model, target);
            case BinaryExpressionSyntax b when b.IsKind(SyntaxKind.CoalesceExpression):
                return b.Right is LiteralExpressionSyntax ? TextOf(b.Right, model, target) : TextOf(b.Left, model, target);
            case SwitchExpressionSyntax s when s.Arms.Count > 0:
                return TextOf(s.Arms[0].Expression, model, target);
            case InvocationExpressionSyntax inv when JoinedText(inv, model) is { } joined:
                return joined;
            case InvocationExpressionSyntax inv when IsStringFormat(inv, out var format, out var args):
                // BB SD6: honor {0,8:N2} and unescape {{ }} the way string.Format does.
                return Regex.Replace(format, @"\{\{|\}\}|\{(\d+)\s*(?:,\s*(-?\d+))?\s*(?::([^}]*))?\}", m =>
                {
                    if (m.Value is "{{" or "}}") return m.Value[..1];
                    int n = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    return n < args.Count
                        ? Hole(args[n], model, m.Groups[2].Success ? m.Groups[2].Value : null, m.Groups[3].Success ? m.Groups[3].Value : null)
                        : m.Value;
                });
            default:
                return Hole(expr, model);
        }
    }

    /// <summary><c>string.Join(", ", Tags)</c> / <c>string.Concat(...)</c>: sample elements joined the same way.</summary>
    private static string? JoinedText(InvocationExpressionSyntax inv, SemanticModel model)
    {
        if (inv.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Join" or "Concat" } ma ||
            ma.Expression.ToString() is not ("string" or "String" or "System.String") ||
            inv.ArgumentList.Arguments.Count == 0)
        {
            return null;
        }
        var all = inv.ArgumentList.Arguments.Select(a => a.Expression).ToList();
        var separator = "";
        if (ma.Name.Identifier.Text == "Join")
        {
            separator = all[0] is LiteralExpressionSyntax sep ? sep.Token.ValueText : ", ";
            all.RemoveAt(0);
        }
        if (all.Count != 1)
        {
            return string.Join(separator, all.Select(a => TextOf(a, model, "")));
        }

        // One collection argument, perhaps projected: Items.Select(i => i.Name).
        var source = all[0];
        string? name = null;
        ITypeSymbol? elementType = null;
        if (source is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "Select" } sel } proj &&
            proj.ArgumentList.Arguments.FirstOrDefault()?.Expression is LambdaExpressionSyntax { ExpressionBody: { } body })
        {
            name = LastName(body);
            elementType = TryType(body, model);
            source = sel.Expression;
        }
        var sourceType = TryType(source, model);
        elementType ??= sourceType is null ? null : SampleTypeModel.ElementType(sourceType);
        name ??= Singular(LastName(source) ?? "Item");
        return string.Join(separator, Enumerable.Range(0, Rows).Select(i => Shown(TextValue(elementType, name, i))));
    }

    private static ITypeSymbol? TryType(ExpressionSyntax expr, SemanticModel model)
    {
        try
        {
            return model.GetTypeInfo(expr).Type is { TypeKind: not TypeKind.Error } t ? t : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsStringFormat(InvocationExpressionSyntax inv, out string format, out List<ExpressionSyntax> args)
    {
        format = "";
        args = new List<ExpressionSyntax>();
        if (inv.Expression is not MemberAccessExpressionSyntax { Name.Identifier.Text: "Format" } ma ||
            ma.Expression.ToString() is not ("string" or "String" or "System.String") ||
            inv.ArgumentList.Arguments.Count == 0)
        {
            return false;
        }

        var all = inv.ArgumentList.Arguments.Select(a => a.Expression).ToList();
        if (all[0] is not LiteralExpressionSyntax lit || !lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            all.RemoveAt(0); // IFormatProvider overload
            if (all.Count == 0 || all[0] is not LiteralExpressionSyntax lit2 || !lit2.IsKind(SyntaxKind.StringLiteralExpression))
            {
                return false;
            }
            lit = lit2;
        }
        format = lit.Token.ValueText;
        args = all.Skip(1).ToList();
        return true;
    }

    /// <summary>A generated value for one non-literal piece of a code-behind string.</summary>
    private static string Hole(ExpressionSyntax expr, SemanticModel model, string? alignment = null, string? format = null)
    {
        if (expr is LiteralExpressionSyntax lit)
        {
            return Formatted(lit.Token.Value ?? lit.Token.ValueText, alignment, format);
        }
        if (expr is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ToString" } ts } call)
        {
            expr = ts.Expression;
            // Count.ToString("N0") formats the same way a hole does.
            if (format is null && call.ArgumentList.Arguments.FirstOrDefault()?.Expression is LiteralExpressionSyntax f &&
                f.IsKind(SyntaxKind.StringLiteralExpression))
            {
                format = f.Token.ValueText;
            }
        }

        ITypeSymbol? type = null;
        try
        {
            type = model.GetTypeInfo(expr).Type;
        }
        catch
        {
            // unresolvable: name-based
        }
        if (type is { TypeKind: TypeKind.Error })
        {
            type = null;
        }
        var name = LastName(expr) ?? "Value";
        if ((alignment ?? format) is not null && type is not null)
        {
            var t = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nt ? nt.TypeArguments[0] : type;
            object? typed = t.SpecialType switch
            {
                SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_Int32 or
                SpecialType.System_Int64 or SpecialType.System_UInt16 or SpecialType.System_UInt32 or SpecialType.System_UInt64
                    => FitInt(IntByName(name, 0), t.SpecialType, 0),
                SpecialType.System_Single or SpecialType.System_Double => DoubleByName(name, 0),
                SpecialType.System_Decimal => (decimal)DoubleByName(name, 0),
                SpecialType.System_DateTime => SampleDate(0),
                _ => t.Name == "DateTimeOffset" ? new DateTimeOffset(SampleDate(0)) : null,
            };
            if (typed is not null)
            {
                return Formatted(typed, alignment, format);
            }
        }
        return Formatted(Shown(TextValue(type, name, 0)), alignment, null);
    }

    /// <summary>string.Format's own rendering of <c>{0,alignment:format}</c>; the plain value when the spec is bad.</summary>
    private static string Formatted(object value, string? alignment, string? format)
    {
        if (alignment is null && format is null)
        {
            return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
        }
        try
        {
            return string.Format(CultureInfo.CurrentCulture, "{0" + (alignment is null ? "" : "," + alignment.Trim()) +
                (format is null ? "" : ":" + format.Replace("{", "{{").Replace("}", "}}")) + "}", value);
        }
        catch (FormatException)
        {
            return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
        }
    }

    private static string? LastName(ExpressionSyntax expr) => expr switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        MemberAccessExpressionSyntax ma => ma.Name.Identifier.Text,
        InvocationExpressionSyntax inv => LastName(inv.Expression),
        ElementAccessExpressionSyntax ea => LastName(ea.Expression),
        ConditionalAccessExpressionSyntax ca => ca.WhenNotNull is MemberBindingExpressionSyntax mb ? mb.Name.Identifier.Text : LastName(ca.Expression),
        CastExpressionSyntax c => LastName(c.Expression),
        ParenthesizedExpressionSyntax p => LastName(p.Expression),
        PostfixUnaryExpressionSyntax pu => LastName(pu.Operand),
        _ => null,
    };

    // ---- value generation ---------------------------------------------------------------------------------

    /// <summary>
    /// Display text for a value of <paramref name="type"/> named <paramref name="name"/> in row <paramref name="index"/>:
    /// from the type when known, else from the name.
    /// </summary>
    internal static string TextValue(ITypeSymbol? type, string name, int index, string? owner = null)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n)
        {
            type = n.TypeArguments[0];
        }

        if (type is null || type.TypeKind == TypeKind.Error)
        {
            return TextByName(name, index, owner);
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_String:
            case SpecialType.System_Object:
                return TextByName(name, index, owner);
            case SpecialType.System_Boolean:
                return index % 2 == 0 ? "True" : "False";
            case SpecialType.System_Byte: case SpecialType.System_SByte: case SpecialType.System_Int16: case SpecialType.System_Int32: case SpecialType.System_Int64:
            case SpecialType.System_UInt16: case SpecialType.System_UInt32: case SpecialType.System_UInt64:
                return FitInt(IntByName(name, index), type.SpecialType, index).ToString(CultureInfo.CurrentCulture);
            case SpecialType.System_Single: case SpecialType.System_Double: case SpecialType.System_Decimal:
                return DoubleByName(name, index).ToString("0.##", CultureInfo.CurrentCulture);
            case SpecialType.System_DateTime:
                // What the app shows for the value SampleObjects generates: the runtime's own ToString.
                return SampleDate(index).ToString(CultureInfo.CurrentCulture);
            case SpecialType.System_Char:
                return ((char)('A' + index % 26)).ToString();
        }

        switch (type.Name)
        {
            case "DateTimeOffset":
                return new DateTimeOffset(SampleDate(index)).ToString(CultureInfo.CurrentCulture);
            case "DateOnly":
                return DateOnly.FromDateTime(SampleDate(index)).ToString(CultureInfo.CurrentCulture);
            case "TimeSpan":
                return new TimeSpan(2 + index, 15 * index % 60, 0).ToString();
            case "TimeOnly":
                return new TimeOnly(2 + index, 15 * index % 60).ToString(CultureInfo.CurrentCulture);
            case "Guid":
                return $"00000000-0000-0000-0000-{1001 + index:000000000000}";
            case "Uri":
                return SampleImage.IsImageName(name) ? SampleImage.Uri : "https://example.com";
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            var members = type.GetMembers().OfType<IFieldSymbol>().Where(f => f.HasConstantValue).ToList();
            return members.Count == 0 ? TextByName(name, index, owner) : members[index % members.Count].Name; // as Enum.ToString
        }

        if (SampleTypeModel.ElementType(type) is not null)
        {
            return $"{Rows} {Humanize(name).ToLowerInvariant()}";
        }

        // An object shown as text: its display-name property, else its type name.
        foreach (var display in new[] { "Name", "DisplayName", "Title", "Label", "Text" })
        {
            if (SampleTypeModel.MemberType(type, display) is { SpecialType: SpecialType.System_String })
            {
                return TextByName(display, index, type.Name);
            }
        }
        return Humanize(type.Name) + (index > 0 ? $" {index + 1}" : "");
    }

    private static readonly string[] People = { "Avery Chen", "Jordan Patel", "Sam Rivera", "Riley Novak" };
    private static readonly string[] FirstNames = { "Avery", "Jordan", "Sam", "Riley" };
    private static readonly string[] LastNames = { "Chen", "Patel", "Rivera", "Novak" };
    private static readonly string[] Cities = { "Seattle", "Austin", "Denver", "Toronto" };
    private static readonly string[] Countries = { "United States", "Canada", "Mexico", "Ireland" };
    private static readonly string[] Companies = { "Contoso", "Fabrikam", "Northwind Traders", "Adventure Works" };
    private static readonly string[] Statuses = { "Active", "Pending", "Done", "On hold" };
    private static readonly string[] Sentences =
        { "Needs a quick review before Friday.", "Waiting on feedback from the team.", "Ready for sign-off.", "Follow up next week." };

    private const string PersonWords =
        "person|people|customer|client|employee|user|contact|member|author|technician|owner|assignee|staff|student|" +
        "teacher|patient|driver|mechanic|engineer|agent|manager|reviewer|requester|requestor|creator|inspector|lead|signer";

    /// <summary>
    /// Text for a string (or unknown) value from its name alone. <paramref name="owner"/> is the type that declares
    /// it, when known (<c>Name</c> on a <c>Person</c> reads as a person's name).
    /// </summary>
    internal static string TextByName(string name, int index, string? owner = null)
    {
        var n = name.ToLowerInvariant();
        string Pick(string[] values) => values[index % values.Length];
        if (name == "__initials") return string.Concat(Pick(People).Split(' ').Select(w => w[0]));
        if (SampleImage.IsImageName(name)) return SampleImage.Uri;
        if (Regex.IsMatch(n, "(url|uri|link|website|href)$")) return "https://example.com";
        if (n.Contains("email")) return index == 0 ? "name@example.com" : $"name{index + 1}@example.com";
        if (n.Contains("phone")) return $"(555) 010-{100 + index:0000}";
        if (Regex.IsMatch(n, "(date|time|timestamp)$") || Regex.IsMatch(name, "[a-z](At|On)$"))
            return SampleDate(index).ToString("d MMM yyyy", CultureInfo.CurrentCulture);
        if (IsCountName(name)) return IntByName(name, index).ToString(CultureInfo.CurrentCulture);
        if (Regex.IsMatch(n, "(percent|pct)")) return $"{40 + 15 * index}%";
        if (Regex.IsMatch(n, "(^|[^a-z])id$") || name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("ID", StringComparison.Ordinal))
            return (1001 + index).ToString(CultureInfo.InvariantCulture);
        if (n.Contains("firstname") || n == "givenname") return Pick(FirstNames);
        if (n.Contains("lastname") || n == "surname" || n == "familyname") return Pick(LastNames);
        if (Regex.IsMatch(n, $"^({PersonWords})(name|fullname|displayname)?$") || n is "fullname" or "username" or "assignedto" or "createdby" or "modifiedby" ||
            (n is "name" or "displayname" && owner is not null && Regex.IsMatch(owner, PersonWords, RegexOptions.IgnoreCase)))
            return Pick(People);
        if (n.EndsWith("city")) return Pick(Cities);
        if (n.EndsWith("country")) return Pick(Countries);
        if (Regex.IsMatch(n, "(company|organization|organisation|vendor|supplier|publisher|manufacturer)(name)?$")) return Pick(Companies);
        if (Regex.IsMatch(n, "(status|state)(text|label)?$")) return Pick(Statuses);
        if (Regex.IsMatch(n, "(description|notes?|summary|comments?|details|remarks|body|message)$")) return Pick(Sentences);
        if (Regex.IsMatch(name, "(Number|No|Code|Sku|SKU|Serial|Ref|Reference)$"))
        {
            // An identifier: initials and a number ("OrderNumber" -> "ON-1042").
            var initials = string.Concat(Regex.Matches(Humanize(name), @"\b\w").Select(m => char.ToUpperInvariant(m.Value[0])));
            return $"{initials}-{1001 + 41 * index}";
        }
        if (n is "name" or "displayname" && owner is not null && !Regex.IsMatch(owner, "(Page|ViewModel|Window|Control|View|Model|Dialog)$"))
        {
            return $"{Humanize(owner)} {index + 1}"; // an Order's Name: "Order 1", "Order 2"
        }
        var label = Humanize(name);
        return index > 0 ? $"{label} {index + 1}" : label;
    }

    /// <summary>
    /// BB SD11: what a text slot shows. Image-like names sample as the placeholder's file URI so Image.Source can
    /// bind them; as text, a neutral file name reads better than a machine path.
    /// </summary>
    internal static string Shown(string text) => text == SampleImage.Uri ? ShownImageName : text;

    /// <summary>What an image-like text slot shows instead of the placeholder's file path (BB SD11).</summary>
    internal const string ShownImageName = "image.png";

    /// <summary>
    /// BB SD4: Count, ItemCount, itemcount, Subtotal, Totals, TotalPrice, NumberOfSeats — a camelCase word that is, or
    /// ends with, a count word; Country, Counter, Account and Discount aren't.
    /// </summary>
    internal static bool IsCountName(string name)
    {
        var words = Regex.Matches(name, "[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\\d+").Select(m => m.Value.ToLowerInvariant()).ToList();
        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (NotCountWords.Contains(w))
            {
                continue;
            }
            if (Regex.IsMatch(w, "(counts?|totals?|qty|quantity|quantities|amounts?)$|^(total|numberof)") ||
                (w == "number" && i + 1 < words.Count && words[i + 1] == "of"))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Words that end like a count word but aren't one.</summary>
    private static readonly HashSet<string> NotCountWords = new(StringComparer.Ordinal)
    {
        "account", "accounts", "discount", "discounts", "viscount", "viscounts", "paramount", "totally",
    };

    /// <summary>BB SD10: a sample that fits <paramref name="type"/> (a byte Id of 1001 would overflow).</summary>
    internal static long FitInt(long value, SpecialType type, int index)
    {
        long max = type switch
        {
            SpecialType.System_Byte => byte.MaxValue,
            SpecialType.System_SByte => sbyte.MaxValue,
            SpecialType.System_Int16 => short.MaxValue,
            SpecialType.System_UInt16 => ushort.MaxValue,
            _ => long.MaxValue,
        };
        return value <= max ? value : 1 + index % max;
    }

    internal static long IntByName(string name, int index)
    {
        var n = name.ToLowerInvariant();
        if (n.EndsWith("id")) return 1001 + index;
        if (n.Contains("year")) return 2026 - index;
        if (n.Contains("percent") || n.Contains("pct")) return Math.Min(100, 40 + 15 * index);
        // Varied by name (stable across runs) so a page of counts doesn't read 12, 12, 12.
        uint h = 2166136261;
        foreach (var c in n) h = (h ^ c) * 16777619;
        return 3 + h % 46 + 7 * index;
    }

    internal static double DoubleByName(string name, int index)
    {
        var n = name.ToLowerInvariant();
        if (Regex.IsMatch(n, "percent|pct|rate|availability|progress|utilization|utilisation|score"))
            return 72.5 + 4 * index;
        if (Regex.IsMatch(n, "ratio|fraction|opacity"))
            return 0.72;
        if (Regex.IsMatch(n, "price|cost|amount|total|balance"))
            return 249.99 + 50 * index;
        return 1.5 * (index + 1);
    }

    internal static DateTime SampleDate(int index) => new DateTime(2026, 11, 18).AddDays(index);

    /// <summary>A literal for a non-text target property; null keeps the property's default.</summary>
    private static string? ScalarValue(TargetKind kind, string property, ITypeSymbol? sourceType, string name, XElement? el = null)
    {
        switch (kind)
        {
            case TargetKind.Visibility:
                return "Visible";
            case TargetKind.Bool:
                return PreviewBoolProperties.Contains(property) ? "True" : null;
            case TargetKind.Number:
            {
                var element = el?.Name.LocalName;
                double? v = property switch
                {
                    "Width" => 120,
                    "Height" => 32,
                    "Value" when element == "RatingControl" => 3,
                    "Value" => Regex.IsMatch(name, "percent|pct|rate|availability|progress|utilization", RegexOptions.IgnoreCase) ? 72.5 : 60,
                    "Maximum" => 100,
                    "Minimum" => 0,
                    "Opacity" => 1,
                    "NumberOfPages" or "MaxRating" => 5,
                    "SelectedIndex" or "SelectedPageIndex" => 0,
                    _ => null,
                };
                if (v is null && sourceType is { } st && IsNumeric(st) && !IsPlatformElement(el))
                {
                    // An app control's own number (a tile's Count); a platform control's other numbers (FontSize,
                    // MaxLength, Spacing…) read best at their defaults.
                    v = IsInteger(st) ? IntByName(name, 0) : DoubleByName(name, 0);
                }
                if (v is { } d && el is not null && IsIntegerTarget(el, property))
                {
                    v = Math.Round(d);
                }
                if (v is { } val && property == "Value" && el is not null)
                {
                    // BB SD13: a ProgressBar/Slider with Maximum="5" shows 60 as full; keep the sample in range.
                    static double? Literal(XElement e, string a) =>
                        double.TryParse((string?)e.Attribute(a), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : null;
                    var min = Literal(el, "Minimum") ?? 0;
                    if (Literal(el, "Maximum") is { } max && max > min && (val > max || val < min))
                    {
                        // The same proportion of the range the default sample shows of 0-100.
                        var fraction = Math.Clamp(val / 100, 0, 1);
                        v = min + (max - min) * fraction;
                        if (IsIntegerTarget(el, property)) v = Math.Round(v.Value);
                    }
                    else if (val < min)
                    {
                        v = min;
                    }
                }
                return v?.ToString(CultureInfo.InvariantCulture);
            }
        }
        return null;
    }

    private static bool IsPlatformElement(XElement? el)
    {
        var t = el is null ? null : XamlCleaner.ResolveElementType(el);
        return t is not null && IsPlatformNamespace(t.Namespace);
    }

    private static bool IsInteger(ITypeSymbol t)
    {
        if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n) t = n.TypeArguments[0];
        return t.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Int16;
    }

    private static bool IsNumeric(ITypeSymbol t)
    {
        if (t is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } n) t = n.TypeArguments[0];
        return t.SpecialType is SpecialType.System_Int32 or SpecialType.System_Int64 or SpecialType.System_Double or
            SpecialType.System_Single or SpecialType.System_Decimal or SpecialType.System_Int16;
    }

    /// <summary><c>OrderNumber</c> → <c>Order number</c>; <c>_count</c> → <c>Count</c>.</summary>
    internal static string Humanize(string name)
    {
        var n = name.TrimStart('_');
        if (n.StartsWith("m_", StringComparison.Ordinal)) n = n[2..];
        if (n.Length == 0) return "Value";
        var spaced = Regex.Replace(n, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|_+", " ").Trim();
        var words = spaced.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select((w, i) => i == 0 ? char.ToUpperInvariant(w[0]) + w[1..] : (w.All(char.IsUpper) && w.Length > 1 ? w : w.ToLowerInvariant()));
        return string.Join(" ", words);
    }

    private static string EscapeLiteral(string text) => text.Length > 0 && text[0] == '{' ? "{}" + text : text;

    private static string QuoteSafe(string text) => text.Replace('\'', '\u2019').Replace('\\', '/').Replace("{", "(").Replace("}", ")");

    private static bool IsXBind(XElement el, string value)
    {
        var v = value.TrimStart();
        if (!v.StartsWith('{')) return false;
        var m = Regex.Match(v, @"^\{\s*(?:(?<p>[\w]+):)?Bind\b");
        if (!m.Success || !m.Groups["p"].Success) return false;
        return el.GetNamespaceOfPrefix(m.Groups["p"].Value) == Xaml;
    }
}

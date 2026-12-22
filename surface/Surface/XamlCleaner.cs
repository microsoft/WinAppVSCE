using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Surface;

/// <summary>
/// The design-time XAML cleaner (S4 "Layer 1"). Transforms a real project Page / UserControl /
/// ResourceDictionary document — which normally only the XAML compiler can consume — into markup
/// that the runtime <c>XamlReader.Load</c> will accept, WITHOUT changing what it renders.
///
/// It is a proper namespace-aware XML transform over an <see cref="XDocument"/> (XAML *is* XML;
/// attribute order and namespaces are preserved). The rule set (see each <c>// Rule N</c> below):
/// <list type="number">
///   <item>strip <c>x:Class</c> from the root (a Page/UserControl/ResourceDictionary root is then
///     directly constructible);</item>
///   <item>drop <c>{x:Bind ...}</c> attributes (property falls back to its default);</item>
///   <item>remove compiler-only <c>x:</c> directives (FieldModifier, ClassModifier, Load,
///     DeferLoadStrategy, DataType, Uid, Phase) — keeping <c>x:Name</c>/<c>x:Key</c> and
///     <c>x:Null</c>/<c>x:Static</c> references;</item>
///   <item>remove event-handler attributes, detected by resolving the element's CLR type and
///     asking <see cref="Type.GetEvent(string)"/> (per-element, so a property that merely shares a
///     name with an unrelated event is preserved);</item>
///   <item>strip the design namespaces (<c>mc:Ignorable</c>, the <c>mc:</c> markup-compat namespace
///     and everything in the Blend <c>d:</c> namespace), first mapping <c>d:DesignWidth</c>/
///     <c>d:DesignHeight</c> to root <c>Width</c>/<c>Height</c> and any <c>d:*</c> that mirrors a
///     real property to that runtime property so design-time data still renders;</item>
///   <item>optionally drop a <c>{StaticResource}</c>/<c>{ThemeResource}</c> whose key is defined
///     neither in the document nor anywhere in the supplied app scope (belt-and-braces so one bad
///     reference doesn't fail the whole document — the primary resolver is Layer 2).</item>
/// </list>
///
/// It is deliberately DEFENSIVE: it never throws on malformed input. If anything goes wrong it
/// returns the original markup so the render path can surface the real parse error (with original
/// line/column) and keep the server alive.
/// </summary>
internal static class XamlCleaner
{
    // Canonical XAML namespaces.
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace Pres = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace Design = "http://schemas.microsoft.com/expression/blend/2008";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>Compiler-only directives in the <c>x:</c> namespace that the runtime loader rejects.</summary>
    private static readonly HashSet<string> RemovableXDirectives = new(StringComparer.Ordinal)
    {
        "FieldModifier", "ClassModifier", "Load", "DeferLoadStrategy", "DataType", "Uid", "Phase",
    };

    /// <summary>
    /// CLR namespaces the default presentation xmlns projects onto, in probe order. Used to resolve
    /// an element's <see cref="Type"/> for per-element event detection.
    /// </summary>
    private static readonly string[] WinUiClrNamespaces =
    {
        "Microsoft.UI.Xaml.Controls",
        "Microsoft.UI.Xaml.Controls.Primitives",
        "Microsoft.UI.Xaml",
        "Microsoft.UI.Xaml.Shapes",
        "Microsoft.UI.Xaml.Documents",
        "Microsoft.UI.Xaml.Media",
        "Microsoft.UI.Xaml.Media.Animation",
        "Microsoft.UI.Xaml.Media.Imaging",
        "Microsoft.UI.Xaml.Navigation",
        "Microsoft.UI.Xaml.Automation",
    };

    /// <summary>
    /// Fallback set of common WinUI event names, consulted ONLY when an element's type cannot be
    /// resolved (custom type in an unloaded assembly, typo, etc.). Kept intentionally broad; a false
    /// positive only ever strips an attribute that shares a name with a real WinUI event.
    /// </summary>
    private static readonly HashSet<string> CuratedEventNames = new(StringComparer.Ordinal)
    {
        // Pointer / input
        "Tapped", "DoubleTapped", "RightTapped", "Holding", "PointerPressed", "PointerReleased",
        "PointerMoved", "PointerEntered", "PointerExited", "PointerCanceled", "PointerCaptureLost",
        "PointerWheelChanged", "KeyDown", "KeyUp", "PreviewKeyDown", "PreviewKeyUp",
        "CharacterReceived", "GotFocus", "LostFocus", "ContextRequested", "ContextCanceled",
        "ManipulationStarting", "ManipulationStarted", "ManipulationDelta", "ManipulationInertiaStarting",
        "ManipulationCompleted", "DragStarting", "DropCompleted", "DragEnter", "DragLeave", "DragOver",
        "Drop", "ProcessKeyboardAccelerators",
        // Lifecycle / layout
        "Loaded", "Unloaded", "Loading", "SizeChanged", "LayoutUpdated", "DataContextChanged",
        "ActualThemeChanged", "EffectiveViewportChanged", "BringIntoViewRequested",
        // Button / toggle / selection / input controls
        "Click", "Checked", "Unchecked", "Indeterminate", "Toggled", "SelectionChanged",
        "SelectionChanging", "TextChanged", "TextChanging", "BeforeTextChanging", "ValueChanged",
        "QuerySubmitted", "SuggestionChosen", "TextSubmitted", "DropDownOpened", "DropDownClosed",
        "ItemClick", "ItemInvoked", "Expanding", "Collapsed", "Invoked", "DateChanged",
        "TimeChanged", "SelectedDatesChanged", "ContextMenuOpening",
        // Flyout / dialog / navigation / media
        "Opened", "Closed", "Opening", "Closing", "Completed", "Navigated", "Navigating",
        "MediaEnded", "MediaFailed", "MediaOpened", "ImageOpened", "ImageFailed",
    };

    // Resolved-type cache keyed by full CLR name. Only hits are cached for good: a type's assembly can load later
    // (Win2D's projection loads on first XAML use), so a miss is remembered only until the assembly set changes.
    private static readonly ConcurrentDictionary<string, Type> TypeCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, int> TypeMisses = new(StringComparer.Ordinal);

    /// <summary>
    /// Last-resort type lookup through the XAML metadata provider chain, which loads a dependency's projection
    /// assembly on demand. Set by the host; null in unit tests.
    /// </summary>
    internal static Func<string, Type?>? ProviderTypeResolver { get; set; }

    // The WinUI managed-projection assembly, discovered from a well-known framework type.
    private static readonly Assembly? WinUiAssembly = SafeGetWinUiAssembly();

    private static readonly Regex MarkupExtensionHead =
        new(@"^\{\s*(?:(?<prefix>[\w]+):)?(?<name>[\w]+)\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ClassicBindingValue =
        new(@"^\s*\{\s*Binding\b", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ResourceExtension =
        new(@"^\{\s*(?:[\w]+:)?(?:Static|Theme)Resource\s+(?<key>[^}]+?)\s*\}$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex CustomResourceExtension =
        new(@"^\{\s*CustomResource(?:\s+(?<key>[^}]*?))?\s*\}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DesignExtension =
        new(@"^\{\s*[\w]+:Design", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Rule 7c: a Converter={StaticResource key} / {ThemeResource key} clause inside a binding, with an
    // optional leading and/or trailing comma so it can be excised from any position in the argument list.
    // The key may itself be a nested markup extension ({StaticResource {x:Null}}); match it whole so the
    // clause's braces stay balanced when it is stripped (TX14).
    private static readonly Regex ConverterClause =
        new(@"(?<lead>,\s*)?Converter\s*=\s*\{\s*(?:[\w]+:)?(?:Static|Theme)Resource\s+(?<key>\{[^{}]*\}|[^{}]+?)\s*\}(?<trail>\s*,)?",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Entry in <c>forcePlaceholderTypes</c> that placeholders every custom (non-resource) element.</summary>
    public const string ForceAllCustomTypes = "*";

    /// <summary>
    /// Cleans <paramref name="rawXaml"/> per the rules above. Never throws — returns the original
    /// markup on any failure so the caller's parse-error path still fires with original positions.
    /// </summary>
    /// <param name="rawXaml">The real project XAML document.</param>
    /// <param name="isKnownResourceKey">
    /// Returns true when a key resolves in the surface's application resource scope (Layer 2). Supplied
    /// so Rule 6 can tell a genuinely-undefined <c>{StaticResource}</c> from a resolvable one. May be
    /// null (Rule 6 then only trusts keys defined inside the document).
    /// </param>
    /// <param name="providerMapsFullName">
    /// Rule 7 (T2) predicate: returns true when the runtime <c>IXamlMetadataProvider</c> chain that
    /// <c>XamlReader.Load</c> consults (<c>Application.Current</c>) maps the given CLR full type name.
    /// This is the EXACT resolver <c>XamlReader.Load</c> uses, so "provider maps it" == "Load can
    /// instantiate it": a custom child the chain cannot map (the AI Dev Gallery controls) fails the
    /// whole document, whereas a provider-mapped custom control (a user app's own controls) renders.
    /// When null (unit tests / no host), Rule 7 is a no-op and the legacy cleaning is unchanged.
    /// </param>
    /// <param name="forcePlaceholderTypes">
    /// Rule 7 (T2, Layer 2) set of type names (full or simple) to substitute for a placeholder even
    /// when the provider chain CAN map them — used by the render host's instantiation-throw safety net
    /// to retire a control whose constructor threw at <c>XamlReader.Load</c>, so one throwing control
    /// does not fail the whole page. May be null (no forced substitutions beyond the built-in
    /// heavy-constructor pre-swap list).
    /// </param>
    /// <param name="sampleData">
    /// WS2-F6: instead of dropping every <c>{x:Bind}</c>, write a placeholder into known text properties and
    /// mark bound lists for <see cref="SampleListFiller"/>. False keeps the plain Rule 2 drop.
    /// </param>
    /// <param name="missingResourceKeys">Receives every <c>{StaticResource}</c>/<c>{ThemeResource}</c> key Rule 6 could not resolve. May be null.</param>
    /// <param name="unmappedTypes">Receives the full name of every custom type Rule 7 removed because the provider chain couldn't map it (not forced swaps). May be null.</param>
    /// <param name="sampleTypes">Source type model of the page's project, so sample values follow the bound types (see <see cref="SamplePlanner"/>). May be null (name-based values).</param>
    /// <param name="chartFixups">Receives the chart properties the host must restore after load (see <see cref="ChartFixup"/>). May be null.</param>
    /// <param name="missingFrameworkTypes">
    /// Simple names of default-xmlns (WinUI) types this host's WinUI doesn't have, e.g. a control added in a
    /// newer WinAppSDK than the preview runs. Such elements are dropped when they fill a property slot (the
    /// property keeps its default, e.g. an <c>ItemsView</c> keeps its default layout) and placeholdered
    /// otherwise. May be null.
    /// </param>
    /// <param name="designSizedRoot">Receives "Width"/"Height" when the root's size came from <c>d:</c> markup rather than a real attribute. May be null.</param>
    /// <param name="designValues">
    /// When true, a <c>d:</c> property value (e.g. <c>d:Text</c>) replaces the element's real value, as in the VS
    /// designer. When false only the root's design size is kept (Sample data off, or the values failed to load).
    /// </param>
    /// <param name="designPromotions">Receives "Element.Property" for each <c>d:</c> value promoted to a runtime property. May be null.</param>
    /// <param name="resolveDictionarySource">Maps a page's merged-dictionary <c>Source</c> to a loadable one plus the keys it defines (Rule 1c). May be null.</param>
    /// <param name="forcedTypes">Receives the full name of every custom type the provider maps but that was placeholdered anyway (heavy or throwing constructor). May be null.</param>
    /// <param name="uidStrings">Maps a resource file name (<c>Resources</c>) to its <c>.resw</c> entries, for <c>x:Uid</c> (Rule 3a). May be null.</param>
    public static string Clean(
        string rawXaml,
        Func<string, bool>? isKnownResourceKey = null,
        Func<string, bool>? providerMapsFullName = null,
        ISet<string>? forcePlaceholderTypes = null,
        bool sampleData = false,
        ISet<string>? missingResourceKeys = null,
        ISet<string>? unmappedTypes = null,
        SampleTypeModel? sampleTypes = null,
        IList<ChartFixup>? chartFixups = null,
        ISet<string>? missingFrameworkTypes = null,
        ISet<string>? designSizedRoot = null,
        bool designValues = true,
        ISet<string>? designPromotions = null,
        Func<string, (string Source, IReadOnlyCollection<string> Keys)?>? resolveDictionarySource = null,
        ISet<string>? forcedTypes = null,
        Func<string, IReadOnlyDictionary<string, string>?>? uidStrings = null)
    {
        if (string.IsNullOrWhiteSpace(rawXaml))
        {
            return rawXaml;
        }

        XDocument doc;
        try
        {
            // PreserveWhitespace keeps the author's formatting (and thus most line numbers) intact.
            doc = XDocument.Parse(rawXaml, LoadOptions.PreserveWhitespace);
        }
        catch
        {
            // Not well-formed XML: leave it to XamlReader.Load, which reports the real position.
            return rawXaml;
        }

        try
        {
            var root = doc.Root;
            if (root is null)
            {
                return rawXaml;
            }

            // Sample data is planned on the untouched document: it needs x:Class and x:DataType, which the rules drop.
            var samples = sampleData ? SamplePlanner.Plan(root, sampleTypes) : null;

            // BB SD2: a nested d:DataContext is applied after load by finding its element by name (RenderHost), so
            // one without a name gets the generated name DesignTimeData computes for the same raw markup.
            if (designValues)
            {
                foreach (var (el, name, generated) in DesignTimeData.NestedContexts(root))
                {
                    if (generated)
                    {
                        el.SetAttributeValue(Xaml + "Name", name);
                    }
                }
            }

            // Rule 1: an x:Class names a compiler-generated partial that does not exist at runtime and
            // is invalid for XamlReader.Load on ANY element. On the root, dropping it makes the root
            // directly constructible; a stray x:Class on a NON-root element (e.g. an inner
            // ResourceDictionary or a nested template root) otherwise fails the whole document with
            // "Object writer 'xClassCanOnlyBeUsedOnLoadComponent'". Remove it everywhere.
            foreach (var withClass in root.DescendantsAndSelf().ToList())
            {
                withClass.Attribute(Xaml + "Class")?.Remove();
            }

            // Rule 1b: XamlReader.Load resolves the document ROOT against the framework, so it cannot
            // instantiate a custom (non-framework) root type — whether abstract (e.g. a project's
            // `abstract class ItemsPageBase : Page`) OR concrete-with-public-ctor (e.g. AI Dev Gallery's
            // `class BaseSamplePage : Page`, the root of ~53 sample pages) — and fails the whole document
            // with "type not found". Rewrite the root to its first public, concrete, default-constructible
            // WinUI base type (Page/UserControl/Control/…) so the markup loads AS that base — the
            // documented VS design-time behavior. Concrete FRAMEWORK roots (the common case) are untouched.
            TryRebaseNonConstructibleRoot(root, sampleTypes);

            // Rule 3a (BB-071): x:Uid gets its strings from the project's .resw at runtime; apply them before Rule 3 drops it.
            if (uidStrings is not null)
            {
                ApplyUidStrings(root, uidStrings);
            }

            // Collect every x:Key defined anywhere in the document (Rule 6 treats these as resolvable). A
            // resource entry with only an x:Name is keyed by that name, so it counts too.
            var docKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var el in root.DescendantsAndSelf())
            {
                var key = el.Attribute(Xaml + "Key")?.Value;
                if (string.IsNullOrEmpty(key) && IsResourceEntry(el))
                {
                    key = el.Attribute(Xaml + "Name")?.Value;
                }
                if (!string.IsNullOrEmpty(key))
                {
                    docKeys.Add(key.Trim());
                }
            }

            // Rule 1c: a page's merged dictionary Source is written relative to the page file, which the
            // design-time loader (no base URI) can't resolve; point it at the project-relative ms-appx URI and
            // count the keys that dictionary defines as in scope, so Rule 6 keeps references to them.
            if (resolveDictionarySource is not null)
            {
                foreach (var rd in root.DescendantsAndSelf().Where(e => e.Name.LocalName == "ResourceDictionary").ToList())
                {
                    var source = rd.Attribute("Source");
                    if (source is null || resolveDictionarySource(source.Value) is not { } resolved)
                    {
                        continue;
                    }
                    source.Value = resolved.Source;
                    docKeys.UnionWith(resolved.Keys);
                }
            }

            // Rule 5 (elements): remove whole design-namespace elements (e.g. <d:DesignData>) up front
            // so the attribute pass never touches dead subtrees.
            foreach (var el in root.DescendantsAndSelf().Where(e => e.Name.Namespace == Design).ToList())
            {
                el.Remove();
            }

            // Rule 5b (BB TX1): every other mc:Ignorable prefix WinUI can't resolve (e.g. a Blend or tooling URI).
            // Rule 5 drops mc:Ignorable itself, so the parser would then reject that namespace's elements and
            // attributes. Namespaces WinUI does resolve (using:, clr-namespace:, its own URIs) stay: their
            // controls are real. An ignorable element named by mc:ProcessContent is unwrapped: its children stay.
            var ignorable = IgnorableNamespaces(root);
            if (ignorable.Count > 0)
            {
                var processContent = ProcessContentNames(root);
                // Deepest first, so a wrapper is unwrapped after its own (already cleaned) children.
                foreach (var el in root.Descendants().Where(e => ignorable.Contains(e.Name.Namespace)).Reverse().ToList())
                {
                    if (processContent.Contains(el.Name.ToString()) || processContent.Contains("{" + el.Name.NamespaceName + "}*"))
                    {
                        el.ReplaceWith(el.Nodes());
                    }
                    else
                    {
                        el.Remove();
                    }
                }
                foreach (var el in root.DescendantsAndSelf())
                {
                    foreach (var a in el.Attributes().Where(a => !a.IsNamespaceDeclaration && ignorable.Contains(a.Name.Namespace)).ToList())
                    {
                        a.Remove();
                    }
                }
            }

            // Rule 9 (BB-051): a WebView2 would navigate to its real Source (network access from the design surface),
            // so it always previews as a labelled placeholder that keeps its layout.
            foreach (var el in root.Descendants(Pres + "WebView2").ToList())
            {
                ReplaceWithPlaceholder(el, WebViewLabel((string?)el.Attribute("Source")));
            }

            // Rule 7 (T2): pre-emptively neutralise custom (using:/clr-namespace:) elements the runtime
            // provider chain cannot map, so a single unresolvable child does not fail the whole document
            // at XamlReader.Load. Visual children become a visible placeholder; unmapped resource entries
            // are dropped (their keys recorded so references can be dropped too). Only runs when the host
            // supplied the provider predicate — the exact resolver XamlReader.Load consults.
            var droppedKeys = new HashSet<string>(StringComparer.Ordinal);
            if (providerMapsFullName is not null)
            {
                SubstituteUnresolvableElements(root, docKeys, droppedKeys, providerMapsFullName, forcePlaceholderTypes, unmappedTypes, missingFrameworkTypes, forcedTypes);
            }

            // Attribute pass over every surviving element.
            var rootWidthBefore = root.Attribute("Width")?.Value;
            var rootHeightBefore = root.Attribute("Height")?.Value;
            foreach (var el in root.DescendantsAndSelf().ToList())
            {
                CleanElementAttributes(el, root, isKnownResourceKey, docKeys, droppedKeys, providerMapsFullName, samples, missingResourceKeys, designValues, designPromotions);
            }
            if (designSizedRoot is not null)
            {
                // A root size the d: mapping supplied (or replaced) is design-only, so a device preset may override it.
                if (root.Attribute("Width")?.Value is { } w && w != rootWidthBefore) designSizedRoot.Add("Width");
                if (root.Attribute("Height")?.Value is { } h && h != rootHeightBefore) designSizedRoot.Add("Height");
            }

            // Values the code-behind assigns to named elements (never over a property the markup sets).
            if (samples is not null)
            {
                foreach (var (el, name, value) in samples.Adds)
                {
                    if (el.Document == doc && el.Attribute(name) is null)
                    {
                        el.SetAttributeValue(name, value);
                    }
                }
                foreach (var (parent, child) in samples.Elements)
                {
                    if (parent.Document == doc && parent.Element(child.Name) is null)
                    {
                        parent.Add(child);
                    }
                }
            }

            // Rule 8: a Setter whose Value was dropped above (Rule 6/2) is invalid and fails the whole
            // document ("Cannot add instance of type Setter to SetterBaseCollection"); drop the Setter so
            // its Style just lacks that one property.
            foreach (var setter in root.Descendants().Where(e => e.Name.LocalName == "Setter" && IsPresentationNs(e.Name.Namespace)).ToList())
            {
                // BB TX4: a conditional-namespace <c8:Setter> (presentation?IsApiContractPresent(...)) is a Setter too.
                if (setter.Attribute("Value") is null && !setter.Elements().Any(c => c.Name.LocalName == "Setter.Value"))
                {
                    setter.Remove();
                }
            }

            // Drop the now-unused Blend/markup-compat namespace declarations for tidiness (all their
            // usages are gone). Leaving them would be harmless, but removing keeps the output honest.
            foreach (var el in root.DescendantsAndSelf().ToList())
            {
                foreach (var decl in el.Attributes()
                             .Where(a => a.IsNamespaceDeclaration &&
                                         (a.Value == Design.NamespaceName || a.Value == Mc.NamespaceName ||
                                          ignorable.Contains(XNamespace.Get(a.Value))))
                             .ToList())
                {
                    decl.Remove();
                }
            }

            if (chartFixups is not null && samples is not null && samples.ChartFixups.Count > 0)
            {
                // Only for elements that survived the rules (Rule 7 may have replaced an unmappable chart).
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var el in root.DescendantsAndSelf())
                {
                    if (((string?)el.Attribute(Xaml + "Name") ?? (string?)el.Attribute("Name")) is { Length: > 0 } n)
                    {
                        names.Add(n);
                    }
                }
                foreach (var fix in samples.ChartFixups)
                {
                    if (names.Contains(fix.Element) && (fix.RefName is null || names.Contains(fix.RefName)))
                    {
                        chartFixups.Add(fix);
                    }
                }
            }

            // ToString drops the <?xml?> declaration but keeps the line break after it. WinUI doesn't count leading
            // whitespace lines, so every error would point one line early; an empty comment keeps line 1 occupied.
            var cleaned = doc.ToString(SaveOptions.DisableFormatting);
            return cleaned.Length > 0 && char.IsWhiteSpace(cleaned[0]) ? "<!---->" + cleaned : cleaned;
        }
        catch
        {
            // Any unexpected transform failure: fall back to the original document.
            return rawXaml;
        }
    }

    private static bool IsPresentationNs(XNamespace ns) =>
        ns == Pres || ns.NamespaceName.StartsWith(Pres.NamespaceName + "?", StringComparison.Ordinal);

    /// <summary>Namespaces named by any <c>mc:Ignorable</c> in the document, other than the ones the cleaner
    /// already handles (d:) or that the page really needs (presentation, x:).</summary>
    private static HashSet<XNamespace> IgnorableNamespaces(XElement root)
    {
        var set = new HashSet<XNamespace>();
        foreach (var el in root.DescendantsAndSelf())
        {
            if (el.Attribute(Mc + "Ignorable")?.Value is not { } list)
            {
                continue;
            }
            foreach (var prefix in list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var ns = el.GetNamespaceOfPrefix(prefix);
                if (ns is null || ns == Design || ns == Mc || ns == Xaml || IsPresentationNs(ns) || WinUiResolves(ns))
                {
                    continue;
                }
                set.Add(ns);
            }
        }
        return set;
    }

    /// <summary>TX1: namespaces WinUI's XAML parser maps itself, so an mc:Ignorable listing must not strip them.</summary>
    private static bool WinUiResolves(XNamespace ns)
    {
        var name = ns.NamespaceName;
        return name.StartsWith("using:", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("clr-namespace:", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("http://schemas.microsoft.com/winfx/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Element names (<c>{ns}Local</c>, or <c>{ns}*</c> for a whole namespace) listed by any
    /// <c>mc:ProcessContent</c> in the document. Strings, since '*' isn't a valid <see cref="XName"/>.</summary>
    private static HashSet<string> ProcessContentNames(XElement root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var el in root.DescendantsAndSelf())
        {
            if (el.Attribute(Mc + "ProcessContent")?.Value is not { } list)
            {
                continue;
            }
            foreach (var qname in list.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = qname.IndexOf(':');
                if (colon <= 0 || colon == qname.Length - 1 || el.GetNamespaceOfPrefix(qname.Substring(0, colon)) is not { } ns)
                {
                    continue;
                }
                set.Add("{" + ns.NamespaceName + "}" + qname.Substring(colon + 1));
            }
        }
        return set;
    }

    private static void CleanElementAttributes(
        XElement el,
        XElement root,
        Func<string, bool>? isKnownKey,
        HashSet<string> docKeys,
        HashSet<string> droppedKeys,
        Func<string, bool>? providerMapsFullName,
        SamplePlan? samples,
        ISet<string>? missingResourceKeys,
        bool designValues,
        ISet<string>? designPromotions)
    {
        bool sampleData = samples is not null;
        var toRemove = new List<XAttribute>();
        var toAdd = new List<(XName name, string value, bool replace)>();
        var toRewrite = new List<(XAttribute attr, string value)>();

        // Rule 5 (design values): decide the d:* mappings first, so a real value they replace isn't cleaned for nothing
        // (and doesn't report, say, a missing resource key the preview never uses).
        foreach (var a in el.Attributes())
        {
            if (!a.IsNamespaceDeclaration && a.Name.Namespace == Design)
            {
                MapDesignAttribute(el, root, a, toAdd, designValues);
            }
        }
        var replaced = new HashSet<XName>(toAdd.Where(t => t.replace).Select(t => t.name));
        if (designPromotions is not null)
        {
            foreach (var name in replaced)
            {
                designPromotions.Add(el.Name.LocalName + "." + name.LocalName);
            }
        }

        foreach (var a in el.Attributes())
        {
            if (a.IsNamespaceDeclaration)
            {
                continue; // handled in the dedicated declaration sweep
            }

            var ns = a.Name.Namespace;
            var local = a.Name.LocalName;

            if (replaced.Contains(a.Name))
            {
                toRemove.Add(a); // a d: value takes its place
                continue;
            }

            // Rule 5: markup-compatibility (mc:Ignorable, ...) — always drop.
            if (ns == Mc)
            {
                toRemove.Add(a);
                continue;
            }

            // Rule 5: design (d:*) attributes — mapped above, now dropped.
            if (ns == Design)
            {
                toRemove.Add(a);
                continue;
            }

            // Rule 3: compiler-only x: directives — drop; keep x:Name / x:Key / x:Null / x:Static.
            if (ns == Xaml)
            {
                if (RemovableXDirectives.Contains(local))
                {
                    toRemove.Add(a);
                }
                continue;
            }

            // Rule 7a (T2): an attached property whose OWNER is a custom type the provider cannot map
            // (e.g. animations:Implicit.ShowAnimations) — the whole attribute is unloadable; strip it.
            // Framework attached properties (Grid.Row, Canvas.Left, …) resolve and are kept.
            if (providerMapsFullName is not null && IsUnmappedCustomAttachedAttribute(el, a, providerMapsFullName))
            {
                toRemove.Add(a);
                continue;
            }

            var value = a.Value;

            // Rule 7b (T2): a markup-extension value whose type the provider cannot map — e.g.
            // Content="{ui:FontIcon Glyph=...}" (CommunityToolkit's FontIconExtension). Strip the
            // attribute so the element renders without it. The framework <FontIcon> ELEMENT is
            // unaffected (it resolves; only the custom {ui:FontIcon} extension does not).
            if (providerMapsFullName is not null && IsUnmappedCustomMarkupExtension(el, value, providerMapsFullName))
            {
                toRemove.Add(a);
                continue;
            }

            // Rule 2: {x:Bind ...} — drop so the property takes its default. (Classic {Binding} stays;
            // it binds to a null DataContext and renders empty, which is intended.)
            // Sample data on: the SamplePlanner's generated value replaces it (a literal, or a {Binding} into
            // the generated row inside an item template), and a bound list is marked so SampleListFiller can
            // give it generated rows. A d: value on the same property still wins.
            if (IsMarkupExtension(el, value, "Bind", Xaml))
            {
                if (samples is not null && samples.Binds.TryGetValue(a, out var sample))
                {
                    if (sample.Value is not null)
                    {
                        toRewrite.Add((a, sample.Value));
                    }
                    else
                    {
                        toRemove.Add(a);
                    }
                    if (sample.Tag is not null && el.Attribute("Tag") is null)
                    {
                        toAdd.Add(("Tag", sample.Tag, false));
                    }
                    continue;
                }

                toRemove.Add(a);
                continue;
            }

            // Rule 2b (BB-023): a page-scope classic {Binding} the SamplePlanner gave a literal (sample data on).
            if (samples is not null && ClassicBindingValue.IsMatch(value) &&
                samples.Binds.TryGetValue(a, out var classicSample) && classicSample.Value is not null)
            {
                toRewrite.Add((a, classicSample.Value));
                continue;
            }

            // Rule 6: a {StaticResource}/{ThemeResource} whose key is defined nowhere we can see — or was
            // dropped by Rule 7 (its resource entry was unmappable) — drop the attribute so the rest of the
            // document still renders (degraded element vs. whole-doc fail).
            if (TryGetResourceKey(value, out var resKey))
            {
                bool resolvable =
                    (docKeys.Contains(resKey) || (isKnownKey?.Invoke(resKey) ?? false)) &&
                    !droppedKeys.Contains(resKey);
                if (!resolvable)
                {
                    missingResourceKeys?.Add(resKey);
                    // WS2-F5: a key the preview can't see (typically added in App.xaml.cs code) keeps a
                    // visible {Key} placeholder on text properties instead of silently rendering empty.
                    if (sampleData && IsPlaceholderTextAttribute(el, a))
                    {
                        toRewrite.Add((a, "{}{" + resKey + "}"));
                    }
                    else
                    {
                        toRemove.Add(a);
                    }
                }
                continue; // resolvable resource reference: keep as-is
            }

            // Rule 6b (BB-018): {CustomResource key} needs an app-registered CustomXamlResourceLoader, which the
            // preview never has; left in, it fails the whole page ("No custom resource loader set").
            if (TryGetCustomResourceKey(value, out var customKey))
            {
                missingResourceKeys?.Add(customKey);
                toRemove.Add(a);
                continue;
            }

            // Rule 7c (T2, BB-018): a {Binding ... Converter={StaticResource key} ...} whose key was dropped by
            // Rule 7 or can't be resolved (e.g. an unbuilt App.xaml converter) — strip only the converter clause
            // instead of failing the page. The binding survives and renders its raw value.
            if (TryStripDroppedConverter(value, key =>
                    droppedKeys.Contains(key) ||
                    !(docKeys.Contains(key) || key.StartsWith("__wxp", StringComparison.Ordinal) || (isKnownKey?.Invoke(key) ?? false)),
                    missingResourceKeys, out var rewritten))
            {
                toRewrite.Add((a, rewritten));
                continue;
            }

            // Rule 4: event handler — drop (an event has no runtime meaning without code-behind).
            if (IsEventAttribute(el, a))
            {
                toRemove.Add(a);
            }
        }

        foreach (var (attr, value) in toRewrite)
        {
            attr.Value = value;
        }

        foreach (var a in toRemove)
        {
            a.Remove();
        }

        // Add mapped design->runtime attributes last. A d: property value replaces the real one; the root's
        // design size only fills a size the markup doesn't set.
        foreach (var (name, value, replace) in toAdd)
        {
            if (replace || el.Attribute(name) is null)
            {
                el.SetAttributeValue(name, value);
            }
        }
    }

    /// <summary>
    /// Bonus mapping for Rule 5: <c>d:DesignWidth</c>/<c>d:DesignHeight</c> on the root become
    /// <c>Width</c>/<c>Height</c>; any other <c>d:*</c> that names a real property of the element's
    /// type (e.g. <c>d:Text</c>) becomes that runtime property so design-time data still renders.
    /// Design-only markup extensions (<c>{d:DesignInstance}</c>, <c>{d:DesignData}</c>) are never mapped.
    /// </summary>
    private static void MapDesignAttribute(XElement el, XElement root, XAttribute a, List<(XName, string, bool)> toAdd, bool designValues)
    {
        var local = a.Name.LocalName;
        var value = a.Value;

        if (local is "DesignWidth" or "DesignHeight")
        {
            if (el == root)
            {
                toAdd.Add((local == "DesignWidth" ? "Width" : "Height", value, false));
            }
            return;
        }

        // Without design values only the root's design size survives (d:Width/d:Height size the page too).
        if (!designValues && !(el == root && local is "Width" or "Height"))
        {
            return;
        }

        // Never promote a design-only markup extension to a runtime property.
        if (DesignExtension.IsMatch(value.TrimStart()))
        {
            return;
        }

        // Only map when the runtime property genuinely exists on the element's type — this prevents
        // Blend-only attributes (d:LayoutOverrides, d:IsHidden, ...) from becoming invalid properties.
        var type = ResolveElementType(el);
        if (type is not null &&
            type.GetProperty(local, BindingFlags.Public | BindingFlags.Instance) is not null)
        {
            toAdd.Add((local, value, true));
        }
    }

    // ---- WS2-F6 sample data for {x:Bind} -------------------------------------

    /// <summary>Properties that may receive a text placeholder (and only when string- or object-typed).</summary>
    private static readonly HashSet<string> PlaceholderTextProperties = new(StringComparer.Ordinal)
    {
        "Text", "Content", "Header", "PlaceholderText", "Title", "Subtitle", "Description", "Label",
        "OnContent", "OffContent", "Message", "Footer",
    };

    /// <summary>
    /// True for an allow-listed, writable string/object text property with no <c>d:</c> override — the
    /// attributes that may receive a sample-data placeholder.
    /// </summary>
    private static bool IsPlaceholderTextAttribute(XElement el, XAttribute a)
    {
        var local = a.Name.LocalName;
        if (a.Name.Namespace != XNamespace.None || !PlaceholderTextProperties.Contains(local) ||
            el.Attribute(Design + local) is not null)
        {
            return false;
        }

        PropertyInfo? prop;
        try
        {
            prop = ResolveElementType(el)?.GetProperty(local, BindingFlags.Public | BindingFlags.Instance);
        }
        catch (AmbiguousMatchException)
        {
            return false;
        }

        return prop is not null && prop.CanWrite && (prop.PropertyType == typeof(string) || prop.PropertyType == typeof(object));
    }

    private static readonly HashSet<string> WindowRootNames = new(StringComparer.Ordinal) { "Window", "WindowEx", "DesktopAcrylicWindow" };

    /// <summary>
    /// Rule 3a: set each <c>Uid.Property</c> string on the element carrying <c>x:Uid="Uid"</c> (or
    /// <c>x:Uid="/File/Uid"</c>), overriding the markup value as MRT does. Only plain properties the element's type
    /// has are applied; attached (<c>[using:…]</c>) and nested keys, and properties already set by a property
    /// element or inline text, are left alone.
    /// </summary>
    private static void ApplyUidStrings(XElement root, Func<string, IReadOnlyDictionary<string, string>?> uidStrings)
    {
        foreach (var el in root.DescendantsAndSelf().ToList())
        {
            var uid = el.Attribute(Xaml + "Uid")?.Value.Trim();
            if (string.IsNullOrEmpty(uid))
            {
                continue;
            }

            var file = "Resources";
            if (uid.StartsWith("/", StringComparison.Ordinal))
            {
                var parts = uid.Substring(1).Split('/');
                if (parts.Length != 2)
                {
                    continue;
                }
                (file, uid) = (parts[0], parts[1]);
            }

            var strings = uidStrings(file);
            var type = strings is null ? null : ResolveElementType(el);
            if (type is null)
            {
                continue;
            }

            // Inline text sets only the content property (TX7); other x:Uid properties still apply.
            bool hasText = el.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value));
            var inlineProp = hasText ? ContentPropertyOf(type) : null;
            var prefix = uid + ".";
            foreach (var entry in strings!)
            {
                // MRT matches resource names case-insensitively (TX7).
                if (!entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var prop = entry.Key.Substring(prefix.Length);
                if (prop.Length == 0 || prop.IndexOfAny(new[] { '.', '[' }) >= 0 ||
                    (hasText && IsInlineContentProperty(prop, inlineProp)) ||
                    el.Elements().Any(c => c.Name.LocalName.EndsWith("." + prop, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                PropertyInfo? info;
                try
                {
                    info = type.GetProperty(prop, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                }
                catch (AmbiguousMatchException)
                {
                    continue;
                }
                if (info is null || !info.CanWrite)
                {
                    continue;
                }

                // A leading '{' would be read as a markup extension; "{}" escapes it.
                el.SetAttributeValue(info.Name, entry.Value.StartsWith("{", StringComparison.Ordinal) ? "{}" + entry.Value : entry.Value);
            }
        }
    }

    /// <summary>True when inline text already sets <paramref name="prop"/>: the content property, or Text/Content
    /// (a TextBlock's inline text fills Inlines, which is what its Text would set).</summary>
    private static bool IsInlineContentProperty(string prop, string? contentProp) =>
        string.Equals(prop, contentProp, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(prop, "Text", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(prop, "Content", StringComparison.OrdinalIgnoreCase);

    /// <summary>The XAML content-property name of <paramref name="t"/> (or a base type), or null.</summary>
    private static string? ContentPropertyOf(Type t)
    {
        try
        {
            for (Type? cur = t; cur != null; cur = cur.BaseType)
            {
                // By name: some types carry the legacy Windows.UI.Xaml.Markup.ContentPropertyAttribute.
                foreach (var data in cur.GetCustomAttributesData())
                {
                    if (data.AttributeType.Name != "ContentPropertyAttribute")
                    {
                        continue;
                    }
                    foreach (var arg in data.NamedArguments)
                    {
                        if (arg.MemberName == "Name" && arg.TypedValue.Value is string name)
                        {
                            return name;
                        }
                    }
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static readonly Regex XamlIdentifier =
        new(@"^[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Nd}\p{Mn}\p{Mc}\p{Pc}\p{Cf}]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly XNamespace Presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// <summary>
    /// BB-043: the XAML compiler rejects a duplicate or non-identifier <c>x:Name</c>, but the runtime parser the
    /// preview uses accepts both, so the page would preview fine and then fail to build. Returns one short message per
    /// problem name (with the user's line numbers). Templates are their own namescope. Empty when the markup isn't
    /// well-formed XML (that error is reported on its own).
    /// </summary>
    internal static IReadOnlyList<string> NameIssues(string raw)
    {
        var issues = new List<string>();
        XDocument doc;
        try
        {
            doc = XDocument.Parse(raw, LoadOptions.SetLineInfo);
        }
        catch (System.Xml.XmlException)
        {
            return issues;
        }
        if (doc.Root is null)
        {
            return issues;
        }

        static int Line(XAttribute a) => ((System.Xml.IXmlLineInfo)a).LineNumber;
        var scopes = new Dictionary<XElement, Dictionary<string, List<int>>>();
        foreach (var el in doc.Root.DescendantsAndSelf())
        {
            var a = el.Attribute(Xaml + "Name") ?? (el.Name.Namespace == Presentation ? el.Attribute("Name") : null);
            if (a is null)
            {
                continue;
            }
            var name = a.Value.Trim();
            if (!XamlIdentifier.IsMatch(name))
            {
                issues.Add($"x:Name \"{name}\" isn't a valid identifier (line {Line(a)})");
                continue;
            }
            var scope = el.Ancestors().FirstOrDefault(x => x.Name.LocalName is "DataTemplate" or "ControlTemplate" or "ItemsPanelTemplate") ?? doc.Root;
            if (!scopes.TryGetValue(scope, out var names))
            {
                scopes[scope] = names = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            }
            if (!names.TryGetValue(name, out var lines))
            {
                names[name] = lines = new List<int>();
            }
            lines.Add(Line(a));
        }
        foreach (var (name, lines) in scopes.Values.SelectMany(s => s).Where(kv => kv.Value.Count > 1))
        {
            issues.Add($"x:Name \"{name}\" is used more than once (lines {string.Join(", ", lines)})");
        }
        return issues;
    }

    /// <summary>
    /// BB-011: a <c>Window</c> (or WinUIEx <c>WindowEx</c>) root can't be hosted, but its content can. Rewrites the
    /// root to a <c>UserControl</c>, dropping the window's own attributes (Title, events, …) and property elements
    /// (<c>Window.SystemBackdrop</c>, …) and keeping <c>Window.Content</c>. Dropped text is blanked rather than
    /// removed so line numbers still match the user's file. Null when the root isn't a window or can't be rewritten.
    /// </summary>
    internal static string? WindowRootAsUserControl(string raw)
    {
        try
        {
            // Mask comments and processing instructions so a tag inside one can't be mistaken for the root.
            var masked = Regex.Replace(raw, @"<!--.*?-->|<\?.*?\?>", m => new string(' ', m.Length), RegexOptions.Singleline, RegexTimeout);
            var root = Regex.Match(masked, @"<\s*(?<pfx>[\w.]+:)?(?<name>\w+)(?=[\s/>])", RegexOptions.None, RegexTimeout);
            if (!root.Success || !WindowRootNames.Contains(root.Groups["name"].Value)) return null;

            int tagEnd = FindTagEnd(masked, root.Index);
            if (tagEnd < 0) return null;
            var startTag = raw.Substring(root.Index, tagEnd + 1 - root.Index);
            if (!Regex.IsMatch(startTag, @"\sxmlns\s*=\s*([""'])" + Regex.Escape(Pres.NamespaceName) + @"\1", RegexOptions.None, RegexTimeout)) return null;

            var qname = root.Groups["pfx"].Value + root.Groups["name"].Value;
            var sb = new System.Text.StringBuilder(raw);

            // Unprefixed attributes on a window are window properties/events; keep xmlns and x:/d:/mc: ones.
            foreach (Match a in Regex.Matches(startTag, @"(?<=\s)(?<n>[\w.]+)\s*=\s*(?<q>[""']).*?\k<q>", RegexOptions.Singleline, RegexTimeout))
            {
                if (a.Groups["n"].Value == "xmlns") continue;
                Blank(sb, root.Index + a.Index, a.Length);
            }

            var selfClosing = startTag.EndsWith("/>", StringComparison.Ordinal);
            var renames = new List<(int Index, int Length, string Text)>();
            if (!selfClosing)
            {
                // TX13: a linear scan, not a lazy-".*?" regex, which backtracked quadratically over thousands of
                // unclosed <Window.X> elements. Each property element runs to the first matching close tag after it.
                var closes = PropertyCloseTags(masked, qname);
                var open = "<" + qname + ".";
                int from = tagEnd + 1;
                while ((from = masked.IndexOf(open, from, StringComparison.Ordinal)) >= 0)
                {
                    int propStart = from + open.Length, propEnd = propStart;
                    while (propEnd < masked.Length && IsWordChar(masked[propEnd])) propEnd++;
                    int gt = propEnd > propStart ? FindTagEnd(masked, propEnd) : -1;
                    if (gt < 0) { from++; continue; }

                    var prop = masked.Substring(propStart, propEnd - propStart);
                    int closeAt = -1, closeEnd = gt + 1;
                    if (masked[gt - 1] != '/')
                    {
                        if (!closes.TryGetValue(prop, out var list) || NextClose(list, gt + 1) is not { } close) { from++; continue; }
                        (closeAt, closeEnd) = close;
                    }

                    if (prop == "Content")
                    {
                        renames.Add((from + 1, qname.Length, "UserControl"));
                        if (closeAt >= 0) renames.Add((closeAt + 2, qname.Length, "UserControl"));
                    }
                    else
                    {
                        Blank(sb, from, closeEnd - from);
                    }
                    from = closeEnd;
                }

                var end = Regex.Matches(masked, @"</\s*(?<n>" + Regex.Escape(qname) + @")\s*>", RegexOptions.None, RegexTimeout).Cast<Match>().LastOrDefault();
                if (end is null) return null;
                renames.Add((end.Groups["n"].Index, end.Groups["n"].Length, "UserControl"));
            }

            var nameStart = root.Groups["pfx"].Success ? root.Groups["pfx"].Index : root.Groups["name"].Index;
            renames.Add((nameStart, qname.Length, "UserControl"));
            foreach (var (index, length, text) in renames.OrderByDescending(r => r.Index))
            {
                sb.Remove(index, length).Insert(index, text);
            }

            return sb.ToString();
        }
        catch
        {
            return null;
        }

        static int FindTagEnd(string s, int start)
        {
            char quote = '\0';
            for (int i = start; i < s.Length; i++)
            {
                var c = s[i];
                if (quote != '\0') { if (c == quote) quote = '\0'; }
                else if (c == '"' || c == '\'') quote = c;
                else if (c == '>') return i;
            }
            return -1;
        }

        static void Blank(System.Text.StringBuilder sb, int index, int length)
        {
            for (int i = index; i < index + length; i++)
            {
                if (sb[i] != '\r' && sb[i] != '\n') sb[i] = ' ';
            }
        }

        // Matches regex \w (letters, decimal digits, nonspacing marks, connector punctuation).
        static bool IsWordChar(char c) =>
            char.IsLetterOrDigit(c) || c == '_' ||
            char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.ConnectorPunctuation;

        // Every "</qname.Prop\s*>" in one pass, by Prop, as (start, end) in document order.
        static Dictionary<string, List<(int Start, int End)>> PropertyCloseTags(string s, string qname)
        {
            var result = new Dictionary<string, List<(int, int)>>(StringComparer.Ordinal);
            var close = "</" + qname + ".";
            for (int at = s.IndexOf(close, StringComparison.Ordinal); at >= 0; at = s.IndexOf(close, at + 1, StringComparison.Ordinal))
            {
                int i = at + close.Length, nameStart = i;
                while (i < s.Length && IsWordChar(s[i])) i++;
                if (i == nameStart) continue;
                var prop = s.Substring(nameStart, i - nameStart);
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
                if (i >= s.Length || s[i] != '>') continue;
                if (!result.TryGetValue(prop, out var list)) result[prop] = list = new List<(int, int)>();
                list.Add((at, i + 1));
            }
            return result;
        }

        // The first close tag starting at or after `from`.
        static (int Start, int End)? NextClose(List<(int Start, int End)> list, int from)
        {
            int lo = 0, hi = list.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (list[mid].Start < from) lo = mid + 1; else hi = mid;
            }
            return lo < list.Count ? list[lo] : null;
        }
    }

    // TX13: defense in depth for the window-root rewrite's remaining regexes; a timeout fails the rewrite (null).
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Parses <c>{x:Bind Path, Name=Value, …}</c> into its path (positional or <c>Path=</c>) and named
    /// arguments, honoring quotes and nested braces/parentheses. Single-quoted values are unquoted.
    /// </summary>
    internal static bool TryParseBind(string value, out string? path, out Dictionary<string, string> named)
    {
        path = null;
        named = new Dictionary<string, string>(StringComparer.Ordinal);
        var trimmed = value.Trim();
        var head = MarkupExtensionHead.Match(trimmed);
        if (!head.Success || trimmed[^1] != '}')
        {
            return false;
        }

        var body = trimmed[head.Length..^1];
        var parts = SplitTopLevel(body, ',');
        if (parts is null)
        {
            return false;
        }

        for (int i = 0; i < parts.Count; i++)
        {
            var part = parts[i].Trim();
            if (part.Length == 0)
            {
                continue;
            }

            int eq = IndexOfTopLevel(part, '=');
            if (eq < 0)
            {
                if (i != 0)
                {
                    return false; // only the first argument may be positional
                }
                path = part;
                continue;
            }

            var name = part[..eq].Trim();
            var val = Unquote(part[(eq + 1)..].Trim());
            if (name == "Path")
            {
                path = val;
            }
            else
            {
                named[name] = val;
            }
        }

        return true;
    }

    /// <summary>
    /// Display label for a binding path: <c>{LastSegment}</c> (casts and indexers stripped) or <c>Func(…)</c>
    /// for a function binding. Null when there is nothing meaningful to show.
    /// </summary>
    internal static string? BindPathLabel(string? path)
    {
        var p = path?.Trim();
        while (!string.IsNullOrEmpty(p) && p[0] == '(')
        {
            int close = MatchingParen(p, 0);
            if (close < 0 || close == p.Length - 1)
            {
                return null; // unbalanced, or a bare attached-property path like (Grid.Row)
            }
            p = p[(close + 1)..].TrimStart('.', ' ');
        }

        if (string.IsNullOrEmpty(p))
        {
            return null;
        }

        int call = IndexOfTopLevel(p, '(');
        if (call > 0)
        {
            var func = LastSegment(p[..call].Trim());
            return func.Length == 0 ? null : func + "(…)";
        }

        var seg = LastSegment(p);
        int bracket = seg.IndexOf('[');
        if (bracket >= 0)
        {
            seg = seg[..bracket];
        }

        seg = seg.Trim();
        return seg.Length == 0 ? null : "{" + seg + "}";
    }

    private static string LastSegment(string path)
    {
        var parts = SplitTopLevel(path, '.');
        return parts is null || parts.Count == 0 ? string.Empty : parts[^1].Trim();
    }

    private static string Unquote(string s)
        => s.Length >= 2 && s[0] == '\'' && s[^1] == '\''
            ? s[1..^1].Replace("\\'", "'")
            : s;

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

    /// <summary>Index of <paramref name="c"/> outside quotes, braces, parentheses and brackets; -1 if none.</summary>
    internal static int IndexOfTopLevel(string s, char c)
    {
        int depth = 0;
        bool quoted = false;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (quoted)
            {
                if (ch == '\\') i++;
                else if (ch == '\'') quoted = false;
                continue;
            }
            if (depth == 0 && ch == c) return i;
            if (ch == '\'') quoted = true;
            else if (ch is '{' or '(' or '[') depth++;
            else if (ch is '}' or ')' or ']') depth--;
        }
        return -1;
    }

    /// <summary>Splits on <paramref name="sep"/> outside quotes and nesting; null when unbalanced.</summary>
    internal static List<string>? SplitTopLevel(string s, char sep)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        bool quoted = false;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (quoted)
            {
                if (ch == '\\') i++;
                else if (ch == '\'') quoted = false;
                continue;
            }
            if (ch == '\'') quoted = true;
            else if (ch is '{' or '(' or '[') depth++;
            else if (ch is '}' or ')' or ']')
            {
                if (--depth < 0) return null;
            }
            else if (ch == sep && depth == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }

        if (depth != 0 || quoted)
        {
            return null;
        }

        parts.Add(s[start..]);
        return parts;
    }

    // ---- markup-extension / resource helpers ---------------------------------

    /// <summary>
    /// True when <paramref name="value"/> is a markup extension named <paramref name="member"/> whose
    /// prefix resolves to <paramref name="ns"/> in the element's scope (e.g. <c>{x:Bind ...}</c>).
    /// </summary>
    private static bool IsMarkupExtension(XElement el, string value, string member, XNamespace ns)
    {
        var trimmed = value.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }

        var m = MarkupExtensionHead.Match(trimmed);
        if (!m.Success || !string.Equals(m.Groups["name"].Value, member, StringComparison.Ordinal))
        {
            return false;
        }

        var prefix = m.Groups["prefix"].Value;
        if (prefix.Length == 0)
        {
            return false; // {Bind} with no prefix is not x:Bind
        }

        // Resolve the prefix against the element's in-scope namespace declarations.
        var resolved = el.GetNamespaceOfPrefix(prefix);
        return resolved is not null && resolved.NamespaceName == ns.NamespaceName;
    }

    /// <summary>Extracts KEY from <c>{StaticResource KEY}</c> / <c>{ThemeResource ResourceKey=KEY}</c>.</summary>
    private static bool TryGetResourceKey(string value, out string key)
    {
        key = string.Empty;
        var trimmed = value.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }

        var m = ResourceExtension.Match(value.Trim());
        if (!m.Success)
        {
            return false;
        }

        var raw = m.Groups["key"].Value.Trim();
        // Support the explicit "ResourceKey=Foo" form as well as the positional "Foo"; a quoted 'My Key' is unquoted.
        var eq = raw.IndexOf('=');
        key = UnquoteKey(eq >= 0 ? raw[(eq + 1)..] : raw);
        return key.Length > 0;
    }

    /// <summary>Trims a markup-extension key and strips one pair of surrounding single quotes (TX8).</summary>
    private static string UnquoteKey(string key)
    {
        key = key.Trim();
        return key.Length >= 2 && key[0] == '\'' && key[^1] == '\'' ? key[1..^1].Trim() : key;
    }

    /// <summary>Extracts KEY from a framework <c>{CustomResource KEY}</c> (no prefix).</summary>
    private static bool TryGetCustomResourceKey(string value, out string key)
    {
        key = string.Empty;
        var m = CustomResourceExtension.Match(value.Trim());
        if (!m.Success)
        {
            return false;
        }
        key = m.Groups["key"].Value.Trim();
        return true;
    }

    // ---- event detection (per-element type resolution) -----------------------

    /// <summary>
    /// True if <paramref name="a"/> is an event on <paramref name="el"/>'s type (or an attached event
    /// on the named owner type). Resolves the CLR type from the element's xmlns and asks
    /// <see cref="Type.GetEvent(string)"/>; falls back to <see cref="CuratedEventNames"/> only when the
    /// type cannot be resolved.
    /// </summary>
    private static bool IsEventAttribute(XElement el, XAttribute a)
    {
        var local = a.Name.LocalName;

        // Attached member: "Owner.Member" (owner resolved in the attribute's namespace, or the
        // element's default xmlns when the attribute is unprefixed).
        int dot = local.IndexOf('.');
        if (dot > 0)
        {
            var ownerName = local[..dot];
            var member = local[(dot + 1)..];
            var ownerXmlns = a.Name.Namespace == XNamespace.None
                ? el.GetDefaultNamespace().NamespaceName
                : a.Name.Namespace.NamespaceName;
            var ownerType = ResolveType(ownerXmlns, ownerName);
            return ownerType is not null && HasEvent(ownerType, member);
        }

        // A non-dotted event handler attribute is always unprefixed (XML "no namespace").
        if (a.Name.Namespace != XNamespace.None)
        {
            return false;
        }

        var elType = ResolveElementType(el);
        if (elType is not null)
        {
            return HasEvent(elType, local);
        }

        // Type unresolved: last-resort curated match.
        return CuratedEventNames.Contains(local);
    }

    private static bool HasEvent(Type type, string name)
    {
        try
        {
            return type.GetEvent(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy) is not null;
        }
        catch
        {
            return false;
        }
    }

    // ---- CLR type resolution -------------------------------------------------

    internal static Type? ResolveElementType(XElement el)
        => ResolveType(el.Name.NamespaceName, el.Name.LocalName);

    /// <summary>
    /// True when <paramref name="rawXaml"/>'s root element tag has a namespace prefix (e.g.
    /// <c>&lt;local:ItemsPageBase …&gt;</c>), signalling that <see cref="TryRebaseNonConstructibleRoot"/>
    /// may need <see cref="SampleTypeModel"/> even when sample data is disabled.
    /// </summary>
    internal static bool HasPrefixedRoot(string rawXaml)
    {
        if (string.IsNullOrWhiteSpace(rawXaml))
        {
            return false;
        }
        var stripped = Regex.Replace(rawXaml, @"<!--.*?-->|<\?.*?\?>", " ", RegexOptions.Singleline);
        var m = Regex.Match(stripped, @"<\s*(?<tag>[\w.-]+(?::[\w.-]+)?)[\s/>]");
        return m.Success && m.Groups["tag"].Value.Contains(':');
    }

    /// <summary>
    /// Builds a fallback <c>&lt;ResourceDictionary&gt;</c> containing only the inline resources and
    /// <c>ThemeDictionaries</c> from <paramref name="dictElem"/> (stripping <c>MergedDictionaries</c>,
    /// custom-xmlns entries, and styles targeting custom-xmlns types). Used when full <c>App.xaml</c>
    /// load fails (e.g. unresolvable custom dictionary when the user DLL didn't load) so primitive keys
    /// and theme brushes still resolve. Returns null when nothing remains to load.
    /// </summary>
    internal static XElement? BuildInlineAppResourcesFallback(XElement dictElem)
    {
        var clone = new XElement(dictElem);
        clone.Element(Pres + "ResourceDictionary.MergedDictionaries")?.Remove();

        static bool IsCustomNs(string ns) =>
            ns.StartsWith("using:", StringComparison.Ordinal) ||
            ns.StartsWith("clr-namespace:", StringComparison.Ordinal);

        static bool HasCustomTargetType(XElement el)
        {
            var target = el.Attribute("TargetType")?.Value?.Trim();
            if (string.IsNullOrEmpty(target))
            {
                return false;
            }
            int colon = target.IndexOf(':');
            if (colon <= 0)
            {
                return false;
            }
            var ns = el.GetNamespaceOfPrefix(target[..colon]);
            return ns is not null && IsCustomNs(ns.NamespaceName);
        }

        static void StripCustomEntries(XElement container)
        {
            foreach (var child in container.Elements().ToList())
            {
                if (child.Name == Pres + "ResourceDictionary.ThemeDictionaries")
                {
                    foreach (var themeDict in child.Elements().ToList())
                    {
                        StripCustomEntries(themeDict);
                        if (!themeDict.Elements().Any())
                        {
                            themeDict.Remove();
                        }
                    }
                    if (!child.Elements().Any())
                    {
                        child.Remove();
                    }
                    continue;
                }

                if (IsCustomNs(child.Name.NamespaceName) || HasCustomTargetType(child))
                {
                    child.Remove();
                }
            }
        }

        StripCustomEntries(clone);
        return clone.Elements().Any() ? clone : null;
    }

    /// <summary>
    /// Resolves a WinUI framework base type name (with an optional CLR namespace hint from Roslyn source)
    /// to a public, concrete, default-constructible WinUI <see cref="Type"/>, or null.
    /// </summary>
    private static Type? ResolveConstructibleFrameworkBase(string simpleName, string? nsHint)
    {
        if (string.IsNullOrEmpty(simpleName))
        {
            return null;
        }

        foreach (var ns in WinUiClrNamespaces)
        {
            if (nsHint is not null &&
                !string.Equals(ns, nsHint, StringComparison.Ordinal) &&
                !ns.EndsWith("." + nsHint, StringComparison.Ordinal))
            {
                continue;
            }

            var t = FindClrType(ns, simpleName);
            if (t is not null && !t.IsAbstract && t.IsPublic && HasPublicParameterlessCtor(t))
            {
                return t;
            }
        }

        return null;
    }

    /// <summary>
    /// Rewrites the root element name to its first public, concrete, default-constructible WinUI
    /// framework base type (in the default presentation namespace) so <c>XamlReader.Load</c> can
    /// instantiate it. Fires for any <b>non-framework (custom) root</b> — not just abstract ones —
    /// because design-time markup activation resolves the ROOT against the framework, so
    /// <c>XamlReader.Load</c> cannot instantiate a custom root type even when it is concrete with a
    /// public ctor (e.g. <c>class BaseSamplePage : Page</c> / <c>abstract class ItemsPageBase : Page</c>).
    /// When the user assembly is not loaded (unbuilt project or architecture mismatch), falls back to
    /// <paramref name="sampleTypes"/> (Roslyn source model) to walk the base-type chain from <c>.cs</c>.
    /// The body then loads AS that base — the documented VS design-time behavior. A concrete,
    /// default-constructible <b>framework</b> root (Page/UserControl/Grid/…, the common case) is left
    /// untouched. Best-effort: any failure leaves the root unchanged.
    /// </summary>
    private static void TryRebaseNonConstructibleRoot(XElement root, SampleTypeModel? sampleTypes = null)
    {
        try
        {
            var rootType = ResolveElementType(root);
            if (rootType is null)
            {
                // Assembly not loaded (unbuilt or arch mismatch): resolve the WinUI base from Roslyn source.
                if (sampleTypes is null)
                {
                    return;
                }
                var customFullName = CustomTypeFullName(root.Name.NamespaceName, root.Name.LocalName);
                if (customFullName is null)
                {
                    return;
                }

                var sourceBase = sampleTypes.FindFrameworkBaseType(
                    customFullName,
                    ResolveConstructibleFrameworkBase,
                    out var rootSymbol);
                if (sourceBase is null)
                {
                    return;
                }

                var oldSourceRootName = root.Name;
                root.Name = Pres + sourceBase.Name;
                RewriteRootPropertyElements(root, oldSourceRootName, root.Name);
                StripCustomBaseOnlyRootAttributes(
                    root,
                    sourceBase,
                    local => rootSymbol is not null && SampleTypeModel.DeclaresMemberInSource(rootSymbol, local));
                return;
            }

            // Only a concrete, default-constructible FRAMEWORK root is directly loadable. Everything
            // else (any custom/non-framework root, or an abstract/non-constructible framework root)
            // rebases to a framework base below.
            var isFrameworkType = rootType.Namespace is not null
                && Array.IndexOf(WinUiClrNamespaces, rootType.Namespace) >= 0;
            if (isFrameworkType && !rootType.IsAbstract && HasPublicParameterlessCtor(rootType))
            {
                return;
            }

            for (var t = rootType.BaseType; t is not null; t = t.BaseType)
            {
                if (t.IsAbstract || !t.IsPublic || t.Namespace is null)
                {
                    continue;
                }
                if (Array.IndexOf(WinUiClrNamespaces, t.Namespace) < 0)
                {
                    continue;
                }
                if (!HasPublicParameterlessCtor(t))
                {
                    continue;
                }
                // Rewrite to e.g. {presentation}Page — the default xmlns is already declared on the root,
                // so it serializes as <Page …> while keeping every namespace decl, attribute and child.
                var oldRootName = root.Name;
                root.Name = Pres + t.Name;
                RewriteRootPropertyElements(root, oldRootName, root.Name);
                StripCustomBaseOnlyRootAttributes(root, t, local => rootType.GetProperty(local) is not null);
                return;
            }
        }
        catch
        {
            // best-effort rebase only
        }
    }

    /// <summary>
    /// After a custom root has been rebased to a framework <paramref name="baseType"/>, drops any ROOT
    /// attribute that only made sense on the original type: a custom-namespaced
    /// (<c>using:</c>/<c>clr-namespace:</c>) attribute, or a bare property the original type declared
    /// (per <paramref name="isDeclaredOnOriginal"/>) that the framework base does not expose. Namespace
    /// declarations, <c>x:</c> directives, design/compat attributes, inherited framework properties
    /// (Width, Margin, …) and attached properties (dotted, e.g. Grid.Row — they resolve independently
    /// of the root type) are all kept. Conservative: it never removes an attribute it cannot prove is
    /// base-incompatible.
    /// </summary>
    private static void StripCustomBaseOnlyRootAttributes(
        XElement root,
        Type baseType,
        Func<string, bool> isDeclaredOnOriginal)
    {
        foreach (var attr in root.Attributes().ToList())
        {
            if (attr.IsNamespaceDeclaration)
            {
                continue;
            }

            var ns = attr.Name.NamespaceName;
            if (ns == Xaml.NamespaceName || ns == Design.NamespaceName || ns == Mc.NamespaceName)
            {
                continue;
            }

            // A custom-namespaced root attribute (custom attached property or directive) cannot bind to
            // the framework base — drop it.
            if (ns.StartsWith("using:", StringComparison.Ordinal) ||
                ns.StartsWith("clr-namespace:", StringComparison.Ordinal))
            {
                attr.Remove();
                continue;
            }

            // Bare/default-namespace attribute. Attached properties (dotted) resolve independently — keep.
            // A plain property is base-incompatible only if the original custom type declared it and the
            // framework base does not.
            var local = attr.Name.LocalName;
            if (local.Contains('.'))
            {
                continue;
            }
            if (baseType.GetProperty(local) is null && isDeclaredOnOriginal(local))
            {
                attr.Remove();
            }
        }
    }

    // ---- T2 (Rule 7): per-element fallback for unresolvable custom types --------

    /// <summary>
    /// After the root is rebased Old→NewBase, a property element that named the OLD root type as its
    /// owner — e.g. <c>&lt;samples:BaseSamplePage.Resources&gt;</c> — no longer resolves ("attachable
    /// property 'Resources' not found in type 'BaseSamplePage'"). Rewrite the owner of any such property
    /// element to the new framework base so it becomes <c>&lt;Page.Resources&gt;</c>. Only the exact
    /// old-root owner (same namespace + local name) is touched.
    /// </summary>
    private static void RewriteRootPropertyElements(XElement root, XName oldRootName, XName newRootName)
    {
        foreach (var el in root.Descendants().ToList())
        {
            var ln = el.Name.LocalName;
            int dot = ln.IndexOf('.');
            if (dot <= 0)
            {
                continue;
            }
            if (el.Name.Namespace != oldRootName.Namespace ||
                !string.Equals(ln[..dot], oldRootName.LocalName, StringComparison.Ordinal))
            {
                continue;
            }
            el.Name = newRootName.Namespace + (newRootName.LocalName + "." + ln[(dot + 1)..]);
        }
    }

    /// <summary>
    /// Layer 2 (T2) pre-swap list: controls whose CONSTRUCTOR is known to be heavy — camera/hardware
    /// access, heavy DI, or model-download I/O — matched by simple type name. Even though the Layer 1
    /// provider chain can now resolve these, they are swapped for a placeholder at CLEAN time and NEVER
    /// constructed: a constructor that HANGS (blocking I/O) cannot be recovered by the render host's
    /// Load-time try/catch (it would wedge the whole Surface), so avoidance must be pre-emptive. A
    /// constructor that merely THROWS is caught by the safety net; hangs are why this list exists.
    /// </summary>
    private static readonly HashSet<string> PreSwapConstructorSimpleNames = new(StringComparer.Ordinal)
    {
        // AI Dev Gallery app controls with model-download / DI / service constructors.
        "WcrModelDownloader", "OverviewPageHeader", "SmartPasteForm", "SmartTextBox",
        "SemanticComboBox", "OpacityMaskView",
        // Toolkit control that initialises camera hardware in its constructor.
        "CameraPreview",
    };

    /// <summary>
    /// Rule 7 (T2): walk every non-root element and, for any custom (using:/clr-namespace:) type the
    /// provider chain cannot map, substitute it so a single unknown child does not fail the whole
    /// document. A resource entry is dropped (its key recorded in <paramref name="droppedKeys"/> and
    /// removed from <paramref name="docKeys"/>); any other element (a visual child) becomes a visible
    /// placeholder that preserves the surrounding layout. Framework/default-xmlns elements and elements
    /// the provider CAN map (a user app's own controls) are left untouched, so already-rendering pages
    /// never regress. The document ROOT is owned by <see cref="TryRebaseNonConstructibleRoot"/>.
    ///
    /// Layer 2 additions: an element is ALSO substituted (even when the provider maps it) when its simple
    /// name is in <see cref="PreSwapConstructorSimpleNames"/> (heavy/hanging constructor — never
    /// construct) or its name is in <paramref name="forcePlaceholderTypes"/> (the render host's
    /// instantiation-throw safety net flagged it as throwing at Load).
    ///
    /// Default-xmlns elements named in <paramref name="missingFrameworkTypes"/> (WinUI types newer than
    /// the host's WinAppSDK) are retired too: removed from typed slots and collections, dropped as
    /// resources, and replaced by a placeholder where they are visual content.
    /// </summary>
    private static void SubstituteUnresolvableElements(
        XElement root,
        HashSet<string> docKeys,
        HashSet<string> droppedKeys,
        Func<string, bool> providerMapsFullName,
        ISet<string>? forcePlaceholderTypes = null,
        ISet<string>? unmappedTypes = null,
        ISet<string>? missingFrameworkTypes = null,
        ISet<string>? forcedTypes = null)
    {
        foreach (var el in root.Descendants().ToList())
        {
            // Skip elements already removed with a substituted ancestor.
            if (!IsConnectedTo(el, root))
            {
                continue;
            }

            // Property elements (<Owner.Member>): the root's are rewritten by the rebase, framework
            // owners (Grid.RowDefinitions, Page.Resources) resolve at Load, and a custom element's own
            // property elements are removed together with it. But a property element whose OWNER is an
            // unmappable CUSTOM type sitting under a framework parent — e.g. the XAML-Behaviors pattern
            // <interactivity:Interaction.Behaviors> or <animations:Implicit.ShowAnimations> — would fail
            // Load on its own, so drop it (static preview needs neither behaviors nor animations).
            int ownerDot = el.Name.LocalName.IndexOf('.');
            if (ownerDot > 0)
            {
                var ownerFull = CustomTypeFullName(el.Name.NamespaceName, el.Name.LocalName[..ownerDot]);
                if (ownerFull is not null && !SafeProviderMaps(providerMapsFullName, ownerFull))
                {
                    unmappedTypes?.Add(ownerFull);
                    el.Remove();
                }
                continue;
            }

            // Only custom types are candidates; framework/default-xmlns elements resolve at Load.
            var fullName = CustomTypeFullName(el.Name.NamespaceName, el.Name.LocalName);
            if (fullName is null)
            {
                if (el.Name.Namespace == Pres && missingFrameworkTypes?.Contains(el.Name.LocalName) == true)
                {
                    RetireMissingFrameworkElement(el, docKeys, droppedKeys);
                }
                continue;
            }

            // Layer 2: force a placeholder for heavy-constructor controls (never construct — hang-safe)
            // and for types the safety net flagged as throwing, EVEN IF the provider maps them.
            // ForceAllCustomTypes is the safety net's backstop when it cannot name the offender: retire every
            // custom element, but keep resource entries (converters, templates) so lookups still resolve.
            bool forced =
                PreSwapConstructorSimpleNames.Contains(el.Name.LocalName) ||
                (forcePlaceholderTypes is not null &&
                 (forcePlaceholderTypes.Contains(fullName) || forcePlaceholderTypes.Contains(el.Name.LocalName) ||
                  (forcePlaceholderTypes.Contains(ForceAllCustomTypes) && !IsResourceEntry(el))));

            // Keep any custom type the provider CAN map (it renders for real) — unless forced above.
            bool maps = SafeProviderMaps(providerMapsFullName, fullName);
            if (!forced && maps)
            {
                continue;
            }

            if (!maps)
            {
                unmappedTypes?.Add(fullName);
            }
            else
            {
                forcedTypes?.Add(fullName);
            }

            if (IsResourceEntry(el))
            {
                RecordDroppedKey(el, docKeys, droppedKeys);
                el.Remove();
            }
            else
            {
                ReplaceWithPlaceholder(el);
            }
        }
    }

    // Property-element members that hold visual content, where a placeholder is a valid stand-in.
    private static readonly HashSet<string> VisualContentMembers = new(StringComparer.Ordinal)
    {
        "Content", "Child", "Children", "Items", "Header", "Footer", "Pane", "PaneHeader", "PaneFooter",
    };

    /// <summary>
    /// Takes out an element whose WinUI type this host doesn't have. A placeholder is a visual, so it only
    /// fits where visual content goes; in a typed slot (<c>&lt;ItemsView.Layout&gt;</c>, a
    /// <c>…Collection</c>) the element is removed instead and the property keeps its default. A property
    /// element left empty goes too, since an empty one can fail Load.
    /// </summary>
    private static void RetireMissingFrameworkElement(XElement el, HashSet<string> docKeys, HashSet<string> droppedKeys)
    {
        if (IsResourceEntry(el))
        {
            RecordDroppedKey(el, docKeys, droppedKeys);
            el.Remove();
            return;
        }

        var parent = el.Parent;
        var parentName = parent?.Name.LocalName ?? "";
        int dot = parentName.IndexOf('.');
        bool typedSlot = dot > 0 && !VisualContentMembers.Contains(parentName[(dot + 1)..]);
        if (parent is not null && (typedSlot || parentName.EndsWith("Collection", StringComparison.Ordinal)))
        {
            el.Remove();
            if (typedSlot && !parent.Elements().Any())
            {
                parent.Remove();
            }
            return;
        }

        ReplaceWithPlaceholder(el);
    }

    private static bool IsConnectedTo(XElement el, XElement root)
    {
        for (XElement? p = el; p is not null; p = p.Parent)
        {
            if (p == root)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The CLR full type name for a custom (<c>using:</c>/<c>clr-namespace:</c>) xmlns, or null for the
    /// framework/default presentation xmlns (and <c>x:</c>/design/compat), which the loader resolves
    /// itself and which Rule 7 must therefore never substitute. A dotted local name (property element)
    /// also returns null.
    /// </summary>
    private static string? CustomTypeFullName(string xmlNamespace, string localName)
    {
        if (string.IsNullOrEmpty(localName) || localName.IndexOf('.') >= 0)
        {
            return null;
        }
        if (xmlNamespace.StartsWith("using:", StringComparison.Ordinal))
        {
            return xmlNamespace["using:".Length..] + "." + localName;
        }
        if (xmlNamespace.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            var body = xmlNamespace["clr-namespace:".Length..];
            var semi = body.IndexOf(';');
            var clrNs = semi >= 0 ? body[..semi] : body;
            return clrNs + "." + localName;
        }
        return null;
    }

    /// <summary>
    /// Asks the host predicate whether the runtime provider chain maps <paramref name="fullName"/>.
    /// Any exception is treated as "mapped" (keep) so Rule 7 never risks substituting a good element.
    /// </summary>
    private static bool SafeProviderMaps(Func<string, bool> providerMapsFullName, string fullName)
    {
        try
        {
            return providerMapsFullName(fullName);
        }
        catch
        {
            return true;
        }
    }

    /// <summary>True when <paramref name="el"/> is a resource-dictionary entry (a direct child of a
    /// <c>*.Resources</c> property element or a <c>ResourceDictionary</c>).</summary>
    private static bool IsResourceEntry(XElement el)
    {
        var parent = el.Parent;
        if (parent is null)
        {
            return false;
        }
        var pn = parent.Name.LocalName;
        return pn.EndsWith(".Resources", StringComparison.Ordinal) || pn == "ResourceDictionary";
    }

    /// <summary>Records a dropped resource entry's <c>x:Key</c> and/or <c>x:Name</c> so later passes can
    /// drop references to it, and removes it from the resolvable-key set.</summary>
    private static void RecordDroppedKey(XElement el, HashSet<string> docKeys, HashSet<string> droppedKeys)
    {
        foreach (var keyAttr in new[] { el.Attribute(Xaml + "Key"), el.Attribute(Xaml + "Name") })
        {
            var key = keyAttr?.Value?.Trim();
            if (!string.IsNullOrEmpty(key))
            {
                droppedKeys.Add(key);
                docKeys.Remove(key);
            }
        }
    }

    // Layout-affecting direct properties copied onto a placeholder so surrounding layout is undisturbed.
    private static readonly HashSet<string> PreservedLayoutProps = new(StringComparer.Ordinal)
    {
        "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight",
        "Margin", "HorizontalAlignment", "VerticalAlignment",
    };

    /// <summary>
    /// Replaces an unmappable visual child with a subtle bordered placeholder labelled with the
    /// unresolved type name (the design-time stand-in concept). Preserves the element's <c>x:Name</c>,
    /// its framework attached-layout properties (Grid.Row, Canvas.Left, RelativePanel/DockPanel, …) and
    /// its direct layout properties so the page's layout is not disturbed. Uses literal colours (no
    /// resource lookups) so the placeholder itself can never fail to parse.
    /// </summary>
    private static void ReplaceWithPlaceholder(XElement el, string? label = null)
    {
        var placeholder = new XElement(
            Pres + "Border",
            new XAttribute("BorderBrush", "#FF9E9E9E"),
            new XAttribute("BorderThickness", "1"),
            new XAttribute("Background", "#14808080"),
            new XAttribute("CornerRadius", "2"),
            new XAttribute("MinWidth", "24"),
            new XAttribute("MinHeight", "24"),
            new XAttribute("Padding", "6,4"));

        CopyPreservedAttributes(el, placeholder);
        placeholder.SetAttributeValue("Tag", PlaceholderTag);

        placeholder.Add(new XElement(
            Pres + "TextBlock",
            new XAttribute("Text", label ?? el.Name.LocalName),
            new XAttribute("Foreground", "#FF9E9E9E"),
            new XAttribute("FontSize", "11"),
            new XAttribute("FontStyle", "Italic"),
            new XAttribute("TextWrapping", "Wrap"),
            new XAttribute("TextAlignment", "Center"),
            new XAttribute("TextTrimming", "CharacterEllipsis"),
            new XAttribute("HorizontalAlignment", "Center"),
            new XAttribute("VerticalAlignment", "Center")));

        el.ReplaceWith(placeholder);
    }

    /// <summary>Tag value on a placeholder <c>Border</c>; the preview surface treats it as a leaf so the stand-in
    /// label is never mistaken for one of the original control's children.</summary>
    internal const string PlaceholderTag = "__wxp_placeholder";

    /// <summary>The BB-051 WebView2 stand-in label: the web host only (never the path or query), or just the type.</summary>
    internal static string WebViewLabel(string? source)
    {
        var head = "WebView2";
        if (source is not null && !source.TrimStart().StartsWith('{') &&
            Uri.TryCreate(source.Trim(), UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0)
        {
            head += " · " + (uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host);
        }
        return head + "\n(web content isn't loaded)";
    }

    private static void CopyPreservedAttributes(XElement src, XElement dst)
    {
        foreach (var a in src.Attributes())
        {
            if (a.IsNamespaceDeclaration)
            {
                continue;
            }

            // Keep x:Name so ElementName bindings / VisualState targets still find the node.
            if (a.Name.Namespace == Xaml && a.Name.LocalName == "Name")
            {
                dst.SetAttributeValue(Xaml + "Name", a.Value);
                continue;
            }

            var local = a.Name.LocalName;
            int dot = local.IndexOf('.');
            if (dot > 0)
            {
                // Attached layout property (Grid.Row, Canvas.Left, RelativePanel.*, DockPanel.Dock) —
                // preserve it only when its owner is a framework type (resolves independently of the
                // placeholdered child's type). Custom attached props are dropped.
                var ownerXmlns = a.Name.Namespace == XNamespace.None
                    ? src.GetDefaultNamespace().NamespaceName
                    : a.Name.Namespace.NamespaceName;
                if (CustomTypeFullName(ownerXmlns, local[..dot]) is null &&
                    ResolveType(ownerXmlns, local[..dot]) is not null)
                {
                    dst.SetAttributeValue(a.Name, a.Value);
                }
                continue;
            }

            // Direct layout property on the default/no namespace — preserve.
            if (a.Name.Namespace == XNamespace.None && PreservedLayoutProps.Contains(local))
            {
                dst.SetAttributeValue(a.Name, a.Value);
            }
        }
    }

    /// <summary>
    /// True when <paramref name="a"/> is an attached property whose OWNER type is custom
    /// (using:/clr-namespace:) and the provider chain cannot map it — e.g.
    /// <c>animations:Implicit.ShowAnimations</c>. Framework attached properties (Grid.Row, Canvas.Left,
    /// …) have a non-custom owner and return false (kept).
    /// </summary>
    private static bool IsUnmappedCustomAttachedAttribute(XElement el, XAttribute a, Func<string, bool> providerMapsFullName)
    {
        var local = a.Name.LocalName;
        int dot = local.IndexOf('.');
        if (dot <= 0)
        {
            return false;
        }
        var ownerXmlns = a.Name.Namespace == XNamespace.None
            ? el.GetDefaultNamespace().NamespaceName
            : a.Name.Namespace.NamespaceName;
        var ownerFull = CustomTypeFullName(ownerXmlns, local[..dot]);
        if (ownerFull is null)
        {
            return false; // framework attached property — keep.
        }
        return !SafeProviderMaps(providerMapsFullName, ownerFull);
    }

    /// <summary>
    /// True when <paramref name="value"/> is a markup extension <c>{prefix:Type ...}</c> whose prefix
    /// resolves to a custom (using:/clr-namespace:) namespace and whose extension type the provider
    /// chain cannot map — e.g. <c>{ui:FontIcon Glyph=...}</c> (CommunityToolkit's FontIconExtension).
    /// Both the bare name and the <c>...Extension</c> form are probed (XAML markup-extension naming).
    /// A framework/default-namespace or provider-mapped extension returns false and is kept — the
    /// framework <c>&lt;FontIcon&gt;</c> ELEMENT is never affected, only the custom extension.
    /// </summary>
    private static bool IsUnmappedCustomMarkupExtension(XElement el, string value, Func<string, bool> providerMapsFullName)
    {
        var trimmed = value.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }
        var m = MarkupExtensionHead.Match(trimmed);
        if (!m.Success)
        {
            return false;
        }
        var prefix = m.Groups["prefix"].Value;
        if (prefix.Length == 0)
        {
            return false; // no prefix -> {Binding}/{StaticResource}/… (framework, or Rule 6's job).
        }
        var resolved = el.GetNamespaceOfPrefix(prefix);
        if (resolved is null)
        {
            return false;
        }
        var full = CustomTypeFullName(resolved.NamespaceName, m.Groups["name"].Value);
        if (full is null)
        {
            return false; // extension in a framework namespace — keep.
        }
        return !SafeProviderMaps(providerMapsFullName, full) &&
               !SafeProviderMaps(providerMapsFullName, full + "Extension");
    }

    /// <summary>
    /// If <paramref name="value"/> is a binding expression carrying <c>Converter={StaticResource key}</c>
    /// where <c>key</c> is dropped or unresolvable per <paramref name="shouldStrip"/>, removes just that converter
    /// clause (keeping the binding, which then renders its raw value) and returns the rewritten expression via
    /// <paramref name="rewritten"/>. Stripped keys are added to <paramref name="missingKeys"/>.
    /// </summary>
    private static bool TryStripDroppedConverter(string value, Func<string, bool> shouldStrip, ISet<string>? missingKeys, out string rewritten)
    {
        rewritten = value;
        var trimmed = value.TrimStart();
        if (trimmed.Length == 0 || trimmed[0] != '{')
        {
            return false;
        }

        var changed = false;
        rewritten = ConverterClause.Replace(value, m =>
        {
            var key = m.Groups["key"].Value.Trim();
            var eq = key.IndexOf('=');
            if (eq >= 0 && !key.StartsWith("{", StringComparison.Ordinal))
            {
                key = key[(eq + 1)..]; // support "ResourceKey=Foo"
            }
            key = UnquoteKey(key);
            if (key.Length == 0 || !shouldStrip(key))
            {
                return m.Value; // a resolvable converter — leave untouched.
            }
            changed = true;
            if (!key.StartsWith("{", StringComparison.Ordinal))
            {
                missingKeys?.Add(key);
            }
            // Keep a single separator when the clause sat between two other arguments.
            return m.Groups["lead"].Success && m.Groups["trail"].Success ? ", " : string.Empty;
        });
        return changed;
    }

    private static bool HasPublicParameterlessCtor(Type t)
    {
        try
        {
            var c = t.GetConstructor(Type.EmptyTypes);
            return c is not null && c.IsPublic;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Resolves an element/owner name in the given xmlns to a CLR <see cref="Type"/>, or null.</summary>
    private static Type? ResolveType(string xmlNamespace, string localName)
    {
        if (string.IsNullOrEmpty(localName))
        {
            return null;
        }

        if (xmlNamespace.StartsWith("using:", StringComparison.Ordinal))
        {
            return FindClrType(xmlNamespace["using:".Length..], localName);
        }

        if (xmlNamespace.StartsWith("clr-namespace:", StringComparison.Ordinal))
        {
            // clr-namespace:Some.Ns;assembly=Foo -> take the namespace part only.
            var body = xmlNamespace["clr-namespace:".Length..];
            var semi = body.IndexOf(';');
            var clrNs = semi >= 0 ? body[..semi] : body;
            return FindClrType(clrNs, localName);
        }

        if (xmlNamespace == Pres.NamespaceName || xmlNamespace.Length == 0)
        {
            foreach (var ns in WinUiClrNamespaces)
            {
                var t = FindClrType(ns, localName);
                if (t is not null)
                {
                    return t;
                }
            }
        }

        return null;
    }

    private static Type? FindClrType(string clrNamespace, string localName)
    {
        var full = clrNamespace + "." + localName;
        if (TypeCache.TryGetValue(full, out var cached))
        {
            return cached;
        }

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        if (TypeMisses.TryGetValue(full, out var missAt) && missAt == assemblies.Length)
        {
            return null;
        }

        var found = LookupClrType(full, assemblies, allowProvider: !clrNamespace.StartsWith("Microsoft.UI.Xaml", StringComparison.Ordinal));
        if (found is not null)
        {
            TypeMisses.TryRemove(full, out _);
            return TypeCache.GetOrAdd(full, found);
        }

        TypeMisses[full] = AppDomain.CurrentDomain.GetAssemblies().Length;
        return null;
    }

    private static Type? LookupClrType(string full, Assembly[] assemblies, bool allowProvider)
    {
        try
        {
            // Prefer the WinUI projection assembly for framework namespaces.
            var t = WinUiAssembly?.GetType(full, throwOnError: false, ignoreCase: false);
            if (t is not null)
            {
                return t;
            }

            foreach (var asm in assemblies)
            {
                try
                {
                    t = asm.GetType(full, throwOnError: false, ignoreCase: false);
                    if (t is not null)
                    {
                        return t;
                    }
                }
                catch
                {
                    // Some dynamic/reflection-only assemblies can throw; skip them.
                }
            }

            return allowProvider ? ProviderTypeResolver?.Invoke(full) : null;
        }
        catch
        {
            // best-effort resolution only
            return null;
        }
    }

    private static Assembly? SafeGetWinUiAssembly()
    {
        try
        {
            return typeof(Microsoft.UI.Xaml.DependencyObject).Assembly;
        }
        catch
        {
            return null;
        }
    }
}

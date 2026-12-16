using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.CodeAnalysis;

namespace WinUiXaml.Workspace
{
    /// <summary>Resolves XAML namespaces, types, and members to Roslyn symbols.</summary>
    public sealed class XamlTypeSystem
    {
        /// <summary>The WinUI/WPF-style default presentation namespace.</summary>
        public const string PresentationNamespace =
            "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

        /// <summary>The XAML language namespace (<c>x:</c> — x:Class, x:Name, x:Bind, ...).</summary>
        public const string XamlLanguageNamespace =
            Xaml.XamlIntrospection.XamlNamespace;

        private const string UsingScheme = "using:";
        private const string ClrNamespaceScheme = "clr-namespace:";

        // WinUI maps the presentation namespace to these CLR roots by convention.
        private static readonly string[] PresentationRoots = { "Microsoft.UI.Xaml", "Windows.UI.Xaml" };

        private readonly Compilation _compilation;
        private readonly ImmutableArray<IAssemblySymbol> _assemblies;

        // Walking the reference closure is expensive, so cache it per instance.
        private IReadOnlyList<string>? _referencedUsingNamespaces;

        private IReadOnlyList<string>? _namedColors;

        private IReadOnlyList<string>? _fontWeights;

        private IReadOnlyList<ThemeResourceInfo>? _themeResources;
        private bool _themeResourceCatalogDiscovered;

        // Cache project and referenced controls because walking assembly namespaces is expensive.
        private IReadOnlyList<INamedTypeSymbol>? _sourceElementTypes;
        private IReadOnlyList<INamedTypeSymbol>? _sourceTypes;
        private IReadOnlyList<INamedTypeSymbol>? _referencedElementTypes;
        private readonly ConcurrentDictionary<string, IReadOnlyList<INamedTypeSymbol>> _markupExtensionTypes =
            new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, byte> _missingMarkupExtensionNamespaces =
            new(StringComparer.Ordinal);
        private readonly object _missingMarkupExtensionNamespacesGate = new();
        private const int MaxMissingMarkupExtensionNamespaces = 256;

        public bool HasImplicitConversion(ITypeSymbol source, ITypeSymbol target) =>
            _compilation.ClassifyCommonConversion(source, target).IsImplicit;

        public bool IsSymbolAccessibleWithin(ISymbol symbol, ISymbol within) =>
            _compilation.IsSymbolAccessibleWithin(symbol, within);

        public bool IsSymbolAccessibleWithin(ISymbol symbol, ISymbol within, ITypeSymbol throughType) =>
            _compilation.IsSymbolAccessibleWithin(symbol, within, throughType);

        public bool IsReadableSymbolAccessible(ISymbol symbol, ISymbol? within, ITypeSymbol? throughType = null)
        {
            var accessibilitySymbol = symbol is IPropertySymbol { GetMethod: { } getter }
                ? getter
                : symbol;
            return accessibilitySymbol.DeclaredAccessibility == Accessibility.Public ||
                   (within is not null &&
                    (throughType is null
                        ? _compilation.IsSymbolAccessibleWithin(accessibilitySymbol, within)
                        : _compilation.IsSymbolAccessibleWithin(accessibilitySymbol, within, throughType)));
        }

        private readonly Dictionary<string, List<NamespaceBinding>> _xmlnsMap;
        private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _documentationFiles =
            new(StringComparer.OrdinalIgnoreCase);

        // XAML intrinsic types are language-defined rather than namespace bindings.
        private static readonly Dictionary<string, string> XamlIntrinsicTypes = new(StringComparer.Ordinal)
        {
            ["Object"] = "System.Object",
            ["Boolean"] = "System.Boolean",
            ["Byte"] = "System.Byte",
            ["Char"] = "System.Char",
            ["Decimal"] = "System.Decimal",
            ["Single"] = "System.Single",
            ["Double"] = "System.Double",
            ["Int16"] = "System.Int16",
            ["Int32"] = "System.Int32",
            ["Int64"] = "System.Int64",
            ["String"] = "System.String",
            ["TimeSpan"] = "System.TimeSpan",
            ["Uri"] = "System.Uri",
            ["Type"] = "System.Type",
        };

        private XamlTypeSystem(
            Compilation compilation,
            ImmutableArray<IAssemblySymbol> assemblies,
            Dictionary<string, List<NamespaceBinding>> xmlnsMap)
        {
            _compilation = compilation;
            _assemblies = assemblies;
            _xmlnsMap = xmlnsMap;
            Capabilities = new WinUiSdkCapabilities(compilation);
        }

        /// <summary>Framework capabilities captured for this immutable project compilation.</summary>
        public WinUiSdkCapabilities Capabilities { get; }

        /// <summary>Builds a type system from a resolved XAML file's project context.</summary>
        public static XamlTypeSystem FromResolution(XamlResolution resolution)
        {
            if (resolution is null)
            {
                throw new ArgumentNullException(nameof(resolution));
            }

            return FromCompilation(resolution.Compilation, resolution.ReferencedAssemblies);
        }

        /// <summary>Builds a type system, including the compilation's own assembly.</summary>
        public static XamlTypeSystem FromCompilation(
            Compilation compilation, ImmutableArray<IAssemblySymbol> referencedAssemblies)
        {
            if (compilation is null)
            {
                throw new ArgumentNullException(nameof(compilation));
            }

            var builder = ImmutableArray.CreateBuilder<IAssemblySymbol>();
            builder.Add(compilation.Assembly);
            if (!referencedAssemblies.IsDefault)
            {
                builder.AddRange(referencedAssemblies);
            }

            var assemblies = builder.ToImmutable();

            var xmlnsMap = BuildXmlnsMap(assemblies);
            AddConventionNamespaces(xmlnsMap, assemblies);
            return new XamlTypeSystem(compilation, assemblies, xmlnsMap);
        }

        /// <summary>Resolves an element or attached-property owner to its type.</summary>
        public INamedTypeSymbol? ResolveType(string xmlnsUri, string localName)
        {
            if (string.IsNullOrEmpty(localName))
            {
                return null;
            }

            if (string.Equals(xmlnsUri, XamlLanguageNamespace, StringComparison.Ordinal) &&
                XamlIntrinsicTypes.TryGetValue(localName, out var intrinsicMetadataName))
            {
                return _compilation.GetTypeByMetadataName(intrinsicMetadataName);
            }

            foreach (var binding in NamespacesFor(xmlnsUri))
            {
                var type = FindType(binding, localName);
                if (type is not null && IsUsableType(type))
                {
                    return type;
                }
            }

            // WinUI's presentation namespace exposes Color even though the CLR type lives
            // outside the Microsoft.UI.Xaml namespace roots and is not consistently covered
            // by SDK XmlnsDefinition metadata.
            if ((string.Equals(xmlnsUri, PresentationNamespace, StringComparison.Ordinal) ||
                 string.Equals(xmlnsUri, "using:Microsoft.UI.Xaml", StringComparison.Ordinal) ||
                 string.Equals(xmlnsUri, "using:Windows.UI.Xaml", StringComparison.Ordinal)) &&
                string.Equals(localName, "Color", StringComparison.Ordinal))
            {
                return _compilation.GetTypeByMetadataName("Windows.UI.Color");
            }

            return null;
        }

        /// <summary>Resolves a fully qualified metadata type name.</summary>
        public INamedTypeSymbol? ResolveMetadataType(string metadataName) =>
            string.IsNullOrEmpty(metadataName) ? null : _compilation.GetTypeByMetadataName(metadataName);

        /// <summary>Gets symbol documentation from Roslyn, then from XML files beside the active compilation reference.</summary>
        public string GetDocumentationCommentXml(ISymbol symbol)
        {
            var direct = symbol.GetDocumentationCommentXml();
            if (!string.IsNullOrWhiteSpace(direct) || symbol.GetDocumentationCommentId() is not { } id)
            {
                return direct ?? string.Empty;
            }

            foreach (var reference in _compilation.References.OfType<PortableExecutableReference>())
            {
                if (string.IsNullOrEmpty(reference.FilePath) ||
                    _compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly ||
                    !SymbolEqualityComparer.Default.Equals(assembly, symbol.ContainingAssembly))
                {
                    continue;
                }

                foreach (var candidate in DocumentationCandidates(reference.FilePath))
                {
                    if (!File.Exists(candidate))
                    {
                        continue;
                    }

                    IReadOnlyDictionary<string, string> documentation;
                    try
                    {
                        documentation = _documentationFiles.GetOrAdd(candidate, ReadDocumentationFile);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
                    {
                        continue;
                    }

                    if (documentation.TryGetValue(id, out var xml))
                    {
                        return xml;
                    }
                }
            }

            return string.Empty;
        }

        private static IReadOnlyDictionary<string, string> ReadDocumentationFile(string path)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(path, settings);
            while (!reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element ||
                    reader.LocalName != "member" ||
                    reader.GetAttribute("name") is not { Length: > 0 } id)
                {
                    reader.Read();
                    continue;
                }

                var element = new XmlDocument { XmlResolver = null };
                element.LoadXml(reader.ReadOuterXml());
                result[id] = element.DocumentElement?.OuterXml ?? string.Empty;
            }
            return result;
        }

        private static IEnumerable<string> DocumentationCandidates(string assemblyPath)
        {
            yield return Path.ChangeExtension(assemblyPath, ".xml");

            var directory = Path.GetDirectoryName(assemblyPath);
            if (directory is null || !TryFindPackageRoot(directory, out var packageRoot))
            {
                yield break;
            }

            var name = Path.GetFileNameWithoutExtension(assemblyPath);
            if (string.Equals(name, "Microsoft.WinUI", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase))
            {
                yield return Path.Combine(packageRoot, "metadata", "Microsoft.UI.Xaml.xml");
            }
        }

        /// <summary>Walks up from a file inside an extracted NuGet package to the package root (the parent of <c>lib</c>).</summary>
        internal static bool TryFindPackageRoot(string directory, out string packageRoot)
        {
            for (var current = new DirectoryInfo(directory); current is not null; current = current.Parent)
            {
                if (string.Equals(current.Name, "lib", StringComparison.OrdinalIgnoreCase) &&
                    current.Parent is not null)
                {
                    packageRoot = current.Parent.FullName;
                    return true;
                }
            }

            packageRoot = string.Empty;
            return false;
        }

        /// <summary>Finds source namespaces declaring an instantiable type with the given name.</summary>
        public IReadOnlyList<string> FindNamespacesForTypeName(string simpleName)
        {
            if (string.IsNullOrEmpty(simpleName))
            {
                return System.Array.Empty<string>();
            }

            return _compilation
                .GetSymbolsWithName(simpleName, SymbolFilter.Type)
                .OfType<INamedTypeSymbol>()
                .Where(t => IsUsableClass(t) &&
                    t.ContainingNamespace is { IsGlobalNamespace: false })
                .Select(t => t.ContainingNamespace.ToDisplayString())
                .Where(ns => !string.IsNullOrEmpty(ns))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(ns => ns, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The distinct CLR namespaces of the project's own SOURCE types that are usable as XAML elements — the candidate targets when completing a using</summary>
        public IReadOnlyList<string> GetUsingNamespaces()
        {
            var result = new SortedSet<string>(StringComparer.Ordinal);
            CollectUsableNamespaces(
                _compilation.Assembly.GlobalNamespace,
                result,
                allowInternal: true);
            return result.ToList();
        }

        /// <summary>The distinct CLR namespaces from REFERENCED assemblies (framework + libraries) usable as XAML elements via a using: xmlns</summary>
        public IReadOnlyList<string> GetReferencedUsingNamespaces()
        {
            if (_referencedUsingNamespaces is not null)
            {
                return _referencedUsingNamespaces;
            }

            var all = new SortedSet<string>(StringComparer.Ordinal);
            CollectUsableNamespaces(
                _compilation.GlobalNamespace,
                all,
                allowInternal: false);
            all.ExceptWith(GetUsingNamespaces());

            return _referencedUsingNamespaces = all.ToList();
        }

        /// <summary>The app's source-defined element types available for unprefixed completion.</summary>
        public IReadOnlyList<INamedTypeSymbol> GetSourceElementTypes()
        {
            if (_sourceElementTypes is not null)
            {
                return _sourceElementTypes;
            }

            var dependencyObject = _compilation.GetTypeByMetadataName("Microsoft.UI.Xaml.DependencyObject");
            if (dependencyObject is null)
            {
                return _sourceElementTypes = System.Array.Empty<INamedTypeSymbol>();
            }

            var result = new List<INamedTypeSymbol>();
            CollectElementTypes(
                _compilation.Assembly.GlobalNamespace,
                dependencyObject,
                allowInternal: true,
                result);
            return _sourceElementTypes = result;
        }

        /// <summary>The referenced element types available for completion — public concrete classes assignable to Microsoft.UI.Xaml.DependencyObject.</summary>
        public IReadOnlyList<INamedTypeSymbol> GetReferencedElementTypes()
        {
            if (_referencedElementTypes is not null)
            {
                return _referencedElementTypes;
            }

            var dependencyObject = _compilation.GetTypeByMetadataName("Microsoft.UI.Xaml.DependencyObject");
            if (dependencyObject is null)
            {
                return _referencedElementTypes = System.Array.Empty<INamedTypeSymbol>();
            }

            var result = new List<INamedTypeSymbol>();
            foreach (var assembly in _assemblies)
            {
                if (SymbolEqualityComparer.Default.Equals(assembly, _compilation.Assembly))
                {
                    continue;
                }

                CollectElementTypes(
                    assembly.GlobalNamespace,
                    dependencyObject,
                    allowInternal: false,
                    result);
            }

            return _referencedElementTypes = result;
        }

        private static void CollectElementTypes(
            INamespaceSymbol root,
            INamedTypeSymbol dependencyObject,
            bool allowInternal,
            List<INamedTypeSymbol> result)
        {
            foreach (var type in root.GetTypeMembers())
            {
                if (IsAccessibleTopLevelType(type, allowInternal) &&
                    type.TypeKind == TypeKind.Class &&
                    !type.IsStatic &&
                    !type.IsAbstract &&
                    type.Arity == 0 &&
                    IsAssignableTo(type, dependencyObject))
                {
                    result.Add(type);
                }
            }

            foreach (var child in root.GetNamespaceMembers())
            {
                CollectElementTypes(child, dependencyObject, allowInternal, result);
            }
        }

        /// <summary>True when the XAML compiler can create the type as an object element: a public parameterless constructor, or a framework type created from text (FontFamily).</summary>
        public static bool IsXamlConstructible(INamedTypeSymbol type)
        {
            // XAML language primitives (x:String) are created from text like structs and enums.
            if (type.TypeKind is TypeKind.Struct or TypeKind.Enum || type.SpecialType == SpecialType.System_String)
            {
                return true;
            }

            if (type.TypeKind != TypeKind.Class || type.IsAbstract || type.IsStatic || type.Arity != 0)
            {
                return false;
            }

            bool framework = type.ContainingNamespace?.ToDisplayString() is { } ns &&
                (ns.StartsWith("Microsoft.UI.Xaml", StringComparison.Ordinal) || ns.StartsWith("Windows.", StringComparison.Ordinal));
            return type.InstanceConstructors.Any(ctor => ctor.DeclaredAccessibility == Accessibility.Public &&
                (ctor.Parameters.Length == 0 ||
                 (framework && ctor.Parameters is [{ Type.SpecialType: SpecialType.System_String }])));
        }

        /// <summary>Every accessible, non-generic top-level type declared in the project's own source.</summary>
        public IReadOnlyList<INamedTypeSymbol> GetSourceTypes()
        {
            if (_sourceTypes is not null)
            {
                return _sourceTypes;
            }

            var result = new List<INamedTypeSymbol>();
            CollectSourceTypes(_compilation.Assembly.GlobalNamespace, result);
            return _sourceTypes = result;
        }

        private void CollectSourceTypes(INamespaceSymbol root, List<INamedTypeSymbol> result)
        {
            foreach (var type in root.GetTypeMembers())
            {
                if (type.Arity == 0 && !type.IsImplicitlyDeclared && IsUsableType(type) &&
                    type.Locations.Any(location => location.IsInSource && !IsGeneratedSourcePath(location.SourceTree?.FilePath)) &&
                    !type.GetAttributes().Any(attribute =>
                        attribute.AttributeClass?.Name == "GeneratedCodeAttribute"))
                {
                    result.Add(type);
                }
            }

            foreach (var child in root.GetNamespaceMembers())
            {
                CollectSourceTypes(child, result);
            }
        }

        private static bool IsGeneratedSourcePath(string? path) =>
            !string.IsNullOrEmpty(path) &&
            (path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
             path.Contains(
                 $"{System.IO.Path.DirectorySeparatorChar}.nuget{System.IO.Path.DirectorySeparatorChar}packages{System.IO.Path.DirectorySeparatorChar}",
                 StringComparison.OrdinalIgnoreCase));

        /// <summary>Finds public, concrete WinUI element types with the given simple name in the project and its references.</summary>
        public IReadOnlyList<INamedTypeSymbol> FindElementTypesByName(string simpleName)
        {
            if (string.IsNullOrEmpty(simpleName) ||
                _compilation.GetTypeByMetadataName("Microsoft.UI.Xaml.DependencyObject") is not { } dependencyObject)
            {
                return System.Array.Empty<INamedTypeSymbol>();
            }

            var result = new List<INamedTypeSymbol>();
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var type in _compilation
                         .GetSymbolsWithName(simpleName, SymbolFilter.Type)
                         .OfType<INamedTypeSymbol>())
            {
                // Project classes (converters, view models) are valid resource elements without deriving from DependencyObject.
                if (IsUsableClass(type) && !type.IsAbstract &&
                    (IsAssignableTo(type, dependencyObject) || IsXamlConstructible(type)) &&
                    seen.Add(type))
                {
                    result.Add(type);
                }
            }

            foreach (var type in GetReferencedElementTypes())
            {
                if (string.Equals(type.Name, simpleName, StringComparison.Ordinal) &&
                    !type.IsAbstract && seen.Add(type))
                {
                    result.Add(type);
                }
            }

            return result
                .OrderBy(type => type.ContainingNamespace?.ToDisplayString(), StringComparer.Ordinal)
                .ThenBy(type => type.ContainingAssembly?.Name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The distinct CLR namespaces reachable through an xmlns URI (using:, clr-namespace:, or a registered XmlnsDefinitionAttribute).</summary>
        public IEnumerable<string> ClrNamespacesForUri(string xmlnsUri)
        {
            foreach (var binding in NamespacesFor(xmlnsUri))
            {
                yield return binding.ClrNamespace;
            }
        }

        /// <summary>The WinUI named colors — the static public property names of Microsoft.UI.Colors (AliceBlue, CornflowerBlue, …, Transparent — 141 in the current SDK)</summary>
        public IReadOnlyList<string> GetNamedColors()
        {
            if (_namedColors is not null)
            {
                return _namedColors;
            }

            var colors = _compilation.GetTypeByMetadataName("Microsoft.UI.Colors");
            if (colors is null)
            {
                return _namedColors = System.Array.Empty<string>();
            }

            var names = colors.GetMembers()
                .OfType<IPropertySymbol>()
                .Where(p => p.IsStatic && p.DeclaredAccessibility == Accessibility.Public)
                .Select(p => p.Name)
                .ToList();

            return _namedColors = names;
        }

        /// <summary>The WinUI named font weights — the static public property names of Microsoft.UI.Text.FontWeights (Thin, ExtraLight, Light, SemiLight, Normal, Medium, SemiBold, Bold, ExtraBold</summary>
        public IReadOnlyList<string> GetFontWeights()
        {
            if (_fontWeights is not null)
            {
                return _fontWeights;
            }

            var weights = _compilation.GetTypeByMetadataName("Microsoft.UI.Text.FontWeights");
            if (weights is null)
            {
                return _fontWeights = System.Array.Empty<string>();
            }

            var names = weights.GetMembers()
                .OfType<IPropertySymbol>()
                .Where(p => p.IsStatic && p.DeclaredAccessibility == Accessibility.Public)
                .Select(p => p.Name)
                .ToList();

            return _fontWeights = names;
        }

        /// <summary>Gets framework theme resources from the WinUI package referenced by this compilation.</summary>
        public IReadOnlyList<ThemeResourceInfo> GetThemeResources() =>
            _themeResources ??= ThemeResourceCatalog.Load(_compilation, out _themeResourceCatalogDiscovered);

        private static void CollectUsableNamespaces(
            INamespaceSymbol ns,
            SortedSet<string> into,
            bool allowInternal)
        {
            if (!ns.IsGlobalNamespace &&
                ns.GetTypeMembers().Any(t =>
                    t.TypeKind == TypeKind.Class && !t.IsStatic &&
                    IsAccessibleTopLevelType(t, allowInternal)))
            {
                into.Add(ns.ToDisplayString());
            }

            foreach (var child in ns.GetNamespaceMembers())
            {
                CollectUsableNamespaces(child, into, allowInternal);
            }
        }

        /// <summary>Enumerates instantiable types available under an xmlns URI. Internal types are usable from the active project assembly; referenced assemblies remain public-only.</summary>
        public IEnumerable<INamedTypeSymbol> GetTypes(string xmlnsUri)
        {
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var binding in NamespacesFor(xmlnsUri))
            {
                var ns = ResolveNamespace(binding.Assembly.GlobalNamespace, binding.ClrNamespace);
                if (ns is null)
                {
                    continue;
                }

                foreach (var type in ns.GetTypeMembers())
                {
                    if (IsUsableClass(type) && seen.Add(type))
                    {
                        yield return type;
                    }
                }
            }
        }

        /// <summary>Enumerates every usable type under an xmlns URI. Internal types are usable from the active project assembly; referenced assemblies remain public-only.</summary>
        public IEnumerable<INamedTypeSymbol> GetAllTypes(string xmlnsUri)
        {
            var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (var binding in NamespacesFor(xmlnsUri))
            {
                var ns = ResolveNamespace(binding.Assembly.GlobalNamespace, binding.ClrNamespace);
                if (ns is null)
                {
                    continue;
                }

                foreach (var type in ns.GetTypeMembers())
                {
                    if (IsUsableType(type) && seen.Add(type))
                    {
                        yield return type;
                    }
                }
            }
        }

        /// <summary>Public, non-abstract runtime markup extensions available through an XML namespace. Results are cached for the lifetime of this immutable project compilation.</summary>
        public IReadOnlyList<INamedTypeSymbol> GetMarkupExtensionTypes(string xmlnsUri)
        {
            var canonicalUri = CanonicalizeNamespaceUri(xmlnsUri);
            if (canonicalUri.Length == 0 ||
                canonicalUri.Length > 1024 ||
                _missingMarkupExtensionNamespaces.ContainsKey(canonicalUri))
            {
                return System.Array.Empty<INamedTypeSymbol>();
            }

            if (_markupExtensionTypes.TryGetValue(canonicalUri, out var cached))
            {
                return cached;
            }

            var markupExtension = Capabilities.MarkupExtension;
            if (markupExtension is null)
            {
                return System.Array.Empty<INamedTypeSymbol>();
            }

            var namespaceTypes = GetAllTypes(canonicalUri).ToArray();
            if (namespaceTypes.Length == 0)
            {
                lock (_missingMarkupExtensionNamespacesGate)
                {
                    if (_missingMarkupExtensionNamespaces.Count <
                        MaxMissingMarkupExtensionNamespaces)
                    {
                        _missingMarkupExtensionNamespaces.TryAdd(canonicalUri, 0);
                    }
                }

                return System.Array.Empty<INamedTypeSymbol>();
            }

            var discovered = namespaceTypes
                .Where(IsMarkupExtensionType)
                .OrderBy(type => type.Name, StringComparer.Ordinal)
                .ToArray();
            return _markupExtensionTypes.GetOrAdd(canonicalUri, discovered);
        }

        internal int MarkupExtensionNamespaceCacheCount =>
            _markupExtensionTypes.Count + _missingMarkupExtensionNamespaces.Count;

        private static string CanonicalizeNamespaceUri(string xmlnsUri)
        {
            if (string.IsNullOrWhiteSpace(xmlnsUri))
            {
                return string.Empty;
            }

            if (xmlnsUri.StartsWith(UsingScheme, StringComparison.Ordinal))
            {
                return UsingScheme + xmlnsUri.Substring(UsingScheme.Length).Trim();
            }

            if (xmlnsUri.StartsWith(ClrNamespaceScheme, StringComparison.Ordinal))
            {
                var body = xmlnsUri.Substring(ClrNamespaceScheme.Length);
                int semi = body.IndexOf(';');
                var clrNamespace = (semi >= 0 ? body.Substring(0, semi) : body).Trim();
                if (semi < 0)
                {
                    return ClrNamespaceScheme + clrNamespace;
                }

                var rest = body.Substring(semi + 1);
                const string assemblyKey = "assembly=";
                int assemblyIndex = rest.IndexOf(
                    assemblyKey,
                    StringComparison.OrdinalIgnoreCase);
                var assemblyName = assemblyIndex >= 0
                    ? rest.Substring(assemblyIndex + assemblyKey.Length).Trim()
                    : string.Empty;
                return assemblyName.Length == 0
                    ? ClrNamespaceScheme + clrNamespace
                    : ClrNamespaceScheme + clrNamespace +
                      ";assembly=" + assemblyName.ToUpperInvariant();
            }

            return xmlnsUri;
        }

        public bool IsMarkupExtensionType(INamedTypeSymbol? type) =>
            type is not null &&
            IsPublicClass(type) &&
            !type.IsAbstract &&
            Capabilities.MarkupExtension is { } markupExtension &&
            !SymbolEqualityComparer.Default.Equals(type, markupExtension) &&
            IsAssignableTo(type, markupExtension);

        /// <summary>The XAML language intrinsic type aliases.</summary>
        public IEnumerable<KeyValuePair<string, INamedTypeSymbol>> GetXamlIntrinsicTypes(bool allTypeKinds)
        {
            foreach (var pair in XamlIntrinsicTypes)
            {
                if (_compilation.GetTypeByMetadataName(pair.Value) is { } symbol &&
                    (allTypeKinds ? IsPublicType(symbol) : IsPublicClass(symbol)))
                {
                    yield return new KeyValuePair<string, INamedTypeSymbol>(pair.Key, symbol);
                }
            }
        }

        /// <summary>True when the xmlns URI is understood by this type system — it maps to at least one CLR namespace that actually contains usable types.</summary>
        public bool IsKnownNamespace(string xmlnsUri) => GetAllTypes(xmlnsUri).Any();

        /// <summary>True when framework resources were discovered successfully and every XAML-bearing referenced assembly belongs to the platform catalog. Third-party libraries can contribute runtime resources that are not discoverable from project dictionaries, so their absence cannot be treated as authoritative.</summary>
        public bool IsResourceCatalogAuthoritative =>
            GetThemeResources().Count > 0 &&
            _themeResourceCatalogDiscovered &&
            !_assemblies.Any(assembly =>
                !SymbolEqualityComparer.Default.Equals(assembly, _compilation.Assembly) &&
                !IsPlatformResourceAssembly(assembly.Identity.Name));

        private static bool IsPlatformResourceAssembly(string name) =>
            name.Equals("Microsoft.WinUI", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Microsoft.UI.Xaml", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Microsoft.WindowsAppRuntime", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("WinRT.Runtime", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("System", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("netstandard", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Microsoft.CSharp", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Microsoft.VisualBasic", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Windows.", StringComparison.OrdinalIgnoreCase);

        /// <summary>Enumerates the members usable as XAML attributes on type: public settable properties and public events, walking base types (most-derived wins on name collisions).</summary>
        public IEnumerable<XamlMemberInfo> GetMembers(INamedTypeSymbol type)
        {
            if (type is null)
            {
                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member.DeclaredAccessibility != Accessibility.Public || member.IsStatic)
                    {
                        continue;
                    }

                    switch (member)
                    {
                        case IPropertySymbol { SetMethod: { DeclaredAccessibility: Accessibility.Public } } p
                            when !p.IsIndexer && seen.Add(p.Name):
                            yield return new XamlMemberInfo(p.Name, XamlMemberKind.Property, p, p.Type, t);
                            break;

                        case IEventSymbol e when seen.Add(e.Name):
                            yield return new XamlMemberInfo(e.Name, XamlMemberKind.Event, e, e.Type, t);
                            break;
                    }
                }
            }
        }

        /// <summary>Finds a single attribute member by name on a type (settable property or event).</summary>
        public XamlMemberInfo? FindMember(INamedTypeSymbol type, string memberName) =>
            GetMembers(type).FirstOrDefault(m => string.Equals(m.Name, memberName, StringComparison.Ordinal));

        /// <summary>Enumerates members accepted in attribute syntax, including SDK-supported
        /// concise collection syntax such as Grid.RowDefinitions="Auto,*".</summary>
        public IEnumerable<XamlMemberInfo> GetAttributeMembers(INamedTypeSymbol type)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in GetMembers(type))
            {
                if (seen.Add(member.Name))
                {
                    yield return member;
                }
            }

            foreach (var member in GetPropertyElementMembers(type))
            {
                if (member.Type is not null &&
                    IsGridDefinitionCollection(member.Type) &&
                    seen.Add(member.Name))
                {
                    yield return member;
                }
            }
        }

        /// <summary>Finds a member accepted in attribute syntax.</summary>
        public XamlMemberInfo? FindAttributeMember(INamedTypeSymbol type, string memberName) =>
            GetAttributeMembers(type)
                .FirstOrDefault(member => string.Equals(member.Name, memberName, StringComparison.Ordinal));

        public bool IsGridDefinitionCollection(ITypeSymbol type) =>
            Capabilities.RowDefinitionCollection is { } rows &&
                SymbolEqualityComparer.Default.Equals(type, rows) ||
            Capabilities.ColumnDefinitionCollection is { } columns &&
                SymbolEqualityComparer.Default.Equals(type, columns);

        /// <summary>True when the type or a base type declares any public instance property or event with the given name.</summary>
        public bool HasMember(INamedTypeSymbol type, string memberName)
        {
            if (type is null || string.IsNullOrEmpty(memberName))
            {
                return false;
            }

            for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers(memberName))
                {
                    if (member.DeclaredAccessibility == Accessibility.Public && !member.IsStatic &&
                        member is IPropertySymbol or IEventSymbol)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Property-element validation: does type (or a base type) expose a public, non-static instance PROPERTY named memberName?</summary>
        public bool HasProperty(INamedTypeSymbol type, string memberName)
        {
            if (type is null || string.IsNullOrEmpty(memberName))
            {
                return false;
            }

            for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers(memberName))
                {
                    if (member.DeclaredAccessibility == Accessibility.Public && !member.IsStatic &&
                        member is IPropertySymbol)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Candidate member NAMES for a misspelled ATTRIBUTE on type, mirroring HasMember: every public</summary>
        public IEnumerable<string> GetAttributeCandidateNames(INamedTypeSymbol type)
        {
            foreach (var member in GetAttributeMembers(type))
            {
                yield return member.Name;
            }
        }

        /// <summary>Candidate member NAMES for a misspelled PROPERTY ELEMENT on owner, mirroring HasProperty + HasAttachedMember: every public, non-static instance property (get-only INCLUDED,</summary>
        public IEnumerable<string> GetPropertyElementCandidateNames(INamedTypeSymbol owner)
        {
            if (owner is null)
            {
                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? t = owner; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers())
                {
                    if (member is IPropertySymbol { IsIndexer: false } p && !p.IsStatic &&
                        p.DeclaredAccessibility == Accessibility.Public && seen.Add(p.Name))
                    {
                        yield return p.Name;
                    }
                }
            }

            foreach (var attached in GetAttachedProperties(owner))
            {
                if (seen.Add(attached.Name))
                {
                    yield return attached.Name;
                }
            }
        }

        /// <summary>Properties that can be authored in property-element form: publicly settable
        /// properties, get-only collections, and attached properties.</summary>
        public IEnumerable<XamlMemberInfo> GetPropertyElementMembers(INamedTypeSymbol owner)
        {
            if (owner is null)
            {
                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? type = owner; type is not null; type = type.BaseType)
            {
                foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
                {
                    if (property.IsStatic ||
                        property.IsIndexer ||
                        property.DeclaredAccessibility != Accessibility.Public ||
                        !seen.Add(property.Name))
                    {
                        continue;
                    }

                    bool publiclySettable =
                        property.SetMethod?.DeclaredAccessibility == Accessibility.Public;
                    bool getOnlyCollection =
                        property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
                        GetCollectionElementType(property.Type) is not null;
                    if (publiclySettable || getOnlyCollection)
                    {
                        yield return new XamlMemberInfo(
                            property.Name,
                            XamlMemberKind.Property,
                            property,
                            property.Type,
                            type);
                    }
                }
            }

            foreach (var attached in GetAttachedProperties(owner))
            {
                if (seen.Add(attached.Name))
                {
                    yield return attached;
                }
            }
        }

        /// <summary>Enumerates the attached properties declared by owner — the WinUI pattern of a static GetXxx(DependencyObject) / SetXxx(DependencyObject, T) pair.</summary>
        public IEnumerable<XamlMemberInfo> GetAttachedProperties(INamedTypeSymbol owner)
        {
            if (owner is null)
            {
                yield break;
            }

            var setters = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);
            var getters = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);

            for (INamedTypeSymbol? t = owner; t is not null; t = t.BaseType)
            {
                foreach (var method in t.GetMembers().OfType<IMethodSymbol>())
                {
                    if (!method.IsStatic || method.DeclaredAccessibility != Accessibility.Public)
                    {
                        continue;
                    }

                    if (method.Name.StartsWith("Get", StringComparison.Ordinal) &&
                        method.Parameters.Length == 1 &&
                        !method.ReturnsVoid)
                    {
                        var name = method.Name.Substring(3);
                        if (!getters.ContainsKey(name))
                        {
                            getters[name] = method;
                        }
                    }
                    else if (method.Name.StartsWith("Set", StringComparison.Ordinal) &&
                             method.Parameters.Length == 2 &&
                             method.ReturnsVoid)
                    {
                        var name = method.Name.Substring(3);
                        if (!setters.ContainsKey(name))
                        {
                            setters[name] = method;
                        }
                    }
                }
            }

            foreach (var pair in getters)
            {
                if (setters.ContainsKey(pair.Key))
                {
                    yield return new XamlMemberInfo(
                        pair.Key, XamlMemberKind.AttachedProperty, pair.Value, pair.Value.ReturnType, owner);
                }
            }
        }

        /// <summary>Lenient check for attached-property attribute validation: does owner (or a base type) expose a public static Get{member} (1 arg, non-void) or Set{member} (2 args, void) accessor?</summary>
        public bool HasAttachedMember(INamedTypeSymbol owner, string member)
            => GetAttachedMemberType(owner, member) is not null;

        /// <summary>True when an attached-property accessor accepts the target element as its receiver.</summary>
        public static bool IsAttachedPropertyApplicable(
            XamlMemberInfo member,
            ITypeSymbol targetType) =>
            member.Symbol is IMethodSymbol { Parameters.Length: > 0 } accessor &&
            IsAssignableTo(targetType, accessor.Parameters[0].Type);

        /// <summary>Enumerates the members bindable via {x:Bind} on type: public instance properties (with a getter), fields, and ordinary methods.</summary>
        public IEnumerable<ISymbol> GetBindableMembers(
            ITypeSymbol? type,
            bool includeRootNonPublic = false,
            ISymbol? accessWithin = null)
        {
            if (type is null)
            {
                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in SelfAndBases(type))
            {
                foreach (var member in t.GetMembers())
                {
                    var accessibilitySymbol = member is IPropertySymbol { GetMethod: { } getter }
                        ? getter
                        : member;
                    bool contextuallyAccessible =
                        accessWithin is not null &&
                        IsSymbolAccessibleWithin(accessibilitySymbol, accessWithin, type);
                    bool rootNonPublic =
                        includeRootNonPublic &&
                        (accessWithin is null ||
                         SymbolEqualityComparer.Default.Equals(type, accessWithin)) &&
                        IsSymbolAccessibleWithin(accessibilitySymbol, accessWithin ?? type, type);
                    if ((accessibilitySymbol.DeclaredAccessibility != Accessibility.Public &&
                         !contextuallyAccessible &&
                         !rootNonPublic) ||
                        member.IsStatic ||
                        (member is IFieldSymbol { IsExplicitlyNamedTupleElement: true } && !IsValueTupleItemField(member)) ||
                        (member.IsImplicitlyDeclared && !IsValueTupleItemField(member)))
                    {
                        continue;
                    }

                    switch (member)
                    {
                        case IPropertySymbol { IsIndexer: false, GetMethod: not null } p when seen.Add(p.Name):
                            yield return p;
                            break;

                        case IFieldSymbol f when seen.Add(f.Name):
                            yield return f;
                            break;

                        case IMethodSymbol { MethodKind: MethodKind.Ordinary } m when seen.Add(m.Name):
                            yield return m;
                            break;
                    }
                }
            }
        }

        /// <summary>Roslyn marks tuple ItemN fields implicit; only Item1-Item7 are real ValueTuple fields (later ones sit under Rest).</summary>
        /// <remarks>Other explicit element names (Count) are C#-only, so the WinUI compiler rejects them and they are excluded above.</remarks>
        private static bool IsValueTupleItemField(ISymbol member) =>
            member is IFieldSymbol { ContainingType.IsTupleType: true, Name: "Item1" or "Item2" or "Item3" or "Item4" or "Item5" or "Item6" or "Item7" };

        /// <summary>Enumerates every callable method available to an x:Bind root, preserving overloads so function-binding validation can check argument counts.</summary>
        public IEnumerable<IMethodSymbol> GetBindableMethods(
            ITypeSymbol? type,
            bool includeRootNonPublic = false,
            ISymbol? accessWithin = null)
        {
            if (type is null)
            {
                yield break;
            }

            // A derived method hides inherited ones only with the same parameter count, as in C# overload resolution.
            var seenSignatures = new HashSet<(string Name, int Arity)>();
            var yielded = new List<IMethodSymbol>();
            foreach (var t in SelfAndBases(type))
            {
                var methods = t.GetMembers().OfType<IMethodSymbol>()
                    .Where(method =>
                        method.MethodKind == MethodKind.Ordinary &&
                        !method.IsStatic &&
                        !method.IsImplicitlyDeclared &&
                        (method.DeclaredAccessibility == Accessibility.Public ||
                         (accessWithin is not null &&
                          IsSymbolAccessibleWithin(method, accessWithin, type)) ||
                         (includeRootNonPublic &&
                          (accessWithin is null ||
                           SymbolEqualityComparer.Default.Equals(type, accessWithin)) &&
                          IsSymbolAccessibleWithin(method, accessWithin ?? type, type))))
                    .Where(method => !seenSignatures.Contains((method.Name, method.Parameters.Length)))
                    .ToArray();
                foreach (var method in methods)
                {
                    yielded.Add(method);
                    yield return method;
                }

                foreach (var method in methods)
                {
                    seenSignatures.Add((method.Name, method.Parameters.Length));
                }
            }

            // SelfAndBases stops before object. The WinUI compiler also finds object's public methods on
            // class and struct receivers, even beside overloads, so skip only overrides (same parameter types).
            if (type.TypeKind == TypeKind.Interface)
            {
                yield break;
            }

            foreach (var method in _compilation.GetSpecialType(SpecialType.System_Object)
                         .GetMembers().OfType<IMethodSymbol>())
            {
                if (method is { MethodKind: MethodKind.Ordinary, IsStatic: false, DeclaredAccessibility: Accessibility.Public } &&
                    !yielded.Any(seen => HasSameSignature(seen, method)))
                {
                    yield return method;
                }
            }
        }

        private static bool HasSameSignature(IMethodSymbol left, IMethodSymbol right) =>
            left.Name == right.Name &&
            left.Parameters.Length == right.Parameters.Length &&
            left.Parameters.Zip(right.Parameters).All(pair =>
                SymbolEqualityComparer.Default.Equals(pair.First.Type, pair.Second.Type));

        public IEnumerable<ISymbol> GetBindableStaticMembers(ITypeSymbol? type, ISymbol? accessWithin = null, bool forOverloadLookup = false)
        {
            if (type is null)
            {
                yield break;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var seenMethodSignatures = new HashSet<(string Name, int Arity)>();
            // Overload lookup also reaches object's statics and inherited overloads of another arity.
            var types = forOverloadLookup && type.TypeKind != TypeKind.Interface
                ? SelfAndBases(type).Append(_compilation.GetSpecialType(SpecialType.System_Object))
                : SelfAndBases(type);
            foreach (var current in types)
            {
                var members = current.GetMembers()
                    .Where(member =>
                        member.IsStatic &&
                        !member.IsImplicitlyDeclared &&
                        IsReadableSymbolAccessible(member, accessWithin, type))
                    .ToArray();
                foreach (var group in members.GroupBy(member => member.Name, StringComparer.Ordinal))
                {
                    bool firstSeen = seen.Add(group.Key);
                    if (!firstSeen && !forOverloadLookup)
                    {
                        continue;
                    }

                    var yielded = new List<IMethodSymbol>();
                    foreach (var member in group)
                    {
                        if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method)
                        {
                            if (firstSeen || !seenMethodSignatures.Contains((method.Name, method.Parameters.Length)))
                            {
                                yielded.Add(method);
                                yield return method;
                            }
                        }
                        else if (firstSeen &&
                                 member is IPropertySymbol { IsIndexer: false, GetMethod: not null } or IFieldSymbol)
                        {
                            yield return member;
                        }
                    }

                    foreach (var method in yielded)
                    {
                        seenMethodSignatures.Add((method.Name, method.Parameters.Length));
                    }
                }
            }
        }

        /// <summary>Returns the value type of an attached-property accessor, accepting either accessor half.</summary>
        public ITypeSymbol? GetAttachedMemberType(INamedTypeSymbol owner, string member)
            => GetAttachedMemberType(owner, member, targetType: null);

        /// <summary>Returns the value type of an attached-property accessor that accepts the optional target element.</summary>
        public ITypeSymbol? GetAttachedMemberType(
            INamedTypeSymbol owner,
            string member,
            ITypeSymbol? targetType)
        {
            if (owner is null || string.IsNullOrEmpty(member))
            {
                return null;
            }

            for (INamedTypeSymbol? t = owner; t is not null; t = t.BaseType)
            {
                foreach (var method in t.GetMembers())
                {
                    if (method is not IMethodSymbol { IsStatic: true, DeclaredAccessibility: Accessibility.Public } m)
                    {
                        continue;
                    }

                    if (string.Equals(m.Name, "Get" + member, StringComparison.Ordinal) &&
                        m.Parameters.Length == 1 && !m.ReturnsVoid &&
                        (targetType is null ||
                         IsAssignableTo(targetType, m.Parameters[0].Type)))
                    {
                        return m.ReturnType;
                    }

                    if (string.Equals(m.Name, "Set" + member, StringComparison.Ordinal) &&
                        m.Parameters.Length == 2 && m.ReturnsVoid &&
                        (targetType is null ||
                         IsAssignableTo(targetType, m.Parameters[0].Type)))
                    {
                        return m.Parameters[1].Type;
                    }
                }
            }

            return null;
        }

        /// <summary>True for RelativePanel attached properties whose SDK getter signature marks an element-name alignment target rather than a boolean *WithPanel flag.</summary>
        public bool IsRelativePanelElementReference(INamedTypeSymbol owner, string member)
        {
            var relativePanel = Capabilities.RelativePanel;
            var uiElement = Capabilities.UIElement;
            if (relativePanel is null ||
                uiElement is null ||
                !SymbolEqualityComparer.Default.Equals(owner, relativePanel))
            {
                return false;
            }

            return GetAttachedProperties(owner)
                .FirstOrDefault(candidate => string.Equals(candidate.Name, member, StringComparison.Ordinal))
                ?.Symbol is IMethodSymbol
                {
                    ReturnType.SpecialType: SpecialType.System_Object,
                    Parameters.Length: 1,
                } getter &&
                SymbolEqualityComparer.Default.Equals(getter.Parameters[0].Type, uiElement);
        }

        /// <summary>The value type produced by a bindable member (property/field type, or method return).</summary>
        public static ITypeSymbol? GetMemberType(ISymbol member) => member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            IMethodSymbol m => m.ReturnType,
            _ => null,
        };

        /// <summary>Resolves the declared type of a public instance property by name, walking base types.</summary>
        public ITypeSymbol? GetPropertyType(INamedTypeSymbol type, string propertyName)
        {
            if (type is null || string.IsNullOrEmpty(propertyName))
            {
                return null;
            }

            for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                foreach (var member in t.GetMembers(propertyName))
                {
                    if (member is IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public } p)
                    {
                        return p.Type;
                    }
                }
            }

            return null;
        }

        /// <summary>The type of the elements accepted as XAML child content of type: resolves the [ContentProperty] (walking the base chain for the most-derived declaration, since XAML inherits it)</summary>
        public ITypeSymbol? GetContentPropertyType(INamedTypeSymbol type)
        {
            var propertyType = GetContentPropertyDeclaredType(type);
            return GetCollectionElementType(propertyType) ?? propertyType;
        }

        /// <summary>Gets the declared type of the SDK-described XAML content property, before collection unwrapping.</summary>
        public ITypeSymbol? GetContentPropertyDeclaredType(INamedTypeSymbol type) =>
            GetContentPropertyName(type) is { } propertyName ? GetPropertyType(type, propertyName) : null;

        /// <summary>Gets the name declared by the most-derived [ContentProperty] attribute, or null.</summary>
        public string? GetContentPropertyName(INamedTypeSymbol type)
        {
            if (type is null || Capabilities.ContentPropertyAttribute is not { } contentPropertyAttribute)
            {
                return null;
            }

            for (INamedTypeSymbol? t = type; t is not null; t = t.BaseType)
            {
                foreach (var attr in t.GetAttributes())
                {
                    if (!SymbolEqualityComparer.Default.Equals(attr.AttributeClass, contentPropertyAttribute))
                    {
                        continue;
                    }

                    string? propertyName = null;
                    foreach (var na in attr.NamedArguments)
                    {
                        if (na.Key == "Name" && na.Value.Value is string s)
                        {
                            propertyName = s;
                            break;
                        }
                    }

                    if (propertyName is null && attr.ConstructorArguments.Length == 1 &&
                        attr.ConstructorArguments[0].Value is string cs)
                    {
                        propertyName = cs;
                    }

                    return string.IsNullOrEmpty(propertyName) ? null : propertyName;
                }
            }

            return null;
        }

        /// <summary>Returns the XAML child type for an array or generic collection. Dictionary content consists of keyed values rather than CLR KeyValuePair entries.</summary>
        public static ITypeSymbol? GetCollectionElementType(ITypeSymbol? type)
        {
            if (type is null)
            {
                return null;
            }

            if (type is IArrayTypeSymbol array)
            {
                return array.ElementType;
            }

            IEnumerable<INamedTypeSymbol> interfaces = type.AllInterfaces;
            if (type is INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
            {
                interfaces = new[] { iface }.Concat(interfaces);
            }

            foreach (var i in interfaces)
            {
                if (i is { IsGenericType: true, TypeArguments.Length: 2 } &&
                    i.ConstructedFrom.MetadataName == "IDictionary`2" &&
                    i.ConstructedFrom.ContainingNamespace.ToDisplayString() == "System.Collections.Generic")
                {
                    return i.TypeArguments[1];
                }
            }

            foreach (var i in interfaces)
            {
                if (i is { IsGenericType: true, TypeArguments.Length: 1 } &&
                    i.ConstructedFrom.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)
                {
                    return i.TypeArguments[0];
                }
            }

            return null;
        }

        /// <summary> True when <paramref name="candidate"/> is <paramref name="target"/> or derives from it (class base chain). Used to scope property-element child completion to assignable types.</summary>
        public static bool IsAssignableTo(ITypeSymbol candidate, ITypeSymbol target)
        {
            if (SymbolEqualityComparer.Default.Equals(candidate, target) ||
                target.SpecialType == SpecialType.System_Object ||
                candidate.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, target)))
            {
                return true;
            }

            foreach (var t in SelfAndBases(candidate))
            {
                if (SymbolEqualityComparer.Default.Equals(t, target))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>True when the type or anything it inherits from failed to resolve, so member lookup on it is incomplete.</summary>
        public static bool HasUnresolvedInheritance(ITypeSymbol? type)
        {
            if (type is null)
            {
                return false;
            }

            if (type.TypeKind == TypeKind.Error)
            {
                return true;
            }

            if (type.TypeKind == TypeKind.Interface)
            {
                return type.AllInterfaces.Any(inherited => inherited.TypeKind == TypeKind.Error);
            }

            for (var t = type.BaseType; t is not null; t = t.BaseType)
            {
                if (t.TypeKind == TypeKind.Error)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>The type and its inheritance chain to draw members from: for a class, the base-type chain up to (but excluding) object; for an interface, the interface plus all it inherits.</summary>
        private static IEnumerable<ITypeSymbol> SelfAndBases(ITypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Interface)
            {
                yield return type;
                foreach (var inherited in type.AllInterfaces)
                {
                    yield return inherited;
                }

                yield break;
            }

            for (ITypeSymbol? t = type; t is not null && t.SpecialType != SpecialType.System_Object; t = t.BaseType)
            {
                yield return t;
            }
        }

        // --- namespace resolution ----------------------------------------------------------------

        private IEnumerable<NamespaceBinding> NamespacesFor(string? xmlnsUri)
        {
            if (string.IsNullOrEmpty(xmlnsUri))
            {
                yield break;
            }

            if (xmlnsUri!.StartsWith(UsingScheme, StringComparison.Ordinal))
            {
                var clrNamespace = xmlnsUri.Substring(UsingScheme.Length).Trim();
                foreach (var asm in _assemblies)
                {
                    yield return new NamespaceBinding(asm, clrNamespace);
                }

                yield break;
            }

            if (xmlnsUri.StartsWith(ClrNamespaceScheme, StringComparison.Ordinal))
            {
                foreach (var binding in ParseClrNamespace(xmlnsUri))
                {
                    yield return binding;
                }

                yield break;
            }

            if (_xmlnsMap.TryGetValue(xmlnsUri, out var bindings))
            {
                foreach (var binding in bindings)
                {
                    yield return binding;
                }
            }
        }

        private IEnumerable<NamespaceBinding> ParseClrNamespace(string uri)
        {
            // clr-namespace:Some.Ns[;assembly=AsmName]
            var body = uri.Substring(ClrNamespaceScheme.Length);
            string clrNamespace = body;
            string? assemblyName = null;

            int semi = body.IndexOf(';');
            if (semi >= 0)
            {
                clrNamespace = body.Substring(0, semi).Trim();
                var rest = body.Substring(semi + 1);
                const string assemblyKey = "assembly=";
                int idx = rest.IndexOf(assemblyKey, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    assemblyName = rest.Substring(idx + assemblyKey.Length).Trim();
                }
            }

            IEnumerable<IAssemblySymbol> candidates = assemblyName is { Length: > 0 }
                ? _assemblies.Where(a => string.Equals(a.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                : _assemblies;

            foreach (var asm in candidates)
            {
                yield return new NamespaceBinding(asm, clrNamespace);
            }
        }

        private static INamedTypeSymbol? FindType(NamespaceBinding binding, string localName)
        {
            var ns = ResolveNamespace(binding.Assembly.GlobalNamespace, binding.ClrNamespace);
            return ns?.GetTypeMembers(localName).FirstOrDefault();
        }

        private static INamespaceSymbol? ResolveNamespace(INamespaceSymbol root, string dotted)
        {
            var current = root;
            if (string.IsNullOrEmpty(dotted))
            {
                return current;
            }

            foreach (var part in dotted.Split('.'))
            {
                current = current.GetNamespaceMembers()
                    .FirstOrDefault(n => string.Equals(n.Name, part, StringComparison.Ordinal));
                if (current is null)
                {
                    return null;
                }
            }

            return current;
        }

        private static bool IsPublicClass(INamedTypeSymbol type) =>
            type.DeclaredAccessibility == Accessibility.Public &&
            type.TypeKind == TypeKind.Class &&
            !type.IsStatic;

        private bool IsUsableClass(INamedTypeSymbol type) =>
            IsAccessibleTopLevelType(
                type,
                SymbolEqualityComparer.Default.Equals(
                    type.ContainingAssembly,
                    _compilation.Assembly)) &&
            type.TypeKind == TypeKind.Class &&
            !type.IsStatic;

        private bool IsUsableType(INamedTypeSymbol type) =>
            IsAccessibleTopLevelType(
                type,
                SymbolEqualityComparer.Default.Equals(
                    type.ContainingAssembly,
                    _compilation.Assembly)) &&
            type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum
                or TypeKind.Interface or TypeKind.Delegate;

        private static bool IsAccessibleTopLevelType(
            INamedTypeSymbol type,
            bool allowInternal) =>
            type.DeclaredAccessibility == Accessibility.Public ||
            (allowInternal &&
             type.DeclaredAccessibility == Accessibility.Internal);

        private static bool IsPublicType(INamedTypeSymbol type) =>
            type.DeclaredAccessibility == Accessibility.Public &&
            type.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum
                or TypeKind.Interface or TypeKind.Delegate;

        private static Dictionary<string, List<NamespaceBinding>> BuildXmlnsMap(
            ImmutableArray<IAssemblySymbol> assemblies)
        {
            var map = new Dictionary<string, List<NamespaceBinding>>(StringComparer.Ordinal);

            foreach (var asm in assemblies)
            {
                foreach (var attr in asm.GetAttributes())
                {
                    if (attr.AttributeClass?.Name != "XmlnsDefinitionAttribute" ||
                        attr.ConstructorArguments.Length < 2)
                    {
                        continue;
                    }

                    if (attr.ConstructorArguments[0].Value is not string xmlNamespace ||
                        attr.ConstructorArguments[1].Value is not string clrNamespace)
                    {
                        continue;
                    }

                    // An optional AssemblyName named-argument can retarget the CLR namespace to another assembly; default to the declaring assembly.
                    var target = asm;
                    foreach (var named in attr.NamedArguments)
                    {
                        if (string.Equals(named.Key, "AssemblyName", StringComparison.Ordinal) &&
                            named.Value.Value is string retarget)
                        {
                            target = assemblies.FirstOrDefault(
                                a => string.Equals(a.Name, retarget, StringComparison.OrdinalIgnoreCase)) ?? asm;
                        }
                    }

                    if (!map.TryGetValue(xmlNamespace, out var list))
                    {
                        list = new List<NamespaceBinding>();
                        map[xmlNamespace] = list;
                    }

                    list.Add(new NamespaceBinding(target, clrNamespace));
                }
            }

            return map;
        }

        /// <summary>Adds the WinUI presentation-namespace convention mapping when the referenced assemblies carry no XmlnsDefinitionAttribute for it (the common case).</summary>
        private static void AddConventionNamespaces(
            Dictionary<string, List<NamespaceBinding>> map, ImmutableArray<IAssemblySymbol> assemblies)
        {
            if (map.ContainsKey(PresentationNamespace))
            {
                return;
            }

            var bindings = new List<NamespaceBinding>();
            foreach (var asm in assemblies)
            {
                foreach (var root in PresentationRoots)
                {
                    var rootNs = ResolveNamespace(asm.GlobalNamespace, root);
                    if (rootNs is null)
                    {
                        continue;
                    }

                    foreach (var ns in EnumerateSelfAndDescendants(rootNs))
                    {
                        bindings.Add(new NamespaceBinding(asm, ns.ToDisplayString()));
                    }
                }
            }

            if (bindings.Count > 0)
            {
                map[PresentationNamespace] = bindings;
            }
        }

        private static IEnumerable<INamespaceSymbol> EnumerateSelfAndDescendants(INamespaceSymbol ns)
        {
            yield return ns;
            foreach (var child in ns.GetNamespaceMembers())
            {
                foreach (var descendant in EnumerateSelfAndDescendants(child))
                {
                    yield return descendant;
                }
            }
        }

        private readonly record struct NamespaceBinding(IAssemblySymbol Assembly, string ClrNamespace);
    }

    /// <summary>The kind of XAML member a <see cref="XamlMemberInfo"/> describes.</summary>
    public enum XamlMemberKind
    {
        /// <summary>A settable instance property (usable as an attribute or property element).</summary>
        Property,

        /// <summary>An event (usable as an attribute mapping to a handler).</summary>
        Event,

        /// <summary>An attached property (a static Get/Set pair.</summary>
        AttachedProperty,
    }

    /// <summary>A resolved XAML-relevant member: its name, kind, the underlying Roslyn symbol, its value type, and the type that declared it.</summary>
    public sealed class XamlMemberInfo
    {
        internal XamlMemberInfo(
            string name,
            XamlMemberKind kind,
            ISymbol symbol,
            ITypeSymbol? type,
            INamedTypeSymbol declaringType)
        {
            Name = name;
            Kind = kind;
            Symbol = symbol;
            Type = type;
            DeclaringType = declaringType;
        }

        /// <summary>The XAML-facing member name.</summary>
        public string Name { get; }

        /// <summary>Whether this is a property, event, or attached property.</summary>
        public XamlMemberKind Kind { get; }

        /// <summary>The underlying Roslyn symbol (property, event, or the attached-property getter).</summary>
        public ISymbol Symbol { get; }

        /// <summary>The member's value type (property type, event handler type, attached-property type).</summary>
        public ITypeSymbol? Type { get; }

        /// <summary>The type that declares this member (may be a base type of the queried type).</summary>
        public INamedTypeSymbol DeclaringType { get; }
    }
}

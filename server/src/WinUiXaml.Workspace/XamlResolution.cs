using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace WinUiXaml.Workspace
{
    /// <summary>The result of associating a .xaml file with the project and type system that give it meaning: the owning project, the resolved x:Class type, and the set of referenced assemblies.</summary>
    public sealed class XamlResolution
    {
        internal XamlResolution(
            string xamlPath,
            string projectPath,
            string? className,
            INamedTypeSymbol? classSymbol,
            Compilation compilation,
            ImmutableArray<IAssemblySymbol> referencedAssemblies,
            ImmutableArray<string> xamlFiles,
            string? applicationDefinitionPath,
            ImmutableArray<string> unresolvedProjectReferences = default,
            string? generatorFailure = null,
            ImmutableHashSet<string>? projectPaths = null,
            ImmutableHashSet<string>? generatorInputFiles = null,
            bool bindingDiagnosticsEnabled = false)
        {
            XamlPath = xamlPath;
            ProjectPath = projectPath;
            ClassName = className;
            ClassSymbol = classSymbol;
            Compilation = compilation;
            ReferencedAssemblies = referencedAssemblies;
            XamlFiles = xamlFiles;
            ApplicationDefinitionPath = applicationDefinitionPath;
            GeneratorFailure = generatorFailure;
            BindingDiagnosticsEnabled = bindingDiagnosticsEnabled;
            ProjectPaths = projectPaths ?? ImmutableHashSet<string>.Empty;
            GeneratorInputFiles = generatorInputFiles ?? ImmutableHashSet<string>.Empty;
            UnresolvedProjectReferences = unresolvedProjectReferences.IsDefault
                ? ImmutableArray<string>.Empty
                : unresolvedProjectReferences;
        }

        /// <summary>Absolute, normalized path to the <c>.xaml</c> file.</summary>
        public string XamlPath { get; }

        /// <summary>Absolute, normalized path to the owning project file.</summary>
        public string ProjectPath { get; }

        /// <summary>The <c>x:Class</c> value declared on the root element, or null if absent.</summary>
        public string? ClassName { get; }

        /// <summary> The resolved <c>x:Class</c> type symbol, or null if the file declares no <c>x:Class</c> or the type is not present in the compilation.</summary>
        public INamedTypeSymbol? ClassSymbol { get; }

        /// <summary>The owning project's C# compilation.</summary>
        public Compilation Compilation { get; }

        /// <summary> The assemblies referenced by the project (managed + WinMD). This is the raw material for the XAML type-system provider (#5): the set of types that can appear in the document.</summary>
        public ImmutableArray<IAssemblySymbol> ReferencedAssemblies { get; }

        /// <summary>Evaluated Page and ApplicationDefinition files owned by the project.</summary>
        public ImmutableArray<string> XamlFiles { get; }

        /// <summary>The evaluated ApplicationDefinition file, if the project has one.</summary>
        public string? ApplicationDefinitionPath { get; }

        /// <summary>
        /// Referenced assemblies missing at load; non-empty means fallback restored type resolution, but markup output and generated members still require a build.
        /// </summary>
        public ImmutableArray<string> UnresolvedProjectReferences { get; }

        /// <summary>
        /// Non-null when the generator host could not run, so <c>{x:Bind}</c> and completion are missing generated members even though every other symbol resolved.
        /// </summary>
        public string? GeneratorFailure { get; }

        /// <summary>Projects whose source contributes to the compilation, including referenced projects outside the workspace root.</summary>
        public ImmutableHashSet<string> ProjectPaths { get; }

        /// <summary>Analyzer-config and AdditionalFiles inputs consumed by source generators.</summary>
        public ImmutableHashSet<string> GeneratorInputFiles { get; }

        /// <summary>True when the project's WinUI compiler reports untyped-Binding AOT warnings (EnableBindingDiagnostics).</summary>
        public bool BindingDiagnosticsEnabled { get; }

        /// <summary>Rebinds the document's in-memory <c>x:Class</c> against the same immutable project compilation. This avoids rebuilding project-wide XAML metadata for an XML-only edit.</summary>
        public XamlResolution WithClassName(string? className) =>
            new(
                XamlPath,
                ProjectPath,
                className,
                className is null ? null : Compilation.GetTypeByMetadataName(className),
                Compilation,
                ReferencedAssemblies,
                XamlFiles,
                ApplicationDefinitionPath,
                UnresolvedProjectReferences,
                GeneratorFailure,
                ProjectPaths,
                GeneratorInputFiles,
                BindingDiagnosticsEnabled);
    }
}

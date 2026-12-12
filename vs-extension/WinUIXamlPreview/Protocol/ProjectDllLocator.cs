#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Best-effort discovery of the built user assembly for a <c>.xaml</c> document, so custom
    /// controls resolve through the surface's provider chain. Walks up to the nearest
    /// <c>.csproj</c> and returns the newest matching <c>&lt;project&gt;.dll</c> under its
    /// <c>bin</c> tree (assumes a recent build).
    ///
    /// This is a deliberate Phase-1 shortcut. Full parity with the VS Code client — evaluate the
    /// project, build it, shadow-copy the output, and (Option A) generate a version-matched design
    /// host — is a follow-up that ports <c>projectResolver.ts</c> / <c>hostBuilder.ts</c> to C#.
    /// </summary>
    internal static class ProjectDllLocator
    {
        // The packaged-build note is the same on every open of the project; say it once per build output.
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> WarnedPackaged =
            new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        public static string? FindUserDll(string? xamlPath, Action<string>? log = null)
        {
            log ??= _ => { };

            if (string.IsNullOrWhiteSpace(xamlPath))
            {
                return null;
            }

            var csproj = FindOwningCsproj(xamlPath!);
            if (csproj == null)
            {
                var other = NearestNonCsharpProject(xamlPath!);
                log(other != null
                    ? $"The page belongs to {Path.GetFileName(other)}, which is not a C# project; custom types won't resolve (rendering framework-only)."
                    : "No owning .csproj found for the document.");
                return null;
            }

            var projectDir = Path.GetDirectoryName(csproj)!;
            var assemblyName = AssemblyNameFor(csproj);
            var outputDirs = OutputDirs(csproj).Where(Directory.Exists).ToList();
            var binDir = outputDirs.Count == 1 ? outputDirs[0] : string.Join(", ", outputDirs);
            if (outputDirs.Count == 0)
            {
                log($"No bin directory under {projectDir}; rendering framework-only.");
                return null;
            }

            try
            {
                var dlls = outputDirs
                    .SelectMany(d => Directory.EnumerateFiles(d, assemblyName + ".dll", SearchOption.AllDirectories))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();

                if (dlls.Count == 0)
                {
                    log($"No {assemblyName}.dll under {binDir}; rendering framework-only.");
                    return null;
                }

                // Prefer a build whose architecture the (arch-native) host can load: an ARM64 surface can't
                // load an x64 assembly and vice versa (FileLoadException → custom controls don't resolve).
                var loadable = dlls.Where(HostArch.CanHostLoad).ToList();
                if (loadable.Count == 0)
                {
                    log($"No {HostArch.Platform} build of {assemblyName} found under {binDir}; build the project for " +
                        $"{HostArch.Platform} so custom controls resolve. Trying the newest build anyway.");
                }
                else
                {
                    dlls = loadable;
                }

                // Prefer an UNPACKAGED build. A packaged (MSIX) build emits AppxManifest.xml next to the
                // assembly and compiles in the Windows App SDK DeploymentManager auto-initializer, whose
                // module initializer calls DeploymentManager.Initialize() — that requires package identity
                // and throws "The process has no package identity" inside our unpackaged surface host, so
                // the app's generated XamlTypeInfo provider can't be instantiated and custom controls fail
                // to resolve. An unpackaged build (WindowsPackageType=None) has no such initializer and loads
                // cleanly. BB PJ8: but never at the cost of stale code — an unpackaged build only wins when it is about
                // as fresh as the newest build; otherwise the newest (packaged) one loads + a warning.
                var dll = ChooseBuild(dlls);
                var unpackaged = IsPackagedBuild(dll) ? null : dll;

                if (unpackaged == null)
                {
                    if (WarnedPackaged.TryAdd(dll, 0))
                    {
                        log($"The newest build of {assemblyName} is packaged (MSIX) ({dll}). The preview host " +
                            "loads it with the WinAppSDK deployment initializer disabled; if that fails it falls back " +
                            "to a sparse package identity (requires Windows Developer Mode).");
                    }
                }
                else if (dlls.Count > 1)
                {
                    log($"User assembly (preferred unpackaged build): {dll}");
                    return dll;
                }

                log($"User assembly: {dll}");
                return dll;
            }
            catch (Exception ex)
            {
                log("User DLL search failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// True when the project's newest-build choice (as made by <see cref="FindUserDll"/>) would be a
        /// packaged (MSIX) build (see <see cref="ChooseBuild"/>). That's exactly when opening one of its pages will need the surface's sparse identity,
        /// so the package uses it to decide whether to prewarm registration. Never throws.
        /// </summary>
        public static bool NeedsPackagedIdentity(string csprojPath)
        {
            try
            {
                if (Path.GetDirectoryName(csprojPath) == null)
                {
                    return false;
                }

                var assemblyName = AssemblyNameFor(csprojPath);
                var dlls = OutputDirs(csprojPath).Where(Directory.Exists)
                    .SelectMany(d => Directory.EnumerateFiles(d, assemblyName + ".dll", SearchOption.AllDirectories))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ToList();
                return dlls.Count > 0 && IsPackagedBuild(ChooseBuild(dlls));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>How much older than the newest build an unpackaged build may be and still be preferred.</summary>
        internal static readonly TimeSpan UnpackagedFreshness = TimeSpan.FromMinutes(5);

        /// <summary>From builds ordered newest first: the newest unpackaged build if it's within
        /// <see cref="UnpackagedFreshness"/> of the newest build, else the newest build.</summary>
        internal static string ChooseBuild(IReadOnlyList<string> newestFirst)
        {
            var newest = newestFirst[0];
            var unpackaged = newestFirst.FirstOrDefault(d => !IsPackagedBuild(d));
            return unpackaged != null &&
                File.GetLastWriteTimeUtc(newest) - File.GetLastWriteTimeUtc(unpackaged) <= UnpackagedFreshness
                ? unpackaged
                : newest;
        }

        /// <summary>
        /// A packaged (MSIX) build emits a generated <c>AppxManifest.xml</c> next to the output assembly.
        /// Presence of that file is a reliable, build-system-agnostic signal that the assembly was built
        /// packaged — and therefore that its module initializer will demand package identity. The preview
        /// host handles this by registering a sparse identity for its surface (see <c>SurfaceIdentity</c>);
        /// callers use this to decide whether that registration is needed for the chosen assembly.
        /// </summary>
        public static bool IsPackagedBuild(string dllPath)
        {
            try
            {
                var dir = Path.GetDirectoryName(dllPath);
                return dir != null && File.Exists(Path.Combine(dir, "AppxManifest.xml"));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Locates the owning project's <c>App.xaml</c> (the head app's resource root) so the surface
        /// can establish the app resource scope via <c>--user-appxaml</c>. Real app pages (e.g. the
        /// WinUI Gallery) reference resources declared in App.xaml's merged dictionaries
        /// (<c>{StaticResource GalleryTileGridStyle}</c>, implicit styles, theme dictionaries); without
        /// this the page renders unstyled or errors. Returns the <c>App.xaml</c> sitting next to the
        /// nearest <c>.csproj</c>, or null (a class library / app-less project renders framework-only).
        /// </summary>
        public static string? FindAppXaml(string? xamlPath, Action<string>? log = null)
        {
            log ??= _ => { };

            if (string.IsNullOrWhiteSpace(xamlPath))
            {
                return null;
            }

            var csproj = FindOwningCsproj(xamlPath!);
            if (csproj == null)
            {
                return null;
            }

            var projectDir = Path.GetDirectoryName(csproj)!;
            var appXaml = Path.Combine(projectDir, "App.xaml");

            if (File.Exists(appXaml))
            {
                log($"App.xaml: {appXaml}");
                return appXaml;
            }

            // BB-008: App.xaml moved into a subfolder (e.g. Application\App.xaml).
            var moved = FindApplicationDefinition(csproj);
            if (moved != null)
            {
                log($"App.xaml: {moved}");
                return moved;
            }

            log($"No App.xaml next to {Path.GetFileName(csproj)}; app resource scope skipped.");
            return null;
        }

        // ---- project layout (BB-008) -------------------------------------------------------
        //
        // A cheap, literal read of the project and its Directory.Build.props — no MSBuild evaluation. It covers
        // the common customizations: <AssemblyName>, <OutputPath>/<BaseOutputPath>, and the .NET 8 artifacts
        // layout (UseArtifactsOutput → <props dir>\artifacts\bin\<project>\…). Anything computed from other
        // properties falls back to the defaults.

        /// <summary>
        /// The output assembly name: the effective literal &lt;AssemblyName&gt; (see <see cref="EvaluateProperties"/>),
        /// else the project file name.
        /// </summary>
        internal static string AssemblyNameFor(string csproj)
        {
            var projectName = Path.GetFileNameWithoutExtension(csproj);
            var prop = EvaluateProperties(csproj, "AssemblyName")["AssemblyName"];
            var value = ExpandLiteral(prop.Definite ?? prop.Possible.FirstOrDefault(), csproj);
            return !string.IsNullOrWhiteSpace(value) && value!.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                ? value.Trim()
                : projectName;
        }

        /// <summary>Folders a build of <paramref name="csproj"/> may write its assembly to (existing or not).</summary>
        internal static List<string> OutputDirs(string csproj) => BuildDirs(csproj, "bin", "OutputPath", "BaseOutputPath");

        /// <summary>Folders holding the project's intermediate output (project.assets.json).</summary>
        internal static List<string> IntermediateDirs(string csproj) => BuildDirs(csproj, "obj", "BaseIntermediateOutputPath");

        private static List<string> BuildDirs(string csproj, string kind, params string[] pathProps)
        {
            var projectDir = Path.GetDirectoryName(csproj)!;
            var projectName = Path.GetFileNameWithoutExtension(csproj);
            var dirs = new List<string> { Path.Combine(projectDir, kind) };

            var text = SafeRead(csproj);
            // BB PJ2: OutputPath/BaseOutputPath often live in a Directory.Build.props, but only the EFFECTIVE value
            // counts — the csproj is evaluated after the props, so its own definition wins and a stale props folder
            // is never searched. A relative value is relative to the PROJECT; $(MSBuildThisFileDirectory) is the
            // defining file's. Values under conditions we can't evaluate stay as extra candidates.
            var props = EvaluateProperties(csproj, pathProps);
            foreach (var prop in pathProps)
            {
                var p = props[prop];
                foreach (var raw in (p.Definite != null ? new[] { p.Definite } : new string[0]).Concat(p.Possible))
                {
                    var value = ExpandLiteral(raw, csproj);
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        try { dirs.Add(Path.GetFullPath(Path.Combine(projectDir, value!.Trim()))); }
                        catch { }
                    }
                }
            }

            try
            {
                var dir = new DirectoryInfo(projectDir);
                for (int i = 0; dir != null && i < 6; i++, dir = dir.Parent)
                {
                    var artifacts = Path.Combine(dir.FullName, "artifacts", kind, projectName);
                    if (Directory.Exists(artifacts) ||
                        HasBoolProp(SafeRead(Path.Combine(dir.FullName, "Directory.Build.props")) ?? "", "UseArtifactsOutput") ||
                        (i == 0 && HasBoolProp(text ?? "", "UseArtifactsOutput")))
                    {
                        dirs.Add(artifacts);
                    }
                }
            }
            catch { }

            return dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>What a static read knows about one property after evaluation.</summary>
        internal sealed class PropertyValue
        {
            /// <summary>The last definition whose conditions all evaluated to true, or null.</summary>
            public string? Definite;

            /// <summary>Definitions after <see cref="Definite"/> whose conditions couldn't be evaluated (any may win).</summary>
            public readonly List<string> Possible = new List<string>();
        }

        private static readonly System.Text.RegularExpressions.Regex ThisFileDir = new System.Text.RegularExpressions.Regex(
            @"\$\(MSBuildThisFileDirectory(\.TrimEnd\(\s*'\\'\s*\))?\)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex FileAbove = new System.Text.RegularExpressions.Regex(
            @"^\s*\$\(\[MSBuild\]::GetPathOfFileAbove\(\s*'([^']+)'\s*,\s*'\$\(MSBuildThisFileDirectory\)\.\.[\\/]?'\s*\)\)\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// A cheap static evaluation of <paramref name="names"/> in MSBuild order: the nearest Directory.Build.props,
        /// the csproj, then the nearest Directory.Build.targets, following simple <c>&lt;Import&gt;</c>s (relative or
        /// <c>$(MSBuildThisFileDirectory)</c> paths and the <c>GetPathOfFileAbove(…, '$(MSBuildThisFileDirectory)../')</c>
        /// parent-props idiom) where they appear, and <c>&lt;Choose&gt;/&lt;When&gt;/&lt;Otherwise&gt;</c>. Of several
        /// definitions the last whose Condition applies wins. SDK imports, property functions and properties set by
        /// targets aren't evaluated.
        /// </summary>
        internal static Dictionary<string, PropertyValue> EvaluateProperties(string csproj, params string[] names)
        {
            var result = new Dictionary<string, PropertyValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in names)
            {
                result[n] = new PropertyValue();
            }

            try
            {
                var projectDir = Path.GetDirectoryName(Path.GetFullPath(csproj))!;
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var dbp = WinUISurface.Shared.ProjectFiles.FindUpwards(projectDir, "Directory.Build.props");
                if (dbp != null)
                {
                    EvaluateFile(dbp, true, result, visited, 0);
                }

                EvaluateFile(csproj, true, result, visited, 0);
                var dbt = WinUISurface.Shared.ProjectFiles.FindUpwards(projectDir, "Directory.Build.targets");
                if (dbt != null)
                {
                    EvaluateFile(dbt, true, result, visited, 0);
                }
            }
            catch { }

            return result;
        }

        private static void EvaluateFile(string file, bool? applies, Dictionary<string, PropertyValue> props, HashSet<string> visited, int depth)
        {
            if (depth > 16 || !visited.Add(Path.GetFullPath(file)))
            {
                return;
            }

            System.Xml.Linq.XDocument doc;
            try { doc = System.Xml.Linq.XDocument.Parse(SafeRead(file) ?? ""); }
            catch { return; }
            if (doc.Root != null)
            {
                var thisDir = Path.GetDirectoryName(Path.GetFullPath(file))!;
                EvaluateElements(doc.Root, thisDir, applies, props, visited, depth);
            }
        }

        private static void EvaluateElements(System.Xml.Linq.XElement parent, string thisDir, bool? applies,
            Dictionary<string, PropertyValue> props, HashSet<string> visited, int depth)
        {
            foreach (var el in parent.Elements())
            {
                switch (el.Name.LocalName)
                {
                    case "Import":
                    {
                        var cond = And(applies, EvaluateCondition((string?)el.Attribute("Condition"), "", null));
                        var imported = cond == false ? null : ResolveImport((string?)el.Attribute("Project"), thisDir);
                        if (imported != null)
                        {
                            EvaluateFile(imported, cond, props, visited, depth + 1);
                        }

                        break;
                    }
                    case "PropertyGroup":
                        foreach (var p in el.Elements())
                        {
                            if (!p.HasElements && props.TryGetValue(p.Name.LocalName, out var state))
                            {
                                var name = p.Name.LocalName;
                                var ok = And(applies, And(EvaluateCondition((string?)el.Attribute("Condition"), name, state.Definite),
                                                          EvaluateCondition((string?)p.Attribute("Condition"), name, state.Definite)));
                                if (ok == false)
                                {
                                    continue;
                                }

                                var value = ThisFileDir.Replace(p.Value.Trim(), m =>
                                    m.Groups[1].Success ? thisDir.TrimEnd('\\') : thisDir + Path.DirectorySeparatorChar);
                                value = System.Text.RegularExpressions.Regex.Replace(value,
                                    @"\$\(" + System.Text.RegularExpressions.Regex.Escape(name) + @"\)", (state.Definite ?? "").Replace("$", "$$"),
                                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                                if (ok == true)
                                {
                                    state.Definite = value;
                                    state.Possible.Clear();
                                }
                                else
                                {
                                    state.Possible.Add(value);
                                }
                            }
                        }

                        break;
                    case "Choose":
                    {
                        // BB PJ3: the first When whose Condition holds, else Otherwise.
                        bool? taken = false;
                        foreach (var branch in el.Elements())
                        {
                            bool? branchApplies;
                            if (branch.Name.LocalName == "When")
                            {
                                var c = EvaluateCondition((string?)branch.Attribute("Condition"), "", null);
                                branchApplies = And(Not(taken), c);
                                taken = taken == true || c == true ? true : taken == null || c == null ? (bool?)null : false;
                            }
                            else if (branch.Name.LocalName == "Otherwise")
                            {
                                branchApplies = Not(taken);
                            }
                            else
                            {
                                continue;
                            }

                            if (branchApplies != false)
                            {
                                EvaluateElements(branch, thisDir, And(applies, branchApplies), props, visited, depth);
                            }

                            if (taken == true)
                            {
                                break;
                            }
                        }

                        break;
                    }
                }
            }
        }

        private static string? ResolveImport(string? project, string thisDir)
        {
            if (string.IsNullOrWhiteSpace(project))
            {
                return null;
            }

            try
            {
                var above = FileAbove.Match(project);
                if (above.Success)
                {
                    var parent = Directory.GetParent(thisDir)?.FullName;
                    return parent == null ? null : WinUISurface.Shared.ProjectFiles.FindUpwards(parent, above.Groups[1].Value);
                }

                var path = ThisFileDir.Replace(project!.Trim(), m =>
                    m.Groups[1].Success ? thisDir.TrimEnd('\\') : thisDir + Path.DirectorySeparatorChar);
                if (path.IndexOf('$') >= 0 || path.IndexOf('*') >= 0 || path.IndexOf('?') >= 0)
                {
                    return null;
                }

                var full = Path.IsPathRooted(path) ? path : Path.Combine(thisDir, path);
                return File.Exists(full) ? Path.GetFullPath(full) : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool? Not(bool? a) => a == null ? (bool?)null : !a.Value;

        private static bool? And(bool? a, bool? b) => a == false || b == false ? false : a == null || b == null ? (bool?)null : true;

        private static readonly System.Text.RegularExpressions.Regex ConditionOr =
            new System.Text.RegularExpressions.Regex(@"\s+or\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex ConditionAnd =
            new System.Text.RegularExpressions.Regex(@"\s+and\s+", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex ConditionCompare =
            new System.Text.RegularExpressions.Regex(@"^\s*'([^']*)'\s*(==|!=)\s*'([^']*)'\s*$");

        /// <summary>
        /// A static evaluation of simple MSBuild conditions (<c>'a' == 'b'</c> / <c>!=</c> joined by and/or), with
        /// <c>$(Configuration)</c> as Debug and <c>$(<paramref name="name"/>)</c> as its value so far. Null when the
        /// condition uses anything else (other properties, functions, parentheses).
        /// </summary>
        internal static bool? EvaluateCondition(string? condition, string name, string? current)
        {
            if (string.IsNullOrWhiteSpace(condition))
            {
                return true;
            }

            var expanded = System.Text.RegularExpressions.Regex.Replace(condition!, @"\$\(Configuration\)", "Debug",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            expanded = System.Text.RegularExpressions.Regex.Replace(expanded,
                @"\$\(" + System.Text.RegularExpressions.Regex.Escape(name) + @"\)", (current ?? "").Replace("$", "$$"),
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (expanded.IndexOf("$(", StringComparison.Ordinal) >= 0 || expanded.IndexOf('(') >= 0)
            {
                return null;
            }

            bool? any = false;
            foreach (var orTerm in ConditionOr.Split(expanded))
            {
                bool? all = true;
                foreach (var term in ConditionAnd.Split(orTerm))
                {
                    var m = ConditionCompare.Match(term);
                    bool? r = m.Success
                        ? string.Equals(m.Groups[1].Value.Trim(), m.Groups[3].Value.Trim(), StringComparison.OrdinalIgnoreCase) == (m.Groups[2].Value == "==")
                        : (bool?)null;
                    all = And(all, r);
                }

                any = any == true || all == true ? true : any == null || all == null ? (bool?)null : false;
            }

            return any;
        }

        // Expands $(…) references from the props chain; null when something can't be resolved statically.
        private static string? ExpandLiteral(string? value, string csproj) =>
            string.IsNullOrWhiteSpace(value) ? null : WinUISurface.Shared.ProjectFiles.ExpandProperties(value!, csproj);

        // <ApplicationDefinition Include="Application\App.xaml" />, else a shallow scan for an <Application> root.
        private static string? FindApplicationDefinition(string csproj)
        {
            var projectDir = Path.GetDirectoryName(csproj)!;
            var text = SafeRead(csproj);
            if (text != null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(text,
                    @"<ApplicationDefinition\s[^>]*Include\s*=\s*""([^""$*]+)""",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    var p = Path.Combine(projectDir, m.Groups[1].Value.Trim());
                    if (File.Exists(p))
                    {
                        return Path.GetFullPath(p);
                    }
                }
            }

            try
            {
                return EnumerateXaml(projectDir, depth: 3)
                    .OrderBy(f => string.Equals(Path.GetFileName(f), "App.xaml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .FirstOrDefault(IsApplicationRoot);
            }
            catch
            {
                return null;
            }
        }

        private static IEnumerable<string> EnumerateXaml(string dir, int depth)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir, "*.xaml", SearchOption.TopDirectoryOnly).ToList(); }
            catch { yield break; }
            foreach (var f in files)
            {
                yield return f;
            }

            if (depth <= 0)
            {
                yield break;
            }

            IEnumerable<string> subdirs;
            try { subdirs = Directory.EnumerateDirectories(dir).ToList(); }
            catch { yield break; }
            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith(".", StringComparison.Ordinal) ||
                    name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("artifacts", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                foreach (var f in EnumerateXaml(sub, depth - 1))
                {
                    yield return f;
                }
            }
        }

        private static bool IsApplicationRoot(string xamlPath)
        {
            try
            {
                using var reader = System.Xml.XmlReader.Create(xamlPath, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit });
                return reader.MoveToContent() == System.Xml.XmlNodeType.Element && reader.LocalName == "Application";
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Decides whether a <c>.xaml</c> document belongs to a <b>WinUI 3</b> project, so the preview margin
        /// can skip WPF and UWP XAML (whose default namespace URI is identical to WinUI's, so they can't be
        /// told apart from the markup alone). Reads the owning <c>.csproj</c> (and, when inconclusive, nearby
        /// <c>Directory.Build.props</c>) for framework markers: <c>Microsoft.WindowsAppSDK</c> / <c>UseWinUI</c>
        /// mean WinUI 3; <c>UseWPF</c>/<c>PresentationFramework</c> mean WPF; <c>uap10.0</c>/
        /// <c>UniversalWindowsPlatform</c>/<c>TargetPlatformIdentifier=UAP</c> mean UWP. As a final tie-break the
        /// markup's <c>clr-namespace:</c> (WPF) vs <c>using:</c> (WinUI/UWP) mapping syntax is consulted. When
        /// nothing is conclusive it errs toward showing (returns true) so a genuine WinUI file is never hidden.
        /// Every failure path returns true for the same reason. Cheap and synchronous — safe on the UI thread.
        /// </summary>
        public static bool IsWinUiXaml(string? xamlPath, Action<string>? log = null) =>
            NonWinUiFramework(xamlPath, log) == null;

        private const string MauiXmlns = "http://schemas.microsoft.com/dotnet/2021/maui";

        /// <summary>
        /// "UWP", "WPF" or "MAUI" when <paramref name="xamlPath"/> belongs to that framework and must not be
        /// previewed; null when it is (or may be) WinUI 3. An explicit <c>UseWPF</c>/<c>UseMaui</c> wins over a
        /// WindowsAppSDK reference, which those apps often carry. See <see cref="IsWinUiXaml"/>.
        /// </summary>
        public static string? NonWinUiFramework(string? xamlPath, Action<string>? log = null)
        {
            log ??= _ => { };

            if (string.IsNullOrWhiteSpace(xamlPath))
            {
                return null; // can't inspect — don't suppress
            }

            try
            {
                // MAUI's default xmlns is unambiguous, whatever the owning project references.
                var markup = SafeRead(xamlPath!);
                if (markup != null && markup.IndexOf(MauiXmlns, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    log(".NET MAUI markup detected — WinUI previewer suppressed.");
                    return "MAUI";
                }

                var projects = FindOwningProjectFiles(xamlPath!);
                if (projects.Count > 0)
                {
                    var verdict = FrameworkKind.Unknown;
                    foreach (var project in projects)
                    {
                        verdict = Classify(SafeRead(project));
                        if (verdict != FrameworkKind.Unknown)
                        {
                            break;
                        }
                    }

                    if (verdict == FrameworkKind.WinUi) { log("WinUI 3 project detected — previewer enabled."); return null; }
                    if (verdict == FrameworkKind.Wpf) { log("WPF project detected — WinUI previewer suppressed."); return "WPF"; }
                    if (verdict == FrameworkKind.Uwp) { log("UWP project detected — WinUI previewer suppressed."); return "UWP"; }
                    if (verdict == FrameworkKind.Maui) { log(".NET MAUI project detected — WinUI previewer suppressed."); return "MAUI"; }

                    // Project was inconclusive (e.g. UseWinUI lives in a shared props file): scan up the tree.
                    var propsVerdict = ScanParentProps(Path.GetDirectoryName(projects[0]));
                    if (propsVerdict == FrameworkKind.WinUi) { log("WinUI 3 markers found in Directory.Build.props — previewer enabled."); return null; }
                    if (propsVerdict == FrameworkKind.Wpf) { log("WPF markers found in shared props — WinUI previewer suppressed."); return "WPF"; }
                    if (propsVerdict == FrameworkKind.Uwp) { log("UWP markers found in shared props — WinUI previewer suppressed."); return "UWP"; }
                    if (propsVerdict == FrameworkKind.Maui) { log(".NET MAUI markers found in shared props — WinUI previewer suppressed."); return "MAUI"; }
                }

                // No project verdict — fall back to a markup heuristic. WPF maps CLR namespaces with
                // "clr-namespace:"; WinUI/UWP use "using:". A "clr-namespace:" is therefore a strong WPF signal.
                if (markup != null && markup.IndexOf("clr-namespace:", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    log("Markup uses clr-namespace: (WPF) — WinUI previewer suppressed.");
                    return "WPF";
                }

                return null; // ambiguous — err toward showing so real WinUI is never hidden
            }
            catch (Exception ex)
            {
                log("WinUI detection failed (showing anyway): " + ex.Message);
                return null;
            }
        }

        /// <summary>The project files (.csproj, .vcxproj, .vbproj) in the nearest folder at or above the page that has any.</summary>
        private static List<string> FindOwningProjectFiles(string startPath)
        {
            var found = new List<string>();
            DirectoryInfo? dir;
            try
            {
                dir = File.Exists(startPath) ? new FileInfo(startPath).Directory : new DirectoryInfo(startPath);
            }
            catch
            {
                return found;
            }

            for (int i = 0; dir != null && i < 30; i++)
            {
                try
                {
                    foreach (var pattern in ProjectFilePatterns)
                    {
                        found.AddRange(Directory.EnumerateFiles(dir.FullName, pattern, SearchOption.TopDirectoryOnly));
                    }

                    if (found.Count > 0)
                    {
                        return found;
                    }
                }
                catch
                {
                    // ignore access errors, keep walking up
                }

                dir = dir.Parent;
            }

            return found;
        }

        /// <summary>True when the project file (or a parent Directory.Build.props) carries WinUI 3 markers.</summary>
        public static bool IsWinUiProject(string csprojPath)
        {
            try
            {
                return Classify(SafeRead(csprojPath)) == FrameworkKind.WinUi
                    || ScanParentProps(Path.GetDirectoryName(csprojPath)) == FrameworkKind.WinUi;
            }
            catch
            {
                return false;
            }
        }

        private enum FrameworkKind { Unknown, WinUi, Wpf, Uwp, Maui }

        private static FrameworkKind Classify(string? projectText)
        {
            if (string.IsNullOrEmpty(projectText))
            {
                return FrameworkKind.Unknown;
            }

            // Squash whitespace so "<UseWinUI> true </UseWinUI>" and attribute spacing match reliably.
            var t = projectText!;

            // .NET UWP (UseUwp) is explicit about using system XAML, even if the project also pulls in other packages.
            if (HasBoolProp(t, "UseUwp"))
            {
                return FrameworkKind.Uwp;
            }

            if (HasBoolProp(t, "UseWinUI"))
            {
                return FrameworkKind.WinUi;
            }

            // MAUI and WPF apps often reference the WindowsAppSDK package directly (MAUI's Windows head, or WPF
            // apps using notification/windowing APIs), so their explicit flags must win over the package below.
            if (HasBoolProp(t, "UseMaui"))
            {
                return FrameworkKind.Maui;
            }

            if (HasBoolProp(t, "UseWPF"))
            {
                return FrameworkKind.Wpf;
            }

            if (Has(t, "Microsoft.WindowsAppSDK") || Has(t, "Microsoft.WinUI"))
            {
                return FrameworkKind.WinUi;
            }

            if (Has(t, "PresentationFramework") || Has(t, "Microsoft.NET.Sdk.WindowsDesktop"))
            {
                return FrameworkKind.Wpf;
            }

            if (Has(t, "uap10.0") || Has(t, "UniversalWindowsPlatform") ||
                Has(t, "<TargetPlatformIdentifier>UAP") || Has(t, "Windows.Foundation.UniversalApiContract") ||
                HasBoolProp(t, "AppContainerApplication")) // C++/CX and C++/WinRT UWP (.vcxproj)
            {
                return FrameworkKind.Uwp;
            }

            return FrameworkKind.Unknown;
        }

        private static FrameworkKind ScanParentProps(string? startDir)
        {
            try
            {
                var dir = startDir == null ? null : new DirectoryInfo(startDir);
                for (int i = 0; dir != null && i < 6; i++)
                {
                    foreach (var name in new[] { "Directory.Build.props", "Directory.Packages.props" })
                    {
                        var p = Path.Combine(dir.FullName, name);
                        if (File.Exists(p))
                        {
                            var verdict = Classify(SafeRead(p));
                            if (verdict != FrameworkKind.Unknown)
                            {
                                return verdict;
                            }
                        }
                    }

                    dir = dir.Parent;
                }
            }
            catch
            {
                // ignore — inconclusive
            }

            return FrameworkKind.Unknown;
        }

        private static bool Has(string haystack, string needle) =>
            haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

        // Matches "<UseWinUI>true</UseWinUI>" tolerant of whitespace/casing, without a regex dependency.
        private static bool HasBoolProp(string text, string prop)
        {
            int i = 0;
            while (true)
            {
                int open = text.IndexOf("<" + prop, i, StringComparison.OrdinalIgnoreCase);
                if (open < 0)
                {
                    return false;
                }

                // "<UseMaui" must not match "<UseMauiEssentials" (a WinUI app using MAUI Essentials).
                int after = open + 1 + prop.Length;
                bool exactName = after < text.Length && (text[after] == '>' || char.IsWhiteSpace(text[after]));
                int close = text.IndexOf("</" + prop + ">", open, StringComparison.OrdinalIgnoreCase);
                if (exactName && close > open)
                {
                    var inner = text.Substring(open, close - open);
                    if (inner.IndexOf("true", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }

                i = open + prop.Length + 1;
            }
        }

        private static string? SafeRead(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch
            {
                return null;
            }
        }

        // BB-066: owners Visual Studio reported for open documents (linked pages, folders with several projects).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_knownOwners =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Records the project that owns <paramref name="xamlPath"/> (from Visual Studio). A null or non-.csproj
        /// owner forgets any earlier answer, so discovery falls back to walking up from the file.
        /// </summary>
        internal static void RememberOwner(string xamlPath, string? csproj)
        {
            string key;
            try { key = Path.GetFullPath(xamlPath); }
            catch { return; }

            if (!string.IsNullOrEmpty(csproj) && csproj!.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(csproj))
            {
                s_knownOwners[key] = csproj;
            }
            else
            {
                s_knownOwners.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// The project that owns <paramref name="startPath"/>: the one Visual Studio reported (see
        /// <see cref="RememberOwner"/>), the path itself when it is a <c>.csproj</c>, else the nearest project
        /// walking up from it. BB PJ7: the walk stops at the nearest folder with a project file of ANY kind, so a
        /// page in a C++/VB project yields null rather than an unrelated ancestor C# project's assembly.
        /// </summary>
        internal static string? FindOwningCsproj(string? startPath)
        {
            if (string.IsNullOrWhiteSpace(startPath))
            {
                return null;
            }

            DirectoryInfo? dir;
            try
            {
                var full = Path.GetFullPath(startPath!);
                if (s_knownOwners.TryGetValue(full, out var known) && File.Exists(known))
                {
                    return known;
                }

                // BB PJ10: a project path (solution prebuild) is its own owner, never a sibling in its folder.
                if (full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    return full;
                }

                dir = File.Exists(startPath) ? new FileInfo(startPath!).Directory : new DirectoryInfo(startPath!);
            }
            catch
            {
                return null;
            }

            for (int i = 0; dir != null && i < 30; i++)
            {
                try
                {
                    var found = ProjectFilePatterns
                        .SelectMany(p => Directory.EnumerateFiles(dir.FullName, p, SearchOption.TopDirectoryOnly))
                        .ToList();
                    if (found.Count > 0)
                    {
                        var csprojs = found.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToList();
                        return csprojs.Count > 0 ? PickCsproj(csprojs, dir.FullName) : null;
                    }
                }
                catch
                {
                    // ignore access errors, keep walking up
                }

                dir = dir.Parent;
            }

            return null;
        }

        private static readonly string[] ProjectFilePatterns = { "*.csproj", "*.vcxproj", "*.vbproj", "*.fsproj" };

        /// <summary>
        /// The nearest project file at or above <paramref name="startPath"/> when it is not a C# project (e.g. a
        /// C++/WinRT <c>.vcxproj</c>), else null. Used to explain why no user assembly is loaded.
        /// </summary>
        internal static string? NearestNonCsharpProject(string startPath)
        {
            if (FindOwningCsproj(startPath) != null)
            {
                return null;
            }

            var nearest = FindOwningProjectFiles(startPath);
            return nearest.FirstOrDefault(f => !f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// BB-066: picks among several <c>.csproj</c> files in one folder instead of the alphabetically first: a
        /// restored project (it has <c>obj\&lt;file&gt;.nuget.g.props</c>) beats a never-built one, then a project
        /// named after its folder, then the first by name.
        /// </summary>
        internal static string PickCsproj(IReadOnlyList<string> candidates, string dir)
        {
            if (candidates.Count == 1)
            {
                return candidates[0];
            }

            var folder = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return candidates
                .OrderByDescending(p => File.Exists(Path.Combine(dir, "obj", Path.GetFileName(p) + ".nuget.g.props")))
                .ThenByDescending(p => string.Equals(Path.GetFileNameWithoutExtension(p), folder, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                .First();
        }
    }
}

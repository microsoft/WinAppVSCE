#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Surface;

/// <summary>
/// Resolves a selected custom control's authoring <c>.xaml</c> source file relative to the previewed
/// document's enclosing project or solution. Returns <c>null</c> for built-in WinUI/system types,
/// code-only controls (including templated controls backed by <c>Themes/Generic.xaml</c>), and the
/// currently previewed document itself.
/// </summary>
internal static class CustomControlXamlLocator
{
    private const int MaxFilesScanned = 2000;
    private const int HeaderReadChars = 2048;
    private const int MaxCacheEntries = 256;

    private static readonly Regex XClassRegex = new(
        @"\bx:Class\s*=\s*(?:""([^""]+)""|'([^']+)')",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", ".vscode", "node_modules", "packages",
        "TestResults", "AppPackages", ".nuget", "BundleArtifacts",
    };

    private static readonly ConcurrentDictionary<(string Root, string TypeName), string?> Cache = new();

    /// <summary>
    /// Find the <c>.xaml</c> source file defining <paramref name="fullTypeName"/> (or falling back to
    /// <paramref name="shortTypeName"/>) within the project or solution enclosing
    /// <paramref name="documentPath"/>. Returns <c>null</c> when no distinct authoring file is found.
    /// </summary>
    public static string? Find(string? documentPath, string? fullTypeName, string? shortTypeName)
    {
        if (string.IsNullOrWhiteSpace(documentPath) ||
            string.IsNullOrWhiteSpace(fullTypeName) ||
            string.IsNullOrWhiteSpace(shortTypeName) ||
            IsBuiltInType(fullTypeName!))
        {
            return null;
        }

        string docFull;
        try
        {
            docFull = Path.GetFullPath(documentPath);
        }
        catch
        {
            return null;
        }

        var (projectDir, solutionDir) = FindSearchRoots(docFull);
        var searchRoot = solutionDir ?? projectDir;
        if (string.IsNullOrEmpty(searchRoot))
        {
            return null;
        }

        var cacheKey = (searchRoot!.ToUpperInvariant(), fullTypeName!);
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            if (cached == null)
            {
                return null;
            }
            if (File.Exists(cached))
            {
                return PathsEqual(cached, docFull) ? null : cached;
            }
            Cache.TryRemove(cacheKey, out _);
        }

        // Cache the canonical authoring .xaml for (searchRoot, fullTypeName) without excluding docFull;
        // self-document exclusion is applied on return so inspecting MyControl.xaml doesn't poison the
        // cache with null when the warm surface is later reused for MainPage.xaml.
        string? found = null;
        if (!string.IsNullOrEmpty(projectDir))
        {
            found = SearchDirectory(projectDir!, fullTypeName!, shortTypeName!);
        }

        if (found == null && !string.IsNullOrEmpty(solutionDir) && !PathsEqual(solutionDir!, projectDir))
        {
            found = SearchDirectory(solutionDir!, fullTypeName!, shortTypeName!, skipDir: projectDir);
        }

        if (Cache.Count >= MaxCacheEntries)
        {
            Cache.Clear();
        }
        Cache[cacheKey] = found;
        return PathsEqual(found, docFull) ? null : found;
    }

    internal static void ClearCache() => Cache.Clear();

    /// <summary>
    /// Defense-in-depth check on the VS side: verify <paramref name="candidatePath"/> is an existing,
    /// rooted <c>.xaml</c> file strictly contained within the project or solution enclosing
    /// <paramref name="currentDocumentPath"/>.
    /// </summary>
    public static bool IsSafeControlXamlPath(string? candidatePath, string? currentDocumentPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) ||
            string.IsNullOrWhiteSpace(currentDocumentPath) ||
            !Path.IsPathRooted(candidatePath) ||
            !candidatePath!.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string candFull;
        string docFull;
        try
        {
            candFull = Path.GetFullPath(candidatePath);
            docFull = Path.GetFullPath(currentDocumentPath);
        }
        catch
        {
            return false;
        }

        if (!File.Exists(candFull))
        {
            return false;
        }

        var (projectDir, solutionDir) = FindSearchRoots(docFull);
        var root = solutionDir ?? projectDir;
        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        string rootPrefix;
        try
        {
            rootPrefix = Path.GetFullPath(root!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
        }
        catch
        {
            return false;
        }

        return candFull.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsBuiltInType(string fullTypeName) =>
        fullTypeName.StartsWith("Microsoft.UI.Xaml.", StringComparison.Ordinal) ||
        fullTypeName.StartsWith("Windows.UI.Xaml.", StringComparison.Ordinal) ||
        fullTypeName.StartsWith("System.", StringComparison.Ordinal) ||
        fullTypeName.StartsWith("CommunityToolkit.", StringComparison.Ordinal) ||
        fullTypeName.StartsWith("WinRT.", StringComparison.Ordinal) ||
        fullTypeName.StartsWith("ABI.", StringComparison.Ordinal);

    internal static (string? ProjectDir, string? SolutionDir) FindSearchRoots(string documentFullPath)
    {
        string? dir = Path.GetDirectoryName(documentFullPath);
        string? projectDir = null;
        string? solutionDir = null;

        // Walk up to find the nearest project file, then up to 3 levels above it for a solution file.
        int levelsAboveProject = 0;
        for (int depth = 0; !string.IsNullOrEmpty(dir) && depth < 12; depth++)
        {
            if (projectDir == null && HasAnyFile(dir!, "*.csproj", "*.vcxproj"))
            {
                projectDir = dir;
            }

            if (HasAnyFile(dir!, "*.sln", "*.slnx"))
            {
                solutionDir = dir;
                break;
            }

            if (projectDir != null)
            {
                levelsAboveProject++;
                if (levelsAboveProject >= 3)
                {
                    break;
                }
            }

            dir = Path.GetDirectoryName(dir);
        }

        if (projectDir == null && solutionDir == null)
        {
            projectDir = Path.GetDirectoryName(documentFullPath);
        }

        return (projectDir, solutionDir);
    }

    private static string? SearchDirectory(string rootDir, string fullTypeName, string shortTypeName, string? skipDir = null)
    {
        string expectedFileName = shortTypeName + ".xaml";
        string suffix = "." + shortTypeName;
        string? nameFallback = null;
        int scanned = 0;

        var dirs = new Stack<string>();
        dirs.Push(rootDir);

        while (dirs.Count > 0 && scanned < MaxFilesScanned)
        {
            string current = dirs.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, "*.xaml");
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (++scanned > MaxFilesScanned)
                {
                    break;
                }

                string? xClass = ReadXClass(file);
                if (xClass != null && string.Equals(xClass, fullTypeName, StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }

                if (nameFallback == null &&
                    string.Equals(Path.GetFileName(file), expectedFileName, StringComparison.OrdinalIgnoreCase) &&
                    (xClass == null ||
                     string.Equals(xClass, shortTypeName, StringComparison.OrdinalIgnoreCase) ||
                     xClass.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                {
                    nameFallback = file;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (string.IsNullOrEmpty(name) || SkippedDirs.Contains(name) || PathsEqual(sub, skipDir))
                {
                    continue;
                }
                dirs.Push(sub);
            }
        }

        return nameFallback;
    }

    internal static string? ReadXClass(string xamlPath)
    {
        try
        {
            using var reader = new StreamReader(xamlPath);
            var buffer = new char[HeaderReadChars];
            int read = reader.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                return null;
            }

            var match = XClassRegex.Match(new string(buffer, 0, read));
            if (!match.Success)
            {
                return null;
            }

            string value = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasAnyFile(string dir, params string[] patterns)
    {
        foreach (var pattern in patterns)
        {
            try
            {
                using var e = Directory.EnumerateFiles(dir, pattern).GetEnumerator();
                if (e.MoveNext())
                {
                    return true;
                }
            }
            catch
            {
                // unreadable directory; ignore
            }
        }
        return false;
    }

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
        {
            return false;
        }
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }
}

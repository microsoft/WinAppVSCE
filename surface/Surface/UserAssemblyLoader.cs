using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace Surface;

/// <summary>
/// Loads assemblies from the user's build output without holding their files open.
/// <para>
/// <see cref="Assembly.LoadFrom(string)"/> maps the file for the life of the process, so while a preview is
/// open the project's own build fails to overwrite <c>bin\*.dll</c> (MSB3027/MSB3021). Loading an in-memory
/// copy leaves the files writable. Nothing in the host relies on <see cref="Assembly.Location"/>.
/// </para>
/// </summary>
internal static class UserAssemblyLoader
{
    public static Assembly Load(string path) => Load(path, File.ReadAllBytes(path));

    /// <summary>Loads <paramref name="image"/> (the bytes of <paramref name="path"/>, possibly patched).</summary>
    public static Assembly Load(string path, byte[] image)
    {
        // Default ALC refuses a second assembly with the same simple name, so reuse the one already loaded
        // (e.g. a closure library pulled in earlier as a dependency).
        var loaded = FindLoaded(AssemblyName.GetAssemblyName(path).Name);
        return loaded ?? LoadInto(AssemblyLoadContext.Default, path, image);
    }

    public static Assembly LoadPrimary(string path) => LoadPrimary(path, File.ReadAllBytes(path));

    /// <summary>
    /// SF2: loads the user's own (primary) assembly. Unlike <see cref="Load(string, byte[])"/>, a same-named
    /// assembly the host itself loaded from elsewhere (e.g. a user project named <c>Surface</c>) is never reused:
    /// that would expose the host's types instead of the user's. The user's copy then loads into its own context,
    /// which defers every dependency to the default context so WinUI/WinRT types stay shared.
    /// </summary>
    public static Assembly LoadPrimary(string path, byte[] image)
    {
        var name = AssemblyName.GetAssemblyName(path).Name;
        var loaded = FindLoaded(name);
        if (loaded == null)
        {
            return LoadInto(AssemblyLoadContext.Default, path, image);
        }

        if (!IsOtherFile(loaded, path))
        {
            return loaded;
        }

        return LoadInto(new PrimaryContext(name), path, image);
    }

    private static Assembly? FindLoaded(string? name) =>
        AssemblyLoadContext.Default.Assemblies.FirstOrDefault(a =>
            string.Equals(a.GetName().Name, name, StringComparison.OrdinalIgnoreCase));

    // Stream-loaded assemblies (how user assemblies load) have no Location; the host's always do.
    private static bool IsOtherFile(Assembly loaded, string path)
    {
        try
        {
            return !string.IsNullOrEmpty(loaded.Location)
                && !string.Equals(Path.GetFullPath(loaded.Location), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    private static Assembly LoadInto(AssemblyLoadContext context, string path, byte[] image)
    {
        try
        {
            using var symbols = ReadSymbols(Path.ChangeExtension(path, ".pdb"));
            try
            {
                return context.LoadFromStream(new MemoryStream(image), symbols);
            }
            catch (BadImageFormatException) when (symbols is not null)
            {
                // A half-written PDB (mid-build) — load without symbols rather than fail.
                return context.LoadFromStream(new MemoryStream(image));
            }
        }
        catch (BadImageFormatException)
        {
            // Mixed-mode (C++/CLI) images can only load from disk.
            return context == AssemblyLoadContext.Default ? Assembly.LoadFrom(path) : context.LoadFromAssemblyPath(Path.GetFullPath(path));
        }
    }

    /// <summary>Holds a user assembly whose name collides with a host assembly; dependencies come from the default context.</summary>
    private sealed class PrimaryContext : AssemblyLoadContext
    {
        public PrimaryContext(string? name) : base("WXP user assembly " + name)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }

    /// <summary>The PDB's bytes, or null when it's absent or unreadable (e.g. locked mid-build): symbols are optional.</summary>
    internal static MemoryStream? ReadSymbols(string pdb)
    {
        try
        {
            return File.Exists(pdb) ? new MemoryStream(File.ReadAllBytes(pdb)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using WinUISurface.Shared;

namespace WinUIXamlPreview.Protocol
{
    internal sealed class ThinHostResult
    {
        public bool Success { get; init; }
        public string? HostDir { get; init; }
        public string? ExePath => HostDir != null ? Path.Combine(HostDir, "Surface.exe") : null;
        public string? DesigntimePriPath => HostDir != null ? Path.Combine(HostDir, "Surface.designtime.pri") : null;
        public bool CacheHit { get; init; }
        public string? FallbackReason { get; init; }
        public long ElapsedMs { get; init; }

        public static ThinHostResult Ok(string hostDir, bool cacheHit, long elapsedMs) => new ThinHostResult
        {
            Success = true,
            HostDir = hostDir,
            CacheHit = cacheHit,
            ElapsedMs = elapsedMs,
        };

        public static ThinHostResult Fallback(string reason, long elapsedMs = 0) => new ThinHostResult
        {
            Success = false,
            FallbackReason = reason,
            ElapsedMs = elapsedMs,
        };
    }

    internal sealed class ResolvedPackage
    {
        public string Id { get; init; } = "";
        public string Version { get; init; } = "";
        public string RootDir { get; init; } = "";
    }

    internal sealed class ResolvedPriFile
    {
        public string PackageId { get; init; } = "";
        public string Version { get; init; } = "";
        public string RelativePath { get; init; } = "";
        public string FullPath { get; init; } = "";
    }

    internal sealed class ThinHostPlan
    {
        public string TargetVersion { get; init; } = "";
        public string Rid { get; init; } = "";
        public string EngineDir { get; init; } = "";
        public string EngineStamp { get; init; } = "";
        public IReadOnlyList<ResolvedPackage> Components { get; init; } = Array.Empty<ResolvedPackage>();
        public ResolvedPackage? WebView2 { get; init; }
        public IReadOnlyList<ResolvedPriFile> ThirdPartyPris { get; init; } = Array.Empty<ResolvedPriFile>();
        public IReadOnlyList<string> PackageFolders { get; init; } = Array.Empty<string>();
        /// <summary>Trusted NuGet caches (env/default/explicit overrides) eligible for locating SDK tools; excludes untrusted project.assets.json folders.</summary>
        public IReadOnlyList<string> TrustedToolFolders { get; init; } = Array.Empty<string>();
        public string? BuildToolsVersion { get; init; }
        public string CacheKey { get; init; } = "";
        public string CacheEntryDir { get; init; } = "";
    }

    internal sealed class ThinHostManifest
    {
        public int Format { get; set; } = 1;
        public string Key { get; set; } = "";
        public string WasdkVersion { get; set; } = "";
        public string EngineStamp { get; set; } = "";
        public string Rid { get; set; } = "";
        public string AssembledUtc { get; set; } = "";
        public int ComponentCount { get; set; }
        public int ThirdPartyPriCount { get; set; }
    }

    /// <summary>
    /// Assembles a self-contained, project-matched WinUI preview host directly from the user project's
    /// restored NuGet packages (hardlinks + generated SxS activation manifest via <c>mt.exe</c> + merged
    /// <c>resources.pri</c> via <c>makepri.exe</c>) with zero <c>dotnet build</c>.
    /// </summary>
    internal static class ThinHostAssembler
    {
        private const string ThinCacheSubdir = "thin-v1";
        private const int ManifestFormat = 1;
        private const int ToolTimeoutMs = 30_000;

        private static readonly string[] RequiredComponentIds =
        {
            "Microsoft.WindowsAppSDK.Foundation",
            "Microsoft.WindowsAppSDK.InteractiveExperiences",
            "Microsoft.WindowsAppSDK.WinUI",
        };

        private static readonly string[] OptionalComponentIds =
        {
            "Microsoft.WindowsAppSDK.DWrite",
        };

        private static readonly string[] EngineLinkFiles =
        {
            "Surface.dll",
            "Surface.runtimeconfig.json",
            "Microsoft.CodeAnalysis.dll",
            "Microsoft.CodeAnalysis.CSharp.dll",
            "WinRT.Runtime.dll",
            "Microsoft.Windows.SDK.NET.dll",
            "System.Numerics.Tensors.dll",
        };

        private static readonly string[] PrunedProjectionPrefixes =
        {
            "Microsoft.Windows.AI.",
        };

        private static readonly HashSet<string> PrunedProjectionFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft.Graphics.Imaging.Projection.dll",
            "Microsoft.ML.OnnxRuntime.dll",
        };

        private static readonly HashSet<string> SkippedProxyStubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "PushNotificationsLongRunningTask.ProxyStub.dll",
            "Microsoft.Windows.Widgets.dll",
        };

        private sealed class InFlightEntry
        {
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public Task<ThinHostResult> Task = null!;
            public int Waiters;
            public bool Completed;
        }

        private static readonly object InFlightGate = new object();
        private static readonly Dictionary<string, InFlightEntry> InFlight =
            new Dictionary<string, InFlightEntry>(StringComparer.OrdinalIgnoreCase);

        private const string DefaultAppManifest =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<assembly manifestVersion=\"1.0\" xmlns=\"urn:schemas-microsoft-com:asm.v1\">\r\n" +
            "  <assemblyIdentity version=\"1.0.0.0\" name=\"Surface.app\"/>\r\n" +
            "  <compatibility xmlns=\"urn:schemas-microsoft-com:compatibility.v1\">\r\n" +
            "    <application>\r\n" +
            "      <supportedOS Id=\"{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}\" />\r\n" +
            "    </application>\r\n" +
            "  </compatibility>\r\n" +
            "  <application xmlns=\"urn:schemas-microsoft-com:asm.v3\">\r\n" +
            "    <windowsSettings>\r\n" +
            "      <dpiAwareness xmlns=\"http://schemas.microsoft.com/SMI/2016/WindowsSettings\">PerMonitorV2</dpiAwareness>\r\n" +
            "    </windowsSettings>\r\n" +
            "  </application>\r\n" +
            "</assembly>\r\n";

        public static string DefaultThinCacheRoot => Path.Combine(MatchedHostResolver.CacheRoot, ThinCacheSubdir);

        /// <summary>
        /// Plans a thin-host assembly by inspecting the project's restored NuGet graph and local package folders.
        /// Never invokes <c>dotnet</c> and never hits the network.
        /// </summary>
        public static bool TryPlan(
            string csprojPath,
            string targetVersion,
            string engineDir,
            string engineStamp,
            string rid,
            out ThinHostPlan? plan,
            out string? fallbackReason,
            string? cacheRootOverride = null,
            IEnumerable<string>? extraPackageFolders = null)
        {
            plan = null;
            fallbackReason = null;

            if (string.IsNullOrWhiteSpace(csprojPath) || string.IsNullOrWhiteSpace(targetVersion))
            {
                fallbackReason = "missing project path or target WinAppSDK version";
                return false;
            }

            if (string.IsNullOrWhiteSpace(engineDir)
                || !File.Exists(Path.Combine(engineDir, "Surface.exe"))
                || !File.Exists(Path.Combine(engineDir, "Surface.dll")))
            {
                fallbackReason = $"bundled Surface engine incomplete at '{engineDir}'";
                return false;
            }

            var packageFolders = new List<string>();
            var trustedToolFolders = new List<string>();
            var resolvedCsproj = ProjectFiles.ResolveCsproj(csprojPath) ?? csprojPath;
            var projectDir = File.Exists(resolvedCsproj)
                ? (Path.GetDirectoryName(resolvedCsproj) ?? string.Empty)
                : resolvedCsproj;
            var assetsPath = string.IsNullOrEmpty(projectDir)
                ? null
                : ProjectFiles.FindAssetsFile(projectDir, File.Exists(resolvedCsproj) ? resolvedCsproj : null);
            var repoOrProjectRoot = ResolveRepoOrProjectRoot(projectDir);
            var componentVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var thirdPartyPris = new List<ResolvedPriFile>();
            string? webView2Version = null;
            string? buildToolsVersion = null;

            // Build TrustedToolFolders exclusively from explicit overrides + trusted global NuGet env/default
            // paths so untrusted project.assets.json entries can never supply SDK executables (mt.exe/makepri.exe).
            AddDefaultPackageFolders(trustedToolFolders, extraPackageFolders);

            // For package payload lookup (DLLs/PRIs), honor explicit overrides first, then sanitized external
            // local folders from project.assets.json (UNC paths and in-repo folders are rejected), then global defaults.
            AddDefaultPackageFolders(packageFolders, extraPackageFolders, includeDefaults: false);

            if (assetsPath != null && File.Exists(assetsPath))
            {
                try
                {
                    ReadProjectAssets(assetsPath, rid, repoOrProjectRoot, packageFolders, componentVersions, thirdPartyPris,
                        out webView2Version, out buildToolsVersion);
                }
                catch (Exception ex)
                {
                    fallbackReason = $"failed to read project.assets.json: {ex.Message}";
                    return false;
                }
            }

            AddDefaultPackageFolders(packageFolders, null, includeDefaults: true);
            if (packageFolders.Count == 0)
            {
                fallbackReason = "no NuGet package folders found";
                return false;
            }

            // Fill any missing component versions by walking the metapackage's .nuspec chain in the NuGet cache.
            if (!RequiredComponentIds.All(id => componentVersions.ContainsKey(id)))
            {
                ResolveFromNuspecChain(targetVersion, packageFolders, componentVersions, ref webView2Version);
            }

            var resolvedComponents = new List<ResolvedPackage>();
            foreach (var id in RequiredComponentIds)
            {
                if (!componentVersions.TryGetValue(id, out var ver) || string.IsNullOrWhiteSpace(ver))
                {
                    fallbackReason = $"WinAppSDK {targetVersion} component '{id}' is not in the restored NuGet graph (pre-1.8 monolithic SDK or project not restored)";
                    return false;
                }

                var pkgDir = FindPackageDir(packageFolders, id, ver);
                if (pkgDir == null)
                {
                    fallbackReason = $"restored package '{id}/{ver}' not found in local NuGet cache";
                    return false;
                }

                var nativeDir = Path.Combine(pkgDir, "runtimes-framework", rid, "native");
                var fragment = Path.Combine(pkgDir, "runtimes-framework", "package.appxfragment");
                if (!Directory.Exists(nativeDir) || !File.Exists(fragment))
                {
                    fallbackReason = $"package '{id}/{ver}' lacks modular self-contained layout (runtimes-framework\\{rid}\\native + package.appxfragment)";
                    return false;
                }

                resolvedComponents.Add(new ResolvedPackage { Id = id, Version = ver, RootDir = pkgDir });
            }

            foreach (var id in OptionalComponentIds)
            {
                if (componentVersions.TryGetValue(id, out var ver) && !string.IsNullOrWhiteSpace(ver))
                {
                    var pkgDir = FindPackageDir(packageFolders, id, ver);
                    if (pkgDir != null && Directory.Exists(Path.Combine(pkgDir, "runtimes-framework", rid, "native")))
                    {
                        resolvedComponents.Add(new ResolvedPackage { Id = id, Version = ver, RootDir = pkgDir });
                    }
                }
            }

            ResolvedPackage? webView2 = null;
            if (!string.IsNullOrWhiteSpace(webView2Version))
            {
                var wvDir = FindPackageDir(packageFolders, "Microsoft.Web.WebView2", webView2Version!);
                if (wvDir != null)
                {
                    webView2 = new ResolvedPackage { Id = "Microsoft.Web.WebView2", Version = webView2Version!, RootDir = wvDir };
                }
            }

            // Resolve absolute paths for third-party PRI files and drop any that escape their package root or aren't present on disk.
            var resolvedPris = new List<ResolvedPriFile>();
            foreach (var pri in thirdPartyPris)
            {
                var pkgDir = FindPackageDir(packageFolders, pri.PackageId, pri.Version);
                if (pkgDir == null) continue;
                var full = Path.Combine(pkgDir, pri.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (IsPathUnderRoot(full, pkgDir) && File.Exists(full))
                {
                    resolvedPris.Add(new ResolvedPriFile
                    {
                        PackageId = pri.PackageId,
                        Version = pri.Version,
                        RelativePath = pri.RelativePath,
                        FullPath = Path.GetFullPath(full),
                    });
                }
            }

            resolvedComponents.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id));
            resolvedPris.Sort((a, b) =>
            {
                var c = StringComparer.OrdinalIgnoreCase.Compare(a.PackageId, b.PackageId);
                if (c != 0) return c;
                c = StringComparer.OrdinalIgnoreCase.Compare(a.Version, b.Version);
                return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.RelativePath, b.RelativePath);
            });

            var key = ComputeCacheKey(targetVersion, engineStamp, rid, resolvedComponents, webView2, resolvedPris);
            var cacheRoot = cacheRootOverride ?? DefaultThinCacheRoot;
            var entryDir = Path.Combine(cacheRoot, "entries", key);

            plan = new ThinHostPlan
            {
                TargetVersion = targetVersion,
                Rid = rid,
                EngineDir = engineDir,
                EngineStamp = engineStamp,
                Components = resolvedComponents,
                WebView2 = webView2,
                ThirdPartyPris = resolvedPris,
                PackageFolders = packageFolders,
                TrustedToolFolders = trustedToolFolders,
                BuildToolsVersion = buildToolsVersion,
                CacheKey = key,
                CacheEntryDir = entryDir,
            };
            return true;
        }

        /// <summary>Fast O(1) cache validation — no 353-file SHA-256 hashing.</summary>
        public static bool IsCached(ThinHostPlan plan)
        {
            var dir = plan.CacheEntryDir;
            var manifestPath = Path.Combine(dir, HostPayload.ThinManifestName);
            if (!File.Exists(manifestPath))
            {
                return false;
            }

            foreach (var required in new[] { "Surface.exe", "Surface.dll", "Surface.pri", "Surface.designtime.pri", "Surface.wasdk.version", "Microsoft.WinUI.dll", "Microsoft.WindowsAppRuntime.dll" })
            {
                if (!File.Exists(Path.Combine(dir, required)))
                {
                    return false;
                }
            }

            try
            {
                var m = JsonSerializer.Deserialize<ThinHostManifest>(File.ReadAllText(manifestPath));
                return m != null
                    && m.Format == ManifestFormat
                    && string.Equals(m.Key, plan.CacheKey, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(m.EngineStamp, plan.EngineStamp, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(m.Rid, plan.Rid, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal const int DefaultMaxCacheEntries = 8;
        private static readonly TimeSpan StaleStagingAge = TimeSpan.FromHours(1);

        /// <summary>Best-effort timestamp update on a cache hit so LRU pruning keeps active entries.</summary>
        internal static void TouchCacheEntry(string? entryDir)
        {
            if (string.IsNullOrEmpty(entryDir)) return;
            try
            {
                var manifestPath = Path.Combine(entryDir!, HostPayload.ThinManifestName);
                if (File.Exists(manifestPath))
                {
                    File.SetLastWriteTimeUtc(manifestPath, DateTime.UtcNow);
                }
            }
            catch { }
        }

        private static Task<ThinHostResult> GetOrStartAssembly(
            ThinHostPlan plan,
            Action<string> log,
            string? appManifestPath,
            string? mtExeOverride,
            string? makePriExeOverride,
            int maxCacheEntries,
            CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
            {
                return Task.FromCanceled<ThinHostResult>(cancellation);
            }

            InFlightEntry entry;
            lock (InFlightGate)
            {
                if (InFlight.TryGetValue(plan.CacheKey, out var existing)
                    && !existing.Completed
                    && !existing.Cts.IsCancellationRequested)
                {
                    existing.Waiters++;
                    entry = existing;
                }
                else
                {
                    entry = new InFlightEntry { Waiters = 1 };
                    var sharedToken = entry.Cts.Token;
                    entry.Task = Task.Run(
                        () => AssembleCore(plan, log, appManifestPath, mtExeOverride, makePriExeOverride, maxCacheEntries, sharedToken),
                        sharedToken);
                    InFlight[plan.CacheKey] = entry;
                    var captured = entry;
                    _ = captured.Task.ContinueWith(
                        _ =>
                        {
                            lock (InFlightGate)
                            {
                                captured.Completed = true;
                                if (InFlight.TryGetValue(plan.CacheKey, out var current) && ReferenceEquals(current, captured))
                                {
                                    InFlight.Remove(plan.CacheKey);
                                }
                                try { captured.Cts.Dispose(); } catch { }
                            }
                        },
                        CancellationToken.None,
                        TaskContinuationOptions.ExecuteSynchronously,
                        TaskScheduler.Default);
                }
            }

            return AwaitWithCallerCancellationAsync(plan.CacheKey, entry, cancellation);
        }

        private static async Task<ThinHostResult> AwaitWithCallerCancellationAsync(
            string cacheKey,
            InFlightEntry entry,
            CancellationToken cancellation)
        {
            try
            {
                if (!cancellation.CanBeCanceled)
                {
                    return await entry.Task.ConfigureAwait(false);
                }

                var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellation.Register(() => tcs.TrySetResult(true)))
                {
                    var winner = await Task.WhenAny(entry.Task, tcs.Task).ConfigureAwait(false);
                    if (!ReferenceEquals(winner, entry.Task))
                    {
                        cancellation.ThrowIfCancellationRequested();
                    }
                }

                return await entry.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (InFlightGate)
                {
                    entry.Waiters--;
                    if (entry.Waiters <= 0 && !entry.Completed)
                    {
                        if (InFlight.TryGetValue(cacheKey, out var current) && ReferenceEquals(current, entry))
                        {
                            InFlight.Remove(cacheKey);
                        }
                        try { entry.Cts.Cancel(); } catch (ObjectDisposedException) { }
                    }
                }
            }
        }

        public static ThinHostResult EnsureAssembled(
            ThinHostPlan plan,
            Action<string>? log = null,
            string? appManifestPath = null,
            string? mtExeOverride = null,
            string? makePriExeOverride = null,
            CancellationToken cancellation = default,
            int maxCacheEntries = DefaultMaxCacheEntries)
        {
            log ??= _ => { };
            var sw = Stopwatch.StartNew();
            if (IsCached(plan))
            {
                TouchCacheEntry(plan.CacheEntryDir);
                log($"PERF thin.cache-hit ms={sw.ElapsedMilliseconds} ver={plan.TargetVersion} key={plan.CacheKey.Substring(0, 12)}");
                return ThinHostResult.Ok(plan.CacheEntryDir, cacheHit: true, sw.ElapsedMilliseconds);
            }

            return GetOrStartAssembly(plan, log, appManifestPath, mtExeOverride, makePriExeOverride, maxCacheEntries, cancellation)
                .GetAwaiter().GetResult();
        }

        public static Task<ThinHostResult> EnsureAssembledAsync(
            ThinHostPlan plan,
            Action<string>? log = null,
            string? appManifestPath = null,
            string? mtExeOverride = null,
            string? makePriExeOverride = null,
            CancellationToken cancellation = default,
            int maxCacheEntries = DefaultMaxCacheEntries)
        {
            log ??= _ => { };
            if (IsCached(plan))
            {
                TouchCacheEntry(plan.CacheEntryDir);
                log($"PERF thin.cache-hit ms=0 ver={plan.TargetVersion} key={plan.CacheKey.Substring(0, 12)}");
                return Task.FromResult(ThinHostResult.Ok(plan.CacheEntryDir, cacheHit: true, 0));
            }

            return GetOrStartAssembly(plan, log, appManifestPath, mtExeOverride, makePriExeOverride, maxCacheEntries, cancellation);
        }

        private static ThinHostResult AssembleCore(
            ThinHostPlan plan,
            Action<string> log,
            string? appManifestPath,
            string? mtExeOverride,
            string? makePriExeOverride,
            int maxCacheEntries,
            CancellationToken cancellation)
        {
            var totalSw = Stopwatch.StartNew();
            if (IsCached(plan))
            {
                TouchCacheEntry(plan.CacheEntryDir);
                return ThinHostResult.Ok(plan.CacheEntryDir, cacheHit: true, totalSw.ElapsedMilliseconds);
            }

            var mtExe = mtExeOverride ?? FindSdkTool("mt.exe", plan.TrustedToolFolders, plan.BuildToolsVersion, plan.Rid);
            var makePriExe = makePriExeOverride ?? FindSdkTool("makepri.exe", plan.TrustedToolFolders, plan.BuildToolsVersion, plan.Rid);
            if (mtExe == null || makePriExe == null)
            {
                var missing = mtExe == null && makePriExe == null ? "mt.exe and makepri.exe"
                    : mtExe == null ? "mt.exe" : "makepri.exe";
                return ThinHostResult.Fallback($"Windows SDK tool missing ({missing}); cannot assemble thin host", totalSw.ElapsedMilliseconds);
            }

            var entriesDir = Path.GetDirectoryName(plan.CacheEntryDir)!;
            var cacheRoot = Path.GetDirectoryName(entriesDir)!;
            var stagingDir = Path.Combine(cacheRoot, "staging", Guid.NewGuid().ToString("N"));
            var priWorkDir = Path.Combine(cacheRoot, "staging", "pri-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(entriesDir);
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(priWorkDir);

            try
            {
                var linkSw = Stopwatch.StartNew();
                int linkedCount = 0, copiedCount = 0;

                // 1. Copy Surface.exe (writable so mt.exe can embed the merged SxS manifest into #1).
                var exeDest = Path.Combine(stagingDir, "Surface.exe");
                HostPayload.CopyFile(Path.Combine(plan.EngineDir, "Surface.exe"), exeDest, cancellation);
                HostPayload.ClearReadOnly(exeDest);
                copiedCount++;

                // 2. Hardlink core engine binaries (omit Surface.deps.json so CoreCLR probes all assembled DLLs).
                foreach (var file in EngineLinkFiles)
                {
                    var src = Path.Combine(plan.EngineDir, file);
                    if (!File.Exists(src)) continue;
                    if (HostPayload.LinkOrCopyFile(src, Path.Combine(stagingDir, file), cancellation)) linkedCount++;
                    else copiedCount++;
                }

                // Stamp the target WASDK version so FrameServer reports Ready.wasdk accurately.
                File.WriteAllText(Path.Combine(stagingDir, "Surface.wasdk.version"), plan.TargetVersion, Encoding.ASCII);

                // 3. Hardlink WinAppSDK component native files, metadata winmds, and managed projections.
                var priInputs = new List<string>();
                var fragmentPaths = new List<string>();
                var preferredCulture = CultureInfo.CurrentUICulture.Name;

                foreach (var comp in plan.Components)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var nativeDir = Path.Combine(comp.RootDir, "runtimes-framework", plan.Rid, "native");
                    if (Directory.Exists(nativeDir))
                    {
                        foreach (var file in Directory.EnumerateFiles(nativeDir, "*", SearchOption.TopDirectoryOnly))
                        {
                            var ext = Path.GetExtension(file);
                            if (string.Equals(ext, ".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                            var name = Path.GetFileName(file);
                            if (HostPayload.LinkOrCopyFile(file, Path.Combine(stagingDir, name), cancellation)) linkedCount++;
                            else copiedCount++;
                            if (string.Equals(ext, ".pri", StringComparison.OrdinalIgnoreCase))
                            {
                                priInputs.Add(file);
                            }
                        }

                        LinkLocaleDir(nativeDir, stagingDir, "en-us", ref linkedCount, ref copiedCount, cancellation);
                        if (!string.IsNullOrEmpty(preferredCulture)
                            && !string.Equals(preferredCulture, "en-us", StringComparison.OrdinalIgnoreCase))
                        {
                            LinkLocaleDir(nativeDir, stagingDir, preferredCulture, ref linkedCount, ref copiedCount, cancellation);
                        }
                    }

                    foreach (var mdRel in new[] { "metadata", Path.Combine("metadata", "10.0.18362.0") })
                    {
                        var mdDir = Path.Combine(comp.RootDir, mdRel);
                        if (!Directory.Exists(mdDir)) continue;
                        foreach (var winmd in Directory.EnumerateFiles(mdDir, "*.winmd", SearchOption.TopDirectoryOnly))
                        {
                            if (HostPayload.LinkOrCopyFile(winmd, Path.Combine(stagingDir, Path.GetFileName(winmd)), cancellation)) linkedCount++;
                            else copiedCount++;
                        }
                    }

                    var bestLib = PickBestLibDir(Path.Combine(comp.RootDir, "lib"));
                    if (bestLib != null)
                    {
                        foreach (var dll in Directory.EnumerateFiles(bestLib, "*.dll", SearchOption.TopDirectoryOnly))
                        {
                            var name = Path.GetFileName(dll);
                            if (ShouldPruneProjection(name)) continue;
                            if (HostPayload.LinkOrCopyFile(dll, Path.Combine(stagingDir, name), cancellation)) linkedCount++;
                            else copiedCount++;
                        }
                    }

                    var frag = Path.Combine(comp.RootDir, "runtimes-framework", "package.appxfragment");
                    if (File.Exists(frag))
                    {
                        fragmentPaths.Add(frag);
                    }
                }

                // 4. WebView2 native + projection files (referenced by WinUI).
                if (plan.WebView2 != null)
                {
                    var wvRoot = plan.WebView2.RootDir;
                    var wvLoader = Path.Combine(wvRoot, "runtimes", plan.Rid, "native", "WebView2Loader.dll");
                    if (File.Exists(wvLoader))
                    {
                        if (HostPayload.LinkOrCopyFile(wvLoader, Path.Combine(stagingDir, "WebView2Loader.dll"), cancellation)) linkedCount++;
                        else copiedCount++;
                    }
                    var wvCore = Path.Combine(wvRoot, "runtimes", plan.Rid, "native_uap", "Microsoft.Web.WebView2.Core.dll");
                    if (File.Exists(wvCore))
                    {
                        if (HostPayload.LinkOrCopyFile(wvCore, Path.Combine(stagingDir, "Microsoft.Web.WebView2.Core.dll"), cancellation)) linkedCount++;
                        else copiedCount++;
                    }
                    var wvProj = FindWebView2Projection(wvRoot);
                    if (wvProj != null)
                    {
                        if (HostPayload.LinkOrCopyFile(wvProj, Path.Combine(stagingDir, Path.GetFileName(wvProj)), cancellation)) linkedCount++;
                        else copiedCount++;
                    }
                }

                foreach (var pri in plan.ThirdPartyPris)
                {
                    priInputs.Add(pri.FullPath);
                }

                linkSw.Stop();

                // 5. Run mt.exe (SxS manifest merge + embed into Surface.exe;#1) and makepri.exe (merged PRI) in parallel.
                long mtMs = 0, priMs = 0;
                var mtTask = Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();
                    var wasdkManifestXml = GenerateWinAppSdkManifest(fragmentPaths);
                    var wasdkManifestFile = Path.Combine(priWorkDir, "WindowsAppSDK.manifest");
                    var baseManifestFile = Path.Combine(priWorkDir, "app.manifest");
                    var mergedManifestFile = Path.Combine(priWorkDir, "Surface.merged.manifest");
                    File.WriteAllText(wasdkManifestFile, wasdkManifestXml, new UTF8Encoding(false));
                    if (!string.IsNullOrEmpty(appManifestPath) && File.Exists(appManifestPath))
                    {
                        File.Copy(appManifestPath, baseManifestFile, overwrite: true);
                    }
                    else
                    {
                        File.WriteAllText(baseManifestFile, DefaultAppManifest, new UTF8Encoding(false));
                    }

                    var mergeArgs = $"-nologo -manifest \"{baseManifestFile}\" \"{wasdkManifestFile}\" \"-out:{mergedManifestFile}\"";
                    var (rc1, out1) = RunTool(mtExe, mergeArgs, priWorkDir, cancellation);
                    if (rc1 != 0)
                    {
                        throw new InvalidOperationException($"mt.exe manifest merge failed (exit {rc1}): {out1}");
                    }

                    var embedArgs = $"-nologo -manifest \"{mergedManifestFile}\" \"-outputresource:{exeDest};#1\"";
                    var (rc2, out2) = RunTool(mtExe, embedArgs, priWorkDir, cancellation);
                    if (rc2 != 0)
                    {
                        throw new InvalidOperationException($"mt.exe manifest embed failed (exit {rc2}): {out2}");
                    }

                    sw.Stop();
                    mtMs = sw.ElapsedMilliseconds;
                }, cancellation);

                var priTask = Task.Run(() =>
                {
                    var sw = Stopwatch.StartNew();
                    var distinctPris = priInputs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var resFilesPath = Path.Combine(priWorkDir, "pri.resfiles");
                    File.WriteAllLines(resFilesPath, distinctPris, new UTF8Encoding(false));
                    var priConfigPath = Path.Combine(priWorkDir, "priconfig.xml");
                    File.WriteAllText(priConfigPath, BuildPriConfigXml(), new UTF8Encoding(false));
                    var outPri = Path.Combine(stagingDir, "Surface.pri");
                    var priArgs = $"new /pr \"{priWorkDir}\" /cf \"{priConfigPath}\" /in Surface /of \"{outPri}\" /o";
                    var (rc, output) = RunTool(makePriExe, priArgs, priWorkDir, cancellation);
                    if (rc != 0 || !File.Exists(outPri))
                    {
                        throw new InvalidOperationException($"makepri.exe failed (exit {rc}): {output}");
                    }

                    // Surface.designtime.pri is identical to Surface.pri; StageUserPri deletes target before copying.
                    HostPayload.LinkOrCopyFile(outPri, Path.Combine(stagingDir, "Surface.designtime.pri"), cancellation);
                    sw.Stop();
                    priMs = sw.ElapsedMilliseconds;
                }, cancellation);

                Task.WhenAll(mtTask, priTask).GetAwaiter().GetResult();

                // 6. Seal with lightweight .thin.json and atomically publish into cache.
                var manifest = new ThinHostManifest
                {
                    Format = ManifestFormat,
                    Key = plan.CacheKey,
                    WasdkVersion = plan.TargetVersion,
                    EngineStamp = plan.EngineStamp,
                    Rid = plan.Rid,
                    AssembledUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    ComponentCount = plan.Components.Count,
                    ThirdPartyPriCount = plan.ThirdPartyPris.Count,
                };
                File.WriteAllText(
                    Path.Combine(stagingDir, HostPayload.ThinManifestName),
                    JsonSerializer.Serialize(manifest),
                    new UTF8Encoding(false));

                PublishAtomically(stagingDir, plan.CacheEntryDir, log);
                PruneCache(entriesDir, Path.Combine(cacheRoot, "staging"), plan.CacheKey, maxCacheEntries, log);
                totalSw.Stop();
                log($"PERF thin.assemble ms={totalSw.ElapsedMilliseconds} link={linkSw.ElapsedMilliseconds} mt={mtMs} pri={priMs} files={linkedCount + copiedCount} linked={linkedCount} copied={copiedCount} pris={priInputs.Count} ver={plan.TargetVersion}");
                return ThinHostResult.Ok(plan.CacheEntryDir, cacheHit: false, totalSw.ElapsedMilliseconds);
            }
            catch (OperationCanceledException)
            {
                return ThinHostResult.Fallback("thin-host assembly cancelled", totalSw.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                var baseEx = ex is AggregateException agg && agg.InnerExceptions.Count == 1 ? agg.InnerException! : ex;
                log($"ThinHost: assembly failed for WinAppSDK {plan.TargetVersion}: {baseEx.Message}");
                return ThinHostResult.Fallback(baseEx.Message, totalSw.ElapsedMilliseconds);
            }
            finally
            {
                TryDeleteDir(stagingDir);
                TryDeleteDir(priWorkDir);
            }
        }

        /// <summary>
        /// Generates the WinRT SxS activation manifest XML from component <c>package.appxfragment</c> files,
        /// mirroring <c>Microsoft.WindowsAppSDK.SelfContained.targets</c>.
        /// </summary>
        internal static string GenerateWinAppSdkManifest(IEnumerable<string> fragmentPaths)
        {
            XNamespace appxNs = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
            XNamespace asmNs = "urn:schemas-microsoft-com:asm.v1";
            XNamespace winrtNs = "urn:schemas-microsoft-com:winrt.v1";

            var root = new XElement(asmNs + "assembly", new XAttribute("manifestVersion", "1.0"));

            foreach (var fragPath in fragmentPaths)
            {
                if (!File.Exists(fragPath)) continue;
                var doc = XDocument.Load(fragPath);
                foreach (var srv in doc.Descendants(appxNs + "InProcessServer"))
                {
                    var dllPath = srv.Element(appxNs + "Path")?.Value?.Trim();
                    if (string.IsNullOrEmpty(dllPath)) continue;

                    var fileEl = new XElement(asmNs + "file", new XAttribute("name", dllPath!));
                    foreach (var cls in srv.Elements(appxNs + "ActivatableClass"))
                    {
                        var acid = (string?)cls.Attribute("ActivatableClassId");
                        if (string.IsNullOrEmpty(acid)) continue;
                        var tm = (string?)cls.Attribute("ThreadingModel");
                        if (string.IsNullOrEmpty(tm)) tm = "both";
                        fileEl.Add(new XElement(
                            winrtNs + "activatableClass",
                            new XAttribute("name", acid!),
                            new XAttribute("threadingModel", tm!)));
                    }
                    if (fileEl.HasElements)
                    {
                        root.Add(fileEl);
                    }
                }

                foreach (var ps in doc.Descendants(appxNs + "ProxyStub"))
                {
                    var dllPath = ps.Element(appxNs + "Path")?.Value?.Trim();
                    var clsid = (string?)ps.Attribute("ClassId");
                    if (string.IsNullOrEmpty(dllPath) || string.IsNullOrEmpty(clsid)) continue;
                    if (SkippedProxyStubs.Contains(dllPath!)) continue;

                    var bracedClsid = clsid!.StartsWith("{", StringComparison.Ordinal) ? clsid : "{" + clsid + "}";
                    var fileEl = new XElement(asmNs + "file", new XAttribute("name", dllPath!));
                    fileEl.Add(new XElement(
                        asmNs + "comClass",
                        new XAttribute("clsid", bracedClsid),
                        new XAttribute("threadingModel", "Both")));
                    foreach (var iface in ps.Elements(appxNs + "Interface"))
                    {
                        var iid = (string?)iface.Attribute("InterfaceId");
                        var iname = (string?)iface.Attribute("Name");
                        if (string.IsNullOrEmpty(iid) || string.IsNullOrEmpty(iname)) continue;
                        var bracedIid = iid!.StartsWith("{", StringComparison.Ordinal) ? iid : "{" + iid + "}";
                        fileEl.Add(new XElement(
                            asmNs + "comInterfaceProxyStub",
                            new XAttribute("name", iname!),
                            new XAttribute("iid", bracedIid),
                            new XAttribute("proxyStubClsid32", bracedClsid)));
                    }
                    root.Add(fileEl);
                }
            }

            var outDoc = new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root);
            return outDoc.Declaration + Environment.NewLine + outDoc.Root!.ToString();
        }

        internal static string BuildPriConfigXml() =>
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<resources targetOsVersion=\"10.0.0\" majorVersion=\"1\">\r\n" +
            "  <index root=\"\\\" startIndexAt=\"pri.resfiles\">\r\n" +
            "    <default>\r\n" +
            "      <qualifier name=\"Language\" value=\"en-US\" />\r\n" +
            "      <qualifier name=\"Contrast\" value=\"standard\" />\r\n" +
            "      <qualifier name=\"Scale\" value=\"200\" />\r\n" +
            "      <qualifier name=\"HomeRegion\" value=\"001\" />\r\n" +
            "      <qualifier name=\"TargetSize\" value=\"256\" />\r\n" +
            "      <qualifier name=\"LayoutDirection\" value=\"LTR\" />\r\n" +
            "      <qualifier name=\"DXFeatureLevel\" value=\"DX9\" />\r\n" +
            "      <qualifier name=\"Configuration\" value=\"\" />\r\n" +
            "      <qualifier name=\"AlternateForm\" value=\"\" />\r\n" +
            "      <qualifier name=\"Platform\" value=\"UAP\" />\r\n" +
            "    </default>\r\n" +
            "    <indexer-config type=\"PRI\" />\r\n" +
            "    <indexer-config type=\"RESFILES\" qualifierDelimiter=\".\" />\r\n" +
            "  </index>\r\n" +
            "</resources>\r\n";

        internal static string? FindSdkTool(
            string toolName,
            IEnumerable<string> trustedPackageFolders,
            string? preferredBuildToolsVersion,
            string rid)
        {
            var archOrder = string.Equals(rid, "win-arm64", StringComparison.OrdinalIgnoreCase)
                ? new[] { "arm64", "x64" }
                : new[] { "x64", "arm64" };

            // 1. Installed Windows Kits 10 (OS-trusted SDK installation).
            var kitsBin = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Windows Kits", "10", "bin");
            if (Directory.Exists(kitsBin))
            {
                try
                {
                    foreach (var verDir in Directory.EnumerateDirectories(kitsBin, "10.*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        foreach (var arch in archOrder)
                        {
                            var candidate = Path.Combine(verDir, arch, toolName);
                            if (File.Exists(candidate)) return candidate;
                        }
                    }
                }
                catch { }
            }

            // 2. Project's resolved Microsoft.Windows.SDK.BuildTools in trusted global NuGet folders only.
            if (!string.IsNullOrWhiteSpace(preferredBuildToolsVersion))
            {
                var dir = FindPackageDir(trustedPackageFolders, "Microsoft.Windows.SDK.BuildTools", preferredBuildToolsVersion!);
                var hit = dir != null ? SearchBuildToolsBin(dir, toolName, archOrder) : null;
                if (hit != null) return hit;
            }

            // 3. Any Microsoft.Windows.SDK.BuildTools version in trusted global NuGet folders (newest first).
            foreach (var folder in trustedPackageFolders)
            {
                var btRoot = Path.Combine(folder, "microsoft.windows.sdk.buildtools");
                if (!Directory.Exists(btRoot)) continue;
                try
                {
                    foreach (var verDir in Directory.EnumerateDirectories(btRoot).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        var hit = SearchBuildToolsBin(verDir, toolName, archOrder);
                        if (hit != null) return hit;
                    }
                }
                catch { }
            }

            return null;
        }

        private static string? SearchBuildToolsBin(string packageRoot, string toolName, string[] archOrder)
        {
            var binDir = Path.Combine(packageRoot, "bin");
            if (!Directory.Exists(binDir)) return null;
            try
            {
                foreach (var verDir in Directory.EnumerateDirectories(binDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var arch in archOrder)
                    {
                        var candidate = Path.Combine(verDir, arch, toolName);
                        if (File.Exists(candidate)) return candidate;
                    }
                }
            }
            catch { }
            return null;
        }

        private static void ReadProjectAssets(
            string assetsPath,
            string rid,
            string? repoOrProjectRoot,
            List<string> packageFolders,
            Dictionary<string, string> componentVersions,
            List<ResolvedPriFile> thirdPartyPris,
            out string? webView2Version,
            out string? buildToolsVersion)
        {
            webView2Version = null;
            buildToolsVersion = null;

            using var doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            var root = doc.RootElement;

            if (root.TryGetProperty("packageFolders", out var foldersEl) && foldersEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in foldersEl.EnumerateObject())
                {
                    var folder = prop.Name.Trim().TrimEnd('\\', '/');
                    if (IsAllowedAssetsPackageFolder(folder, repoOrProjectRoot)
                        && Directory.Exists(folder)
                        && !packageFolders.Contains(folder, StringComparer.OrdinalIgnoreCase))
                    {
                        packageFolders.Add(folder);
                    }
                }
            }

            if (!root.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var lib in libs.EnumerateObject())
            {
                if (!lib.Value.TryGetProperty("type", out var typeEl) || typeEl.GetString() != "package")
                {
                    continue;
                }

                var slash = lib.Name.IndexOf('/');
                if (slash <= 0 || slash >= lib.Name.Length - 1) continue;
                var id = lib.Name.Substring(0, slash);
                var ver = lib.Name.Substring(slash + 1);
                if (!IsSafePackageSegment(id) || !IsSafePackageSegment(ver)) continue;

                if (id.StartsWith("Microsoft.WindowsAppSDK.", StringComparison.OrdinalIgnoreCase))
                {
                    componentVersions[id] = ver;
                    continue;
                }

                if (string.Equals(id, "Microsoft.Web.WebView2", StringComparison.OrdinalIgnoreCase))
                {
                    webView2Version = ver;
                    continue;
                }

                if (string.Equals(id, "Microsoft.Windows.SDK.BuildTools", StringComparison.OrdinalIgnoreCase))
                {
                    buildToolsVersion = ver;
                    continue;
                }

                if (string.Equals(id, "Microsoft.WindowsAppSDK", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Third-party PRI-bearing packages: select at most one TFM under lib/ plus any native rid PRIs.
                if (lib.Value.TryGetProperty("files", out var filesEl) && filesEl.ValueKind == JsonValueKind.Array)
                {
                    var libPris = new List<string>();
                    var otherPris = new List<string>();
                    foreach (var f in filesEl.EnumerateArray())
                    {
                        var rel = f.GetString();
                        if (string.IsNullOrEmpty(rel) || !rel!.EndsWith(".pri", StringComparison.OrdinalIgnoreCase)) continue;
                        if (rel.StartsWith("lib/", StringComparison.OrdinalIgnoreCase))
                        {
                            libPris.Add(rel);
                        }
                        else if (rel.StartsWith($"runtimes/{rid}/native/", StringComparison.OrdinalIgnoreCase))
                        {
                            otherPris.Add(rel);
                        }
                    }

                    if (libPris.Count > 0)
                    {
                        var chosenTfm = PickBestTfmFromRelPaths(libPris);
                        foreach (var rel in libPris)
                        {
                            if (chosenTfm == null || rel.StartsWith("lib/" + chosenTfm + "/", StringComparison.OrdinalIgnoreCase))
                            {
                                thirdPartyPris.Add(new ResolvedPriFile { PackageId = id, Version = ver, RelativePath = rel });
                            }
                        }
                    }
                    foreach (var rel in otherPris)
                    {
                        thirdPartyPris.Add(new ResolvedPriFile { PackageId = id, Version = ver, RelativePath = rel });
                    }
                }
            }
        }

        private static void ResolveFromNuspecChain(
            string targetVersion,
            IReadOnlyList<string> packageFolders,
            Dictionary<string, string> componentVersions,
            ref string? webView2Version)
        {
            var queue = new Queue<(string id, string version)>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            queue.Enqueue(("Microsoft.WindowsAppSDK", targetVersion));

            while (queue.Count > 0)
            {
                var (id, ver) = queue.Dequeue();
                if (!visited.Add(id + "/" + ver)) continue;

                var pkgDir = FindPackageDir(packageFolders, id, ver);
                if (pkgDir == null) continue;

                var nuspec = Path.Combine(pkgDir, id.ToLowerInvariant() + ".nuspec");
                if (!File.Exists(nuspec)) continue;

                try
                {
                    var doc = XDocument.Load(nuspec);
                    foreach (var dep in doc.Descendants().Where(e => e.Name.LocalName == "dependency"))
                    {
                        var depId = (string?)dep.Attribute("id");
                        var rawVer = (string?)dep.Attribute("version");
                        if (string.IsNullOrWhiteSpace(depId) || string.IsNullOrWhiteSpace(rawVer)) continue;
                        var depVer = NormalizeNuspecVersion(rawVer!);
                        if (string.IsNullOrEmpty(depVer)) continue;

                        if (depId!.StartsWith("Microsoft.WindowsAppSDK.", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!componentVersions.ContainsKey(depId))
                            {
                                componentVersions[depId] = depVer;
                            }
                            if (RequiredComponentIds.Contains(depId, StringComparer.OrdinalIgnoreCase)
                                || OptionalComponentIds.Contains(depId, StringComparer.OrdinalIgnoreCase))
                            {
                                queue.Enqueue((depId, depVer));
                            }
                        }
                        else if (string.Equals(depId, "Microsoft.Web.WebView2", StringComparison.OrdinalIgnoreCase)
                            && string.IsNullOrEmpty(webView2Version))
                        {
                            webView2Version = depVer;
                        }
                    }
                }
                catch { }
            }
        }

        internal static string NormalizeNuspecVersion(string raw)
        {
            var s = raw.Trim();
            if (s.StartsWith("[", StringComparison.Ordinal) || s.StartsWith("(", StringComparison.Ordinal))
            {
                s = s.Substring(1);
            }
            var comma = s.IndexOf(',');
            if (comma >= 0)
            {
                s = s.Substring(0, comma);
            }
            return s.TrimEnd(']', ')', ' ');
        }

        private static void AddDefaultPackageFolders(List<string> packageFolders, IEnumerable<string>? extra, bool includeDefaults = true)
        {
            void Add(string? dir)
            {
                if (string.IsNullOrWhiteSpace(dir)) return;
                var trimmed = dir!.Trim().TrimEnd('\\', '/');
                if (Directory.Exists(trimmed) && !packageFolders.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    packageFolders.Add(trimmed);
                }
            }

            if (extra != null)
            {
                foreach (var dir in extra) Add(dir);
            }

            if (!includeDefaults)
            {
                return;
            }

            Add(Environment.GetEnvironmentVariable("NUGET_PACKAGES"));
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile))
            {
                Add(Path.Combine(profile, ".nuget", "packages"));
            }
        }

        internal static bool IsSafePackageSegment(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment) || segment == "." || segment == "..")
            {
                return false;
            }
            foreach (var ch in segment)
            {
                if (ch < 0x20 || ch == '/' || ch == '\\' || ch == ':' || ch == '*' || ch == '?' || ch == '"' || ch == '<' || ch == '>' || ch == '|')
                {
                    return false;
                }
            }
            return true;
        }

        internal static bool IsPathUnderRoot(string candidatePath, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(rootDir))
            {
                return false;
            }
            try
            {
                var fullCandidate = Path.GetFullPath(candidatePath);
                var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                return fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static string? ResolveRepoOrProjectRoot(string? projectDir)
        {
            if (string.IsNullOrWhiteSpace(projectDir))
            {
                return null;
            }
            string fullProj;
            try { fullProj = Path.GetFullPath(projectDir); }
            catch { return null; }

            var dir = fullProj;
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
            {
                try
                {
                    if (Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"))
                        || Directory.EnumerateFiles(dir, "*.sln").Any()
                        || Directory.EnumerateFiles(dir, "*.slnx").Any())
                    {
                        return dir;
                    }
                }
                catch { }
                dir = Path.GetDirectoryName(dir) ?? string.Empty;
            }
            return fullProj;
        }

        internal static bool IsAllowedAssetsPackageFolder(string folder, string? repoOrProjectRoot)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                return false;
            }
            // Reject UNC paths (\\server\share) and relative paths.
            if (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)
                || !Path.IsPathRooted(folder))
            {
                return false;
            }
            try
            {
                var full = Path.GetFullPath(folder);
                if (full.StartsWith(@"\\", StringComparison.Ordinal))
                {
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(repoOrProjectRoot))
                {
                    var fullRoot = Path.GetFullPath(repoOrProjectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    var fullClean = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (string.Equals(fullClean, fullRoot, StringComparison.OrdinalIgnoreCase)
                        || fullClean.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string? FindPackageDir(IEnumerable<string> folders, string id, string version)
        {
            if (!IsSafePackageSegment(id) || !IsSafePackageSegment(version))
            {
                return null;
            }
            var lowerId = id.ToLowerInvariant();
            var lowerVer = version.ToLowerInvariant();
            foreach (var folder in folders)
            {
                var candidate = Path.Combine(folder, lowerId, lowerVer);
                if (IsPathUnderRoot(candidate, folder) && Directory.Exists(candidate)) return Path.GetFullPath(candidate);
                var exact = Path.Combine(folder, id, version);
                if (IsPathUnderRoot(exact, folder) && Directory.Exists(exact)) return Path.GetFullPath(exact);
            }
            return null;
        }

        private static string? PickBestLibDir(string libRoot)
        {
            if (!Directory.Exists(libRoot)) return null;
            string? best = null;
            int bestRank = -1;
            foreach (var dir in Directory.EnumerateDirectories(libRoot))
            {
                var tfm = Path.GetFileName(dir);
                var rank = RankTfm(tfm);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    best = dir;
                }
            }
            return best;
        }

        private static string? PickBestTfmFromRelPaths(List<string> libRelPaths)
        {
            string? bestTfm = null;
            int bestRank = -1;
            foreach (var rel in libRelPaths)
            {
                var parts = rel.Split('/');
                if (parts.Length < 3) continue;
                var tfm = parts[1];
                var rank = RankTfm(tfm);
                if (rank > bestRank)
                {
                    bestRank = rank;
                    bestTfm = tfm;
                }
            }
            return bestTfm;
        }

        internal static int RankTfm(string tfm)
        {
            if (string.IsNullOrEmpty(tfm)) return -1;
            var lower = tfm.ToLowerInvariant();
            if (lower.StartsWith("net10.0", StringComparison.Ordinal)) return 100;
            if (lower.StartsWith("net9.0", StringComparison.Ordinal)) return 90;
            if (lower.StartsWith("net8.0", StringComparison.Ordinal)) return 80;
            if (lower.StartsWith("net7.0", StringComparison.Ordinal)) return 70;
            if (lower.StartsWith("net6.0", StringComparison.Ordinal)) return 60;
            if (lower.StartsWith("net5.0", StringComparison.Ordinal)) return 50;
            if (lower.StartsWith("netstandard2.1", StringComparison.Ordinal)) return 21;
            if (lower.StartsWith("netstandard2.0", StringComparison.Ordinal)) return 20;
            return 1;
        }

        private static bool ShouldPruneProjection(string fileName)
        {
            if (PrunedProjectionFiles.Contains(fileName)) return true;
            foreach (var prefix in PrunedProjectionPrefixes)
            {
                if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string? FindWebView2Projection(string wvRoot)
        {
            foreach (var sub in new[] { "lib_manual", "lib" })
            {
                var dir = Path.Combine(wvRoot, sub);
                if (!Directory.Exists(dir)) continue;
                var best = PickBestLibDir(dir);
                if (best != null)
                {
                    var proj = Path.Combine(best, "Microsoft.Web.WebView2.Core.Projection.dll");
                    if (File.Exists(proj)) return proj;
                }
                foreach (var found in Directory.EnumerateFiles(dir, "Microsoft.Web.WebView2.Core.Projection.dll", SearchOption.AllDirectories))
                {
                    return found;
                }
            }
            return null;
        }

        private static void LinkLocaleDir(
            string nativeDir,
            string stagingDir,
            string locale,
            ref int linkedCount,
            ref int copiedCount,
            CancellationToken cancellation)
        {
            var srcDir = Path.Combine(nativeDir, locale);
            if (!Directory.Exists(srcDir)) return;
            var dstDir = Path.Combine(stagingDir, locale);
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.TopDirectoryOnly))
            {
                if (HostPayload.LinkOrCopyFile(file, Path.Combine(dstDir, Path.GetFileName(file)), cancellation)) linkedCount++;
                else copiedCount++;
            }
        }

        private static string ComputeCacheKey(
            string targetVersion,
            string engineStamp,
            string rid,
            IReadOnlyList<ResolvedPackage> components,
            ResolvedPackage? webView2,
            IReadOnlyList<ResolvedPriFile> thirdPartyPris)
        {
            var sb = new StringBuilder();
            sb.Append("format=").Append(ManifestFormat).Append('\n');
            sb.Append("ver=").Append(targetVersion.ToLowerInvariant()).Append('\n');
            sb.Append("engine=").Append(engineStamp.ToLowerInvariant()).Append('\n');
            sb.Append("rid=").Append(rid.ToLowerInvariant()).Append('\n');
            foreach (var c in components)
            {
                sb.Append("comp=").Append(c.Id.ToLowerInvariant()).Append('/').Append(c.Version.ToLowerInvariant()).Append('\n');
            }
            if (webView2 != null)
            {
                sb.Append("wv2=").Append(webView2.Version.ToLowerInvariant()).Append('\n');
            }
            foreach (var p in thirdPartyPris)
            {
                sb.Append("pri=").Append(p.PackageId.ToLowerInvariant()).Append('/')
                    .Append(p.Version.ToLowerInvariant()).Append('/')
                    .Append(p.RelativePath.ToLowerInvariant()).Append('\n');
            }

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
        }

        private static (int exitCode, string output) RunTool(string exe, string arguments, string workingDir, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start '{exe}'.");
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();

            var sw = Stopwatch.StartNew();
            while (!proc.WaitForExit(100))
            {
                if (cancellation.IsCancellationRequested || sw.ElapsedMilliseconds > ToolTimeoutMs)
                {
                    try { proc.Kill(); } catch { }
                    cancellation.ThrowIfCancellationRequested();
                    throw new TimeoutException($"Tool '{Path.GetFileName(exe)}' timed out after {ToolTimeoutMs}ms.");
                }
            }

            var output = (stdoutTask.GetAwaiter().GetResult() + "\n" + stderrTask.GetAwaiter().GetResult()).Trim();
            return (proc.ExitCode, output);
        }

        private static void PublishAtomically(string stagingDir, string destinationDir, Action<string> log)
        {
            for (var attempt = 0; ; attempt++)
            {
                if (Directory.Exists(destinationDir))
                {
                    return; // Another caller raced and published the identical key first.
                }
                try
                {
                    Directory.Move(stagingDir, destinationDir);
                    return;
                }
                catch (Exception ex) when (attempt < 10 && (ex is IOException || ex is UnauthorizedAccessException))
                {
                    if (Directory.Exists(destinationDir))
                    {
                        return;
                    }
                    log($"ThinHost: cache publish retry {attempt + 1}: {ex.Message}");
                    Thread.Sleep(50 * (attempt + 1));
                }
            }
        }

        /// <summary>
        /// Keeps the <paramref name="maxEntries"/> most recently used assembled host entries (always keeping
        /// <paramref name="keepKey"/>) and best-effort deletes older entries and stale staging folders. Locked
        /// directories held by another process are silently skipped.
        /// </summary>
        internal static void PruneCache(string entriesDir, string? stagingRoot, string keepKey, int maxEntries, Action<string> log)
        {
            if (maxEntries > 0 && Directory.Exists(entriesDir))
            {
                try
                {
                    var entries = new List<(string dir, string name, DateTime lastUsed)>();
                    foreach (var dir in Directory.EnumerateDirectories(entriesDir))
                    {
                        var name = Path.GetFileName(dir);
                        var manifest = Path.Combine(dir, HostPayload.ThinManifestName);
                        DateTime stamp;
                        try
                        {
                            stamp = File.Exists(manifest)
                                ? File.GetLastWriteTimeUtc(manifest)
                                : Directory.GetLastWriteTimeUtc(dir);
                        }
                        catch { stamp = DateTime.MinValue; }
                        entries.Add((dir, name, stamp));
                    }

                    if (entries.Count > maxEntries)
                    {
                        entries.Sort((a, b) => b.lastUsed.CompareTo(a.lastUsed));
                        var keepPresent = entries.Any(e => string.Equals(e.name, keepKey, StringComparison.OrdinalIgnoreCase));
                        var otherBudget = keepPresent ? maxEntries - 1 : maxEntries;
                        var otherKept = 0;
                        var pruned = 0;
                        foreach (var entry in entries)
                        {
                            if (string.Equals(entry.name, keepKey, StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            if (otherKept < otherBudget)
                            {
                                otherKept++;
                                continue;
                            }

                            TryDeleteDir(entry.dir);
                            if (!Directory.Exists(entry.dir))
                            {
                                pruned++;
                            }
                        }

                        if (pruned > 0)
                        {
                            log($"ThinHost: pruned {pruned} older cache entr{(pruned == 1 ? "y" : "ies")} (limit {maxEntries}).");
                        }
                    }
                }
                catch { }
            }

            if (!string.IsNullOrEmpty(stagingRoot) && Directory.Exists(stagingRoot))
            {
                try
                {
                    var cutoff = DateTime.UtcNow - StaleStagingAge;
                    foreach (var dir in Directory.EnumerateDirectories(stagingRoot!))
                    {
                        try
                        {
                            if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                            {
                                TryDeleteDir(dir);
                            }
                        }
                        catch { }
                    }
                }
                catch { }
            }
        }

        private static void TryDeleteDir(string path)
        {
            if (!Directory.Exists(path)) return;
            try { HostPayload.DeleteOwnedDirectory(path); } catch { }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using WinUiXaml.Xaml;

namespace WinUiXaml.Workspace
{
    /// <summary>Resolves the project/type/reference context for any .xaml file (#4).</summary>
    public sealed class XamlProjectResolver : IDisposable
    {
        // WinUI apps only define x86/x64/ARM64 (no AnyCPU), so use the native server architecture for design-time evaluation instead of forcing x64 on ARM64 machines.
        private static readonly IReadOnlyDictionary<string, string> DefaultGlobalProperties =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Configuration"] = "Debug",
                ["Platform"] = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "ARM64" : "x64",
                // Language-service project evaluation must not perform network-backed vulnerability
                // auditing; restore/CI owns that work, and an unavailable feed otherwise blocks hover.
                ["NuGetAudit"] = "false",
            };

        private readonly object _gate = new object();
        private readonly Dictionary<string, CacheEntry> _projects =
            new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Task<MsBuildFrameworkProject?>> _frameworkProjects =
            new Dictionary<string, Task<MsBuildFrameworkProject?>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Task<bool>> _eligibleProjects = new(StringComparer.OrdinalIgnoreCase);
        private readonly IReadOnlyDictionary<string, string> _globalProperties;

        /// <summary>Cancelled on dispose so resolver-owned loads stop their MSBuild and generator-host children instead of outliving the server.</summary>
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private bool _disposed;
        private readonly HashSet<Task> _pendingLoads = new();
        private Task _draining = Task.CompletedTask;

        public XamlProjectResolver(IReadOnlyDictionary<string, string>? globalProperties = null)
        {
            _globalProperties = globalProperties ?? DefaultGlobalProperties;
        }

        public async Task<bool> IsSupportedProjectAsync(string projectPath, CancellationToken cancellationToken = default)
        {
            var key = Path.GetFullPath(projectPath);
            Task<bool> task;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_eligibleProjects.TryGetValue(key, out task!))
                {
                    task = Task.Run(() => WinUiProjectEligibility.Evaluate(key, _globalProperties, _shutdown.Token), _shutdown.Token);
                    _eligibleProjects[key] = task;
                    TrackLoad(task);
                    _ = task.ContinueWith(completed =>
                    {
                        if (completed.IsCompletedSuccessfully)
                        {
                            return;
                        }
                        lock (_gate)
                        {
                            if (_eligibleProjects.TryGetValue(key, out var current) && ReferenceEquals(current, completed))
                            {
                                _eligibleProjects.Remove(key);
                            }
                        }
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>One cached project load. Tracks invalidations that arrived while the load was still in flight, because its project graph does not exist until it completes and so cannot be tested with <c>ContainsProject</c> at invalidate time.</summary>
        private sealed class CacheEntry
        {
            public CacheEntry(Task<RoslynProjectWorkspace> task) => Task = task;

            public Task<RoslynProjectWorkspace> Task { get; }

            /// <summary>Projects invalidated while this load was pending, re-tested against the graph on completion.</summary>
            public HashSet<string> PendingInvalidations { get; } =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public bool InvalidatedAllWhilePending { get; set; }
        }

        /// <summary>Test hook: whether a cached workspace is currently held for the given project root.</summary>
        internal bool IsCached(string projectPath)
        {
            var key = Path.GetFullPath(projectPath);
            lock (_gate)
            {
                return _projects.ContainsKey(key);
            }
        }

        /// <summary>Finds the project that owns xamlPath by walking up the directory tree and returning the nearest ancestor directory that contains a single project file.</summary>
        public static string? FindOwningProject(string xamlPath, string? searchRoot = null)
        {
            if (string.IsNullOrEmpty(xamlPath))
            {
                return null;
            }

            var directory = Directory.Exists(xamlPath)
                ? new DirectoryInfo(xamlPath)
                : new FileInfo(xamlPath).Directory;
            var boundary = string.IsNullOrEmpty(searchRoot)
                ? null
                : new DirectoryInfo(Path.GetFullPath(searchRoot));

            if (directory == null || (boundary != null && !IsWithin(directory.FullName, boundary.FullName)))
            {
                return null;
            }

            for (var dir = directory; dir != null; dir = dir.Parent)
            {
                // A directory-listing failure must not end the walk: the owning project usually
                // lives in a still-readable ancestor, and DirectoryNotFoundException is covered by
                // IOException for missing/renamed leaves.
                FileInfo[] candidates;
                try
                {
                    candidates = dir.GetFiles("*.csproj")
                        .Concat(dir.GetFiles("*.vcxproj"))
                        .ToArray();
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                if (candidates.Length == 1)
                {
                    return candidates[0].FullName;
                }

                if (candidates.Length > 1)
                {
                    return null;
                }

                if (boundary != null && PathsEqual(dir.FullName, boundary.FullName))
                {
                    break;
                }
            }

            return null;
        }

        /// <summary> Associates <paramref name="xamlPath"/> with its project and resolves its <c>x:Class</c> type and referenced assembly set. Returns null if no owning project is found.</summary>
        public async Task<XamlResolution?> ResolveAsync(
            string xamlPath,
            string? searchRoot = null,
            CancellationToken cancellationToken = default,
            string? xamlText = null)
        {
            if (xamlPath == null)
            {
                throw new ArgumentNullException(nameof(xamlPath));
            }

            var projectPath = FindOwningProject(xamlPath, searchRoot);
            if (projectPath == null)
            {
                return null;
            }

            var normalizedXaml = Path.GetFullPath(xamlPath);
            var className = xamlText is null
                ? TryReadClassName(normalizedXaml)
                : XamlIntrospection.GetClass(xamlText);

            var workspace = await GetOrLoadAsync(projectPath)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            var compilation = await workspace.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            if (compilation == null)
            {
                return null;
            }

            var classSymbol = className != null ? compilation.GetTypeByMetadataName(className) : null;
            var referencedAssemblies = compilation.SourceModule.ReferencedAssemblySymbols;
            return new XamlResolution(
                normalizedXaml,
                Path.GetFullPath(projectPath),
                className,
                classSymbol,
                compilation,
                referencedAssemblies,
                workspace.XamlFiles,
                workspace.ApplicationDefinitionPath,
                workspace.UnresolvedProjectReferences,
                workspace.GeneratorFailure,
                workspace.ProjectPaths,
                workspace.GeneratorInputFiles,
                workspace.BindingDiagnosticsEnabled);
        }

        /// <summary>Resolves framework metadata from the owning project's exact MSBuild-selected references without compiling project sources or running source generators.</summary>
        public async Task<XamlResolution?> ResolveFrameworkAsync(
            string xamlPath,
            string? searchRoot = null,
            CancellationToken cancellationToken = default,
            string? xamlText = null)
        {
            if (xamlPath == null)
            {
                throw new ArgumentNullException(nameof(xamlPath));
            }

            var projectPath = FindOwningProject(xamlPath, searchRoot);
            if (projectPath == null)
            {
                return null;
            }

            var normalizedXaml = Path.GetFullPath(xamlPath);
            var className = xamlText is null
                ? TryReadClassName(normalizedXaml)
                : XamlIntrospection.GetClass(xamlText);
            var frameworkProject = await GetOrLoadFrameworkAsync(projectPath)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            if (frameworkProject is not null)
            {
                var compilation = frameworkProject.Compilation;
                return new XamlResolution(
                    normalizedXaml,
                    Path.GetFullPath(projectPath),
                    className,
                    classSymbol: null,
                    compilation,
                    compilation.SourceModule.ReferencedAssemblySymbols,
                    frameworkProject.XamlFiles,
                    frameworkProject.ApplicationDefinitionPath,
                    frameworkProject.UnresolvedProjectReferences);
            }

            // Unsupported custom project systems retain the existing authoritative path.
            var workspace = await GetOrLoadAsync(projectPath)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var fallbackCompilation = workspace.GetFrameworkCompilation();
            return new XamlResolution(
                normalizedXaml,
                Path.GetFullPath(projectPath),
                className,
                classSymbol: null,
                fallbackCompilation,
                fallbackCompilation.SourceModule.ReferencedAssemblySymbols,
                workspace.XamlFiles,
                workspace.ApplicationDefinitionPath,
                workspace.UnresolvedProjectReferences);
        }

        private static bool IsWithin(string path, string root)
        {
            var relative = Path.GetRelativePath(root, path);
            return relative.Length == 0
                || (!Path.IsPathRooted(relative)
                    && !relative.Equals("..", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    && !relative.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal));
        }

        private static bool PathsEqual(string left, string right) =>
            string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                StringComparison.OrdinalIgnoreCase);

        public bool InvalidateChangedProjects()
        {
            List<string> changed;
            lock (_gate)
            {
                changed = _projects.Where(pair =>
                    pair.Value.Task.IsCompletedSuccessfully && pair.Value.Task.Result.InputsChanged())
                    .Select(pair => pair.Key).ToList();
                changed.AddRange(_frameworkProjects.Where(pair =>
                    !_projects.ContainsKey(pair.Key) &&
                    pair.Value.IsCompletedSuccessfully && pair.Value.Result?.InputsChanged() == true)
                    .Select(pair => pair.Key));
            }
            if (changed.Count > 0)
            {
                InvalidateAll();
            }
            return changed.Count > 0;
        }

        /// <summary>Drops the cached workspace for a project so the next resolve reloads it.</summary>
        public void Invalidate(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                return;
            }

            var key = Path.GetFullPath(projectPath);
            var evicted = new List<CacheEntry>();
            lock (_gate)
            {
                var affectedRoots = new List<string>();
                foreach (var pair in _projects)
                {
                    if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
                    {
                        affectedRoots.Add(pair.Key);
                        continue;
                    }

                    if (pair.Value.Task.Status == TaskStatus.RanToCompletion)
                    {
                        if (pair.Value.Task.Result.ContainsProject(key))
                        {
                            affectedRoots.Add(pair.Key);
                        }

                        continue;
                    }

                    // The graph does not exist yet, so record the invalidation and re-test it when the
                    // load completes. Evicting every pending entry here would kill unrelated in-flight
                    // loads across other roots.
                    pair.Value.PendingInvalidations.Add(key);
                }

                foreach (var affectedRoot in affectedRoots)
                {
                    evicted.Add(_projects[affectedRoot]);
                    _projects.Remove(affectedRoot);
                    _frameworkProjects.Remove(affectedRoot);
                }

                _frameworkProjects.Remove(key);
                _eligibleProjects.Remove(key);
            }

            foreach (var entry in evicted)
            {
                DisposeWhenComplete(entry.Task);
            }
        }

        /// <summary>Drops every cached workspace after a shared imported MSBuild file changes.</summary>
        public void InvalidateAll()
        {
            // An imported build file is the one change that can alter a project's declared target
            // frameworks without touching anything the memo's write stamp covers, so the decision
            // has to be dropped alongside the compilations it produced.
            MsBuildCli.ClearTargetFrameworkMemo();

            List<CacheEntry> evicted;
            lock (_gate)
            {
                evicted = _projects.Values.ToList();
                _projects.Clear();
                _frameworkProjects.Clear();
                _eligibleProjects.Clear();
                foreach (var entry in evicted)
                {
                    entry.InvalidatedAllWhilePending = true;
                }
            }

            foreach (var entry in evicted)
            {
                DisposeWhenComplete(entry.Task);
            }
        }

        /// <summary>Returns the cached load for a project, starting one if needed.</summary>
        /// <remarks>The returned workspace stays readable after <see cref="RoslynProjectWorkspace.Dispose"/>, because every read goes through the immutable Roslyn <c>Project</c> snapshot captured at load time. An eviction therefore cannot break a resolve that is already in flight.</remarks>
        private Task<RoslynProjectWorkspace> GetOrLoadAsync(string projectPath)
        {
            var key = Path.GetFullPath(projectPath);
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(XamlProjectResolver));
                }

                if (_projects.TryGetValue(key, out var existing))
                {
                    return existing.Task;
                }

                // Load on the resolver's own token: no single caller's cancellation can poison the shared cache entry,
                // but dispose still stops the work and kills its child processes.
                var task = RoslynProjectWorkspace.LoadProjectAsync(key, _globalProperties.ToDictionary(p => p.Key, p => p.Value), _shutdown.Token);
                TrackLoad(task);
                var entry = new CacheEntry(task);
                _projects[key] = entry;

                // If the load fails, evict so a later resolve can retry instead of replaying the error.
                // If it succeeds, re-test any invalidation that arrived while it was pending: only now
                // does the project graph exist, so only now can ContainsProject answer.
                _ = task.ContinueWith(
                    t => OnLoadCompleted(key, entry, t),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);

                return task;
            }
        }

        private void OnLoadCompleted(string key, CacheEntry entry, Task<RoslynProjectWorkspace> task)
        {
            var evict = false;
            lock (_gate)
            {
                if (task.Status != TaskStatus.RanToCompletion)
                {
                    evict = true;
                }
                else if (entry.InvalidatedAllWhilePending)
                {
                    evict = true;
                }
                else if (entry.PendingInvalidations.Count > 0)
                {
                    var graph = task.Result;
                    evict = entry.PendingInvalidations.Any(pending => graph.ContainsProject(pending));
                }

                entry.PendingInvalidations.Clear();
                if (!evict)
                {
                    return;
                }

                if (_projects.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                {
                    _projects.Remove(key);
                    _frameworkProjects.Remove(key);
                }
            }

            DisposeWhenComplete(entry.Task);
        }

        private Task<MsBuildFrameworkProject?> GetOrLoadFrameworkAsync(string projectPath)
        {
            var key = Path.GetFullPath(projectPath);
            lock (_gate)
            {
                if (_disposed)
                {
                    throw new ObjectDisposedException(nameof(XamlProjectResolver));
                }

                if (_frameworkProjects.TryGetValue(key, out var existing))
                {
                    return existing;
                }

                var task = Task.Run(
                    () => MsBuildFrameworkProject.Load(key, _globalProperties, _shutdown.Token),
                    _shutdown.Token);
                TrackLoad(task);
                _frameworkProjects[key] = task;
                _ = task.ContinueWith(
                    completed =>
                    {
                        if (completed.Status == TaskStatus.RanToCompletion &&
                            completed.Result is not null)
                        {
                            return;
                        }

                        lock (_gate)
                        {
                            if (_frameworkProjects.TryGetValue(key, out var current) &&
                                ReferenceEquals(current, completed))
                            {
                                _frameworkProjects.Remove(key);
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                return task;
            }
        }

        private static string? TryReadClassName(string xamlPath)
        {
            try
            {
                var text = File.ReadAllText(xamlPath);
                return XamlIntrospection.GetClass(text);
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        private static void DisposeWhenComplete(Task<RoslynProjectWorkspace>? task)
        {
            if (task == null)
            {
                return;
            }

            if (task.Status == TaskStatus.RanToCompletion)
            {
                task.Result.Dispose();
                return;
            }

            _ = task.ContinueWith(
                t =>
                {
                    if (t.Status == TaskStatus.RanToCompletion)
                    {
                        t.Result.Dispose();
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        private void TrackLoad(Task task)
        {
            _pendingLoads.Add(task);
            _ = task.ContinueWith(completed =>
            {
                lock (_gate)
                {
                    _pendingLoads.Remove(completed);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        public async Task StopAsync()
        {
            Dispose();
            Task draining;
            lock (_gate)
            {
                draining = _draining;
            }
            await draining.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }

        private async Task DrainAsync(Task[] pending)
        {
            try
            {
                await Task.WhenAll(pending).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[winui-xaml-ls] project load ended during shutdown: {ex}");
            }
            finally
            {
                _shutdown.Dispose();
            }
        }

        public void Dispose()
        {
            List<CacheEntry> entries;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                entries = _projects.Values.ToList();
                _projects.Clear();
                _frameworkProjects.Clear();
                _eligibleProjects.Clear();
                _shutdown.Cancel();
                _draining = DrainAsync(_pendingLoads.ToArray());
            }

            foreach (var entry in entries)
            {
                DisposeWhenComplete(entry.Task);
            }
        }
    }
}

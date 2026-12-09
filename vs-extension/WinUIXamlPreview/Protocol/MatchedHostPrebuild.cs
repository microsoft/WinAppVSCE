#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinUIXamlPreview.Protocol
{
    /// <summary>
    /// Matched-host builds (WinAppSDK version + owning project) that already failed this VS session. Previews
    /// don't retry them (no retry loop), and a failed background prebuild counts too. Keyed per project
    /// (BB PJ12): one project's broken build must not block another project on the same WinAppSDK version.
    /// Thread-safe.
    /// </summary>
    internal static class FailedHostVersions
    {
        private static readonly HashSet<string> Failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Retrying = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static string? Key(string? version, string? project)
        {
            if (string.IsNullOrEmpty(version))
            {
                return null;
            }

            string path;
            try { path = string.IsNullOrEmpty(project) ? "" : Path.GetFullPath(project); }
            catch { path = project ?? ""; }
            return version + "|" + path;
        }

        public static bool Contains(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return false;
            }

            lock (Failed)
            {
                return Failed.Contains(key);
            }
        }

        public static void Add(string version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return;
            }

            lock (Failed)
            {
                Failed.Add(key);
                Retrying.Remove(key);
            }
        }

        /// <summary>BB-025: forget a failure so the next preview (or an explicit Retry) builds again. BB PJ4: that
        /// next build skips the host cache, so a corrupt cache entry can't fail the same way forever.</summary>
        public static void Remove(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return;
            }

            lock (Failed)
            {
                if (Failed.Remove(key))
                {
                    Retrying.Add(key);
                }
            }
        }

        /// <summary>True once after <see cref="Remove"/> forgot a failure: the attempt being started is a retry.</summary>
        public static bool TakeRetry(string? version, string? project)
        {
            var key = Key(version, project);
            if (key == null)
            {
                return false;
            }

            lock (Failed)
            {
                return Retrying.Remove(key);
            }
        }

        /// <summary>Clears any remembered failures for <paramref name="project"/> (e.g. after NuGet restore changed <c>project.assets.json</c>).</summary>
        public static void ClearForProject(string? project)
        {
            if (string.IsNullOrEmpty(project))
            {
                return;
            }

            string normalized;
            try { normalized = Path.GetFullPath(project); }
            catch { normalized = project!; }
            var suffix = "|" + normalized;

            lock (Failed)
            {
                Failed.RemoveWhere(k => k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
                Retrying.RemoveWhere(k => k.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            }
        }

        internal static void ResetForTests()
        {
            lock (Failed)
            {
                Failed.Clear();
                Retrying.Clear();
            }
        }
    }

    /// <summary>
    /// Pre-assembles the project-matched preview host for a solution's WinUI projects in the background when the
    /// solution opens, so the first preview of a page finds it cached and launches immediately.
    /// </summary>
    internal static class MatchedHostPrebuild
    {
        // A solution with dozens of WinUI projects shouldn't queue dozens of assemblies; previews assemble the rest on demand.
        internal const int MaxProjects = 8;

        /// <summary>Whether <paramref name="plan"/> calls for assembling a project-matched host ahead of time.</summary>
        public static bool ShouldPrebuild(HostSelection? plan, bool matchedEnabled, Func<string, string, bool> failed) =>
            matchedEnabled &&
            plan is { NeedsUpgrade: true, Upgrade: HostUpgradeKind.Assemble, ThinPlan: not null } &&
            !string.IsNullOrEmpty(plan.TargetVersion) &&
            !string.IsNullOrEmpty(plan.TargetProject) &&
            !failed(plan.TargetVersion!, plan.TargetProject!);

        /// <summary>
        /// Pre-assembles the project-matched host for each of <paramref name="projects"/> in turn.
        /// Stops early when <paramref name="matchedEnabled"/> turns false or <paramref name="ct"/> is cancelled.
        /// Background thread; never throws except <see cref="OperationCanceledException"/>.
        /// </summary>
        public static async Task RunAsync(
            IEnumerable<string> projects,
            Func<bool> matchedEnabled,
            Action<string> log,
            CancellationToken ct,
            Func<string, HostSelection>? resolve = null,
            Func<ThinHostPlan, CancellationToken, Task<ThinHostResult>>? assemble = null,
            Editor.HostResolutionMode hostMode = Editor.HostResolutionMode.Automatic)
        {
            resolve ??= csproj => MatchedHostResolver.Resolve(csproj, _ => { }, hostMode);
            assemble ??= (thinPlan, token) => ThinHostAssembler.EnsureAssembledAsync(thinPlan, log, cancellation: token);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var started = 0;

            foreach (var csproj in projects)
            {
                ct.ThrowIfCancellationRequested();
                if (started >= MaxProjects || !matchedEnabled())
                {
                    return;
                }

                HostSelection plan;
                try
                {
                    plan = resolve(csproj);
                }
                catch (Exception ex)
                {
                    log($"Prebuild: couldn't inspect {Path.GetFileName(csproj)}: {ex.Message}");
                    continue;
                }

                if (!ShouldPrebuild(plan, matchedEnabled(), FailedHostVersions.Contains) ||
                    !seen.Add(plan.TargetVersion + "|" + plan.TargetProject))
                {
                    continue;
                }

                var version = plan.TargetVersion!;
                started++;
                log($"Prebuild: assembling WinAppSDK {version} preview host for {Path.GetFileName(plan.TargetProject)}.");
                ThinHostResult result;
                try
                {
                    result = await assemble(plan.ThinPlan!, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result = ThinHostResult.Fallback(ex.Message, 0);
                }

                if (result.Success)
                {
                    log($"Prebuild: WinAppSDK {version} preview host ready ({(result.CacheHit ? "cached" : "assembled")}, {result.ElapsedMs} ms).");
                }
                else
                {
                    FailedHostVersions.Add(version, plan.TargetProject);
                    log($"Prebuild: WinAppSDK {version} host fell back ({result.FallbackReason}); preview will use the bundled host.");
                }
            }
        }
    }
}
